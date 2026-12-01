using MailDesk.ProtocolTesting.Messages;
using MailKit;
using MailKit.Net.Imap;
using MimeKit;

namespace MailDesk.ProtocolTesting.Imap;

/// <summary>
/// 直接連到測試伺服器（不經過代理）準備資料與檢查狀態，用來模擬「另一個郵件用戶端做了某些事」，
/// 以及在故障注入之後確認伺服器實際的狀態。資料夾以完整路徑指定，階層以 <c>/</c> 分隔。
/// </summary>
public sealed class ImapSeeder : IAsyncDisposable
{
    // 一個 MULTIAPPEND 命令附加的郵件數；太大的命令在逾時與記憶體上都沒有好處
    private const int AppendBatchSize = 100;

    private readonly ImapClient _client;

    private ImapSeeder(ImapClient client) => _client = client;

    public static async Task<ImapSeeder> ConnectAsync(ImapTestAccount account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        return new ImapSeeder(await account.ConnectAsync(cancellationToken));
    }

    /// <summary>以 MULTIAPPEND 批次附加郵件，回傳伺服器指派的 UID（與輸入順序相同）。</summary>
    public async Task<IReadOnlyList<UniqueId>> AppendAsync(string folderPath, IEnumerable<TestMessage> messages, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(messages);
        IMailFolder folder = await _client.GetFolderAsync(folderPath, cancellationToken);
        var uids = new List<UniqueId>();
        foreach (TestMessage[] batch in messages.Chunk(AppendBatchSize))
        {
            IList<UniqueId> appended = await folder.AppendAsync([.. batch.Select(m => (IAppendRequest)m.ToAppendRequest())], cancellationToken);
            if (appended.Count != batch.Length)
            {
                throw new InvalidOperationException($"The server reported {appended.Count} UIDs for {batch.Length} appended messages.");
            }

            uids.AddRange(appended);
        }

        return uids;
    }

    /// <summary>附加 <paramref name="count"/> 封以 <paramref name="firstSeed"/> 起的種子產生的預設郵件。</summary>
    public Task<IReadOnlyList<UniqueId>> AppendAsync(string folderPath, int count, int firstSeed, CancellationToken cancellationToken) =>
        AppendAsync(folderPath, TestMessageBuilder.CreateMany(count, firstSeed), cancellationToken);

    /// <summary>建立資料夾，缺少的上層資料夾一併建立。</summary>
    public async Task CreateFolderAsync(string folderPath, CancellationToken cancellationToken)
    {
        IMailFolder parent = _client.GetFolder(_client.PersonalNamespaces[0]);
        foreach (string name in folderPath.Split(parent.DirectorySeparator))
        {
            IList<IMailFolder> children = await parent.GetSubfoldersAsync(false, cancellationToken);
            parent = children.FirstOrDefault(f => f.Name == name)
                ?? await parent.CreateAsync(name, true, cancellationToken)
                ?? throw new InvalidOperationException($"Folder {name} could not be created.");
        }
    }

    /// <summary>改名或搬到另一個（已存在的）上層資料夾。</summary>
    public async Task RenameFolderAsync(string folderPath, string newFolderPath, CancellationToken cancellationToken)
    {
        IMailFolder folder = await _client.GetFolderAsync(folderPath, cancellationToken);
        (IMailFolder newParent, string newName) = await ResolveParentAsync(newFolderPath, cancellationToken);
        await folder.RenameAsync(newParent, newName, cancellationToken);
    }

    public async Task DeleteFolderAsync(string folderPath, CancellationToken cancellationToken)
    {
        IMailFolder folder = await _client.GetFolderAsync(folderPath, cancellationToken);
        await folder.DeleteAsync(cancellationToken);
    }

    public async Task AddFlagsAsync(string folderPath, IList<UniqueId> uids, MessageFlags flags, CancellationToken cancellationToken)
    {
        IMailFolder folder = await OpenAsync(folderPath, FolderAccess.ReadWrite, cancellationToken);
        await folder.AddFlagsAsync(uids, flags, true, cancellationToken);
    }

    public async Task RemoveFlagsAsync(string folderPath, IList<UniqueId> uids, MessageFlags flags, CancellationToken cancellationToken)
    {
        IMailFolder folder = await OpenAsync(folderPath, FolderAccess.ReadWrite, cancellationToken);
        await folder.RemoveFlagsAsync(uids, flags, true, cancellationToken);
    }

    /// <summary>以 MOVE 搬移郵件，回傳郵件在目的資料夾的 UID（與輸入順序相同）。</summary>
    public async Task<IReadOnlyList<UniqueId>> MoveAsync(string folderPath, IList<UniqueId> uids, string destinationPath, CancellationToken cancellationToken)
    {
        IMailFolder destination = await _client.GetFolderAsync(destinationPath, cancellationToken);
        IMailFolder folder = await OpenAsync(folderPath, FolderAccess.ReadWrite, cancellationToken);
        UniqueIdMap map = await folder.MoveToAsync(uids, destination, cancellationToken);
        return [.. uids.Select(uid => map.TryGetValue(uid, out UniqueId moved)
            ? moved
            : throw new InvalidOperationException($"The server did not report where UID {uid} was moved."))];
    }

