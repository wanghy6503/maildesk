using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Sync;

/// <summary>伺服器與資料庫的一個差異的種類。</summary>
public enum SyncDifferenceKind
{
    /// <summary>伺服器上要同步的資料夾在資料庫中沒有對應的集合。</summary>
    MissingFolder,

    /// <summary>資料庫中的資料夾在伺服器上已不存在（或不再被同步）。</summary>
    ExtraFolder,

    /// <summary>資料夾的副本中有世代不等於伺服器 UIDVALIDITY 的副本。</summary>
    GenerationMismatch,

    /// <summary>伺服器上存在的郵件在資料庫中沒有副本。</summary>
    MissingLocally,

    /// <summary>資料庫中的副本在伺服器上已不存在。</summary>
    ExtraLocally,

    /// <summary>副本的旗標與伺服器不同。</summary>
    FlagsDiffer,

    /// <summary>使用標籤的帳號中，郵件的標籤與伺服器不同。</summary>
    LabelsDiffer,
}

/// <summary>伺服器與資料庫的一個差異。</summary>
/// <param name="FolderPath">資料夾在伺服器上的路徑。</param>
/// <param name="Folder">資料夾的集合；資料庫中沒有時為 <see langword="null"/>。</param>
/// <param name="Kind">差異的種類。</param>
/// <param name="Uid">相關的 UID；與單一郵件無關時為 <see langword="null"/>。</param>
/// <param name="Detail">伺服器與本機的值（旗標、世代或標籤的識別碼），不含郵件內容。</param>
public sealed record SyncDifference(string FolderPath, FolderId? Folder, SyncDifferenceKind Kind, uint? Uid = null, string? Detail = null);

/// <summary>
/// 以唯讀的方式取得帳號每個被同步的資料夾在伺服器上存在的 UID、旗標與標籤（列出資料夾、EXAMINE 與旗標摘要），
/// 與資料庫中的副本與標籤指派比對。同步正確時，伺服器沒有變化的期間比對結果是空的。供測試與命令列診斷的 verify 使用。
/// </summary>
public sealed class SyncVerifier
{
    private readonly IStorageReader _reader;

    public SyncVerifier(IStorageReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
    }

    /// <summary>比對帳號的每個被同步的資料夾。</summary>
    /// <param name="account">帳號。</param>
    /// <param name="session">帳號的一條連線；比對期間不能有其他人使用它。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>所有差異，依資料夾與 UID 排列；完全一致時是空的。</returns>
    /// <exception cref="MailErrorException">伺服器的操作失敗，或抓取的回應不完整而無法比對。</exception>
    public async Task<IReadOnlyList<SyncDifference>> VerifyAsync(AccountId account, ImapSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        FolderListing listing = await session.ListFoldersAsync(cancellationToken);
        List<(string Path, long Id)> folderRows = await QueryAsync<(string, long)>(
            "SELECT path, id FROM folder WHERE account_id = @Account AND kind = 'folder'", new { Account = account.Value }, cancellationToken);
        Dictionary<string, long> localFolders = folderRows.ToDictionary(row => row.Path, row => row.Id, StringComparer.Ordinal);
        LabelDirectory? labels = listing.UsesLabels ? await LabelsAsync(account, listing, cancellationToken) : null;

        var differences = new List<SyncDifference>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (RemoteFolder remote in listing.Folders.Where(folder => folder.Treatment == FolderTreatment.Synced))
        {
            seen.Add(remote.Path);
            if (!localFolders.TryGetValue(remote.Path, out long folderId))
            {
                differences.Add(new SyncDifference(remote.Path, null, SyncDifferenceKind.MissingFolder));
                continue;
            }

            differences.AddRange(await VerifyFolderAsync(remote.Path, new FolderId(folderId), session, labels, cancellationToken));
        }

        differences.AddRange(localFolders.Where(local => !seen.Contains(local.Key))
            .Select(local => new SyncDifference(local.Key, new FolderId(local.Value), SyncDifferenceKind.ExtraFolder)));
        return differences;
    }