    /// <summary>標記刪除並以 UID EXPUNGE 只清除這些郵件，不影響資料夾中其他已標記刪除的郵件。</summary>
    public async Task ExpungeAsync(string folderPath, IList<UniqueId> uids, CancellationToken cancellationToken)
    {
        IMailFolder folder = await OpenAsync(folderPath, FolderAccess.ReadWrite, cancellationToken);
        await folder.AddFlagsAsync(uids, MessageFlags.Deleted, true, cancellationToken);
        await folder.ExpungeAsync(uids, cancellationToken);
    }

    /// <summary>
    /// 刪除並重建資料夾，使 UIDVALIDITY 改變；原有的郵件連同旗標與 INTERNALDATE 重新附加，取得新的 UID。
    /// IMAP 不允許刪除 INBOX，所以 INBOX 不適用。
    /// </summary>
    public async Task<UidValidityChange> ForceUidValidityChangeAsync(string folderPath, CancellationToken cancellationToken)
    {
        if (string.Equals(folderPath, "INBOX", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException("INBOX cannot be deleted over IMAP, so its UIDVALIDITY cannot be changed this way.");
        }

        IMailFolder folder = await OpenAsync(folderPath, FolderAccess.ReadOnly, cancellationToken);
        uint oldValidity = folder.UidValidity;
        IList<IMessageSummary> summaries = await folder.FetchAsync(
            0,
            -1,
            MessageSummaryItems.UniqueId | MessageSummaryItems.Flags | MessageSummaryItems.InternalDate,
            cancellationToken);
        var messages = new List<TestMessage>();
        foreach (IMessageSummary summary in summaries.OrderBy(s => s.UniqueId))
        {
            MimeMessage message = await folder.GetMessageAsync(summary.UniqueId, cancellationToken);
            MessageFlags flags = (summary.Flags ?? MessageFlags.None) & ~MessageFlags.Recent;
            messages.Add(new TestMessage(message, flags, summary.InternalDate ?? DateTimeOffset.UnixEpoch));
        }

        await folder.CloseAsync(false, cancellationToken);
        IMailFolder parent = folder.ParentFolder ?? throw new InvalidOperationException($"Folder {folderPath} has no parent.");
        string name = folder.Name;
        await folder.DeleteAsync(cancellationToken);
        IMailFolder recreated = await parent.CreateAsync(name, true, cancellationToken)
            ?? throw new InvalidOperationException($"Folder {folderPath} could not be recreated.");
        IReadOnlyList<UniqueId> uids = messages.Count == 0 ? [] : await AppendAsync(recreated.FullName, messages, cancellationToken);
        await recreated.StatusAsync(StatusItems.UidValidity, cancellationToken);
        return new UidValidityChange(oldValidity, recreated.UidValidity, uids);
    }

    /// <summary>讀取資料夾目前的 UIDVALIDITY、UIDNEXT、HIGHESTMODSEQ 與每封郵件的 UID、Message-ID 與旗標。</summary>
    public async Task<FolderState> GetFolderStateAsync(string folderPath, CancellationToken cancellationToken)
    {
        IMailFolder folder = await OpenAsync(folderPath, FolderAccess.ReadOnly, cancellationToken);
        IList<IMessageSummary> summaries = folder.Count == 0
            ? []
            : await folder.FetchAsync(
                0,
                -1,
                MessageSummaryItems.UniqueId | MessageSummaryItems.Flags | MessageSummaryItems.Envelope,
                cancellationToken);
        ServerMessage[] messages =
        [
            .. summaries
                .OrderBy(s => s.UniqueId)
                .Select(s => new ServerMessage(s.UniqueId, s.Envelope?.MessageId, (s.Flags ?? MessageFlags.None) & ~MessageFlags.Recent)),
        ];
        return new FolderState(folder.UidValidity, folder.UidNext?.Id ?? 0, folder.HighestModSeq, messages);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_client.IsConnected)
            {
                await _client.DisconnectAsync(true);
            }
        }
        finally
        {
            _client.Dispose();
        }
    }

    private async Task<IMailFolder> OpenAsync(string folderPath, FolderAccess access, CancellationToken cancellationToken)
    {
        IMailFolder folder = await _client.GetFolderAsync(folderPath, cancellationToken);
        await folder.OpenAsync(access, cancellationToken);
        return folder;
    }

    private async Task<(IMailFolder Parent, string Name)> ResolveParentAsync(string folderPath, CancellationToken cancellationToken)
    {
        IMailFolder root = _client.GetFolder(_client.PersonalNamespaces[0]);
        int separator = folderPath.LastIndexOf(root.DirectorySeparator);
        return separator < 0
            ? (root, folderPath)
            : (await _client.GetFolderAsync(folderPath[..separator], cancellationToken), folderPath[(separator + 1)..]);
    }
}

/// <summary>資料夾的伺服器狀態快照。</summary>
public sealed record FolderState(uint UidValidity, uint UidNext, ulong HighestModSeq, IReadOnlyList<ServerMessage> Messages);

/// <summary>伺服器上的一封郵件；<see cref="MessageId"/> 不含角括號。</summary>
public sealed record ServerMessage(UniqueId Uid, string? MessageId, MessageFlags Flags);

/// <summary>強制改變 UIDVALIDITY 的結果；<see cref="NewUids"/> 是重新附加的郵件依原 UID 順序取得的新 UID。</summary>
public sealed record UidValidityChange(uint OldUidValidity, uint NewUidValidity, IReadOnlyList<UniqueId> NewUids);