    private async Task<List<SyncDifference>> VerifyFolderAsync(string path, FolderId folder, ImapSession session, LabelDirectory? labels, CancellationToken cancellationToken)
    {
        FolderServerState state = await session.ExamineAsync(path, cancellationToken);
        var server = new SortedDictionary<uint, FlagSummary>();
        uint last = state.UidNext is { } next && next > 1 ? next - 1 : 0;
        if (last > 0)
        {
            ulong batch = Math.Min(SyncPlanner.FetchBatchSize, session.Capabilities.MessageLimit ?? uint.MaxValue);
            for (ulong first = 1; first <= last; first += batch)
            {
                var range = new UidRange((uint)first, (uint)Math.Min(last, first + batch - 1));
                FetchResult<FlagSummary> result = await session.FetchFlagsAsync(range, cancellationToken: cancellationToken);
                if (!result.IsComplete)
                {
                    throw new MailErrorException(result.Error ?? new MailError(MailErrorReason.ServerFailure, "FETCH incomplete while verifying"));
                }

                foreach (FlagSummary item in result.Items)
                {
                    server[item.Uid] = item;
                }
            }
        }

        List<(long UidValidity, long Uid, long Flags, long Message)> placements = await QueryAsync<(long, long, long, long)>(
            "SELECT uid_validity, uid, flags, message_id FROM placement WHERE folder_id = @Folder ORDER BY uid", new { Folder = folder.Value }, cancellationToken);
        Dictionary<long, HashSet<long>> assigned = labels is null
            ? []
            : (await QueryAsync<(long Message, long Label)>(
                "SELECT l.message_id, l.label_id FROM message_label l JOIN placement p ON p.message_id = l.message_id WHERE p.folder_id = @Folder",
                new { Folder = folder.Value },
                cancellationToken))
                .GroupBy(row => row.Message)
                .ToDictionary(group => group.Key, group => group.Select(row => row.Label).ToHashSet());

        var differences = new List<SyncDifference>();
        foreach ((long validity, long uid, _, _) in placements.Where(p => p.UidValidity != state.UidValidity))
        {
            differences.Add(new SyncDifference(path, folder, SyncDifferenceKind.GenerationMismatch, (uint)uid, $"local {validity}, server {state.UidValidity}"));
        }

        Dictionary<uint, (long Flags, long Message)> local = placements
            .Where(p => p.UidValidity == state.UidValidity)
            .ToDictionary(p => (uint)p.Uid, p => (p.Flags, p.Message));
        foreach ((uint uid, FlagSummary summary) in server)
        {
            if (!local.TryGetValue(uid, out (long Flags, long Message) copy))
            {
                differences.Add(new SyncDifference(path, folder, SyncDifferenceKind.MissingLocally, uid));
                continue;
            }

            if (summary.Flags is { } flags && FolderSyncWriter.MapFlags(flags, summary.Keywords) is var expected && (long)expected != copy.Flags)
            {
                differences.Add(new SyncDifference(path, folder, SyncDifferenceKind.FlagsDiffer, uid, $"server {expected}, local {(PlacementFlagSet)copy.Flags}"));
            }

            if (labels is not null && summary.Labels is { } serverLabels)
            {
                LabelResolution resolution = labels.Resolve(serverLabels);
                long[] expectedLabels = [.. resolution.Labels.Select(id => id.Value).Order()];
                long[] localLabels = [.. assigned.GetValueOrDefault(copy.Message, []).Order()];

                // 伺服器的標籤在本機沒有集合，表示它的指派一定沒有寫入（不比對名稱，名稱不出現在差異中）
                if (!expectedLabels.SequenceEqual(localLabels) || resolution.UnknownPaths.Count > 0)
                {
                    string unknown = resolution.UnknownPaths.Count > 0 ? $", {resolution.UnknownPaths.Count} server label(s) without a local collection" : string.Empty;
                    differences.Add(new SyncDifference(path, folder, SyncDifferenceKind.LabelsDiffer, uid, $"server [{string.Join(',', expectedLabels)}], local [{string.Join(',', localLabels)}]{unknown}"));
                }
            }
        }

        differences.AddRange(local.Keys.Where(uid => !server.ContainsKey(uid)).Order()
            .Select(uid => new SyncDifference(path, folder, SyncDifferenceKind.ExtraLocally, uid)));
        return differences;
    }

    private async Task<LabelDirectory> LabelsAsync(AccountId account, FolderListing listing, CancellationToken cancellationToken)
    {
        List<(string Path, long Id)> rows = await QueryAsync<(string, long)>(
            "SELECT path, id FROM folder WHERE account_id = @Account AND kind = 'label'", new { Account = account.Value }, cancellationToken);
        Dictionary<string, FolderId> byPath = rows.ToDictionary(row => row.Path, row => new FolderId(row.Id), StringComparer.Ordinal);
        Dictionary<GmailSystemLabel, FolderId> system = listing.Folders
            .Where(folder => folder.SystemLabel is not null && byPath.ContainsKey(folder.Path))
            .ToDictionary(folder => folder.SystemLabel!.Value, folder => byPath[folder.Path]);
        return new LabelDirectory(byPath, system, null);
    }

    private Task<List<T>> QueryAsync<T>(string sql, object parameters, CancellationToken cancellationToken) =>
        _reader.ReadAsync((connection, transaction) => connection.Query<T>(sql, parameters, transaction).AsList(), cancellationToken);
}
