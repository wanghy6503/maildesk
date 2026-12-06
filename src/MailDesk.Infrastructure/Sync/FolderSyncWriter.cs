using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Sync;

/// <summary>
/// 把一個資料夾的同步結果寫入郵件儲存：新郵件與它的副本、旗標與標籤的改變、被移除的副本、世代重設。
/// 每個方法都在呼叫端的寫入交易中執行，不等待網路；副本一律寫成 <see cref="UidValidity"/>（檢查點的世代）的副本。
/// </summary>
/// <remarks>
/// 使用標籤的帳號傳入 <see cref="LabelDirectory"/>：X-GM-LABELS 不認得的名稱以該名稱新增標籤集合（分隔字元沿用帳號的標籤），
/// 記入目錄並設定 <see cref="LabelsCreated"/>，呼叫端據此排定列出資料夾。目錄是呼叫端在這個交易中專用的複本，交易提交之後才採用。
/// </remarks>
public sealed class FolderSyncWriter
{
    private readonly MailStore _store;
    private readonly AccountId _account;
    private readonly FolderId _folder;
    private readonly LabelDirectory? _labels;
    private readonly bool _arrivals;

    /// <param name="store">郵件儲存。</param>
    /// <param name="account">資料夾所屬的帳號。</param>
    /// <param name="folder">資料夾。</param>
    /// <param name="uidValidity">寫入的副本的世代：檢查點的世代。</param>
    /// <param name="labels">使用標籤的帳號的標籤目錄；不使用標籤的帳號為 <see langword="null"/>。</param>
    /// <param name="arrivals">
    /// 寫入的是新到達的郵件：同步的新郵件步驟，而且資料夾的初次同步（回補）已完成。這時這次寫入建立的郵件記入
    /// <see cref="MailWriteLog.Arrived"/>，規則據此判斷要評估哪些郵件；回補、核對與搜尋補抓都不是。
    /// </param>
    public FolderSyncWriter(MailStore store, AccountId account, FolderId folder, uint uidValidity, LabelDirectory? labels, bool arrivals = false)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentOutOfRangeException.ThrowIfZero(uidValidity);
        _store = store;
        _account = account;
        _folder = folder;
        UidValidity = uidValidity;
        _labels = labels;
        _arrivals = arrivals;
    }

    /// <summary>寫入的副本的世代。</summary>
    public uint UidValidity { get; }

    /// <summary>這次寫入新增了不認得的標籤；呼叫端要排定列出資料夾。</summary>
    public bool LabelsCreated { get; private set; }

    /// <summary>
    /// IMAP 的旗標到副本旗標的對應：<c>\Seen</c> 已讀、<c>\Flagged</c> 星號、<c>\Draft</c> 草稿、<c>\Answered</c> 已回覆、
    /// 關鍵字 <c>$Forwarded</c>（不分大小寫）已轉寄；其他旗標與關鍵字不保存。
    /// </summary>
    public static PlacementFlagSet MapFlags(ImapFlagSet flags, IEnumerable<string> keywords)
    {
        ArgumentNullException.ThrowIfNull(keywords);
        PlacementFlagSet result = PlacementFlagSet.None;
        if (flags.HasFlag(ImapFlagSet.Seen))
        {
            result |= PlacementFlagSet.Seen;
        }

        if (flags.HasFlag(ImapFlagSet.Flagged))
        {
            result |= PlacementFlagSet.Flagged;
        }

        if (flags.HasFlag(ImapFlagSet.Draft))
        {
            result |= PlacementFlagSet.Draft;
        }

        if (flags.HasFlag(ImapFlagSet.Answered))
        {
            result |= PlacementFlagSet.Answered;
        }

        if (keywords.Any(keyword => string.Equals(keyword, "$Forwarded", StringComparison.OrdinalIgnoreCase)))
        {
            result |= PlacementFlagSet.Forwarded;
        }

        return result;
    }

    /// <summary>
    /// 寫入一封郵件的副本：<c>WriteMessage</c>（同一帳號已有相同識別鍵的郵件時沿用它）、<c>UpsertPlacement</c>（世代、UID、旗標），
    /// 使用標籤的帳號再整組取代標籤；郵件是這次新建立的、而伺服器提供了預覽文字時寫入摘要（內文下載之前的摘要）。
    /// </summary>
    /// <param name="transaction">寫入交易。</param>
    /// <param name="summary">完整摘要。</param>
    /// <param name="mapping">它的對應結果（在交易之外以 <see cref="IncomingMessageMapper.Map"/> 取得）。</param>
    public StoredMessage WriteMessage(IWriteTransaction transaction, FullMessageSummary summary, MessageMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(mapping);
        StoredMessage stored = _store.WriteMessage(transaction, _account, mapping.Message);
        PlacementFlagSet flags = summary.Flags is { } imapFlags ? MapFlags(imapFlags, summary.Keywords) : PlacementFlagSet.None;
        _store.UpsertPlacement(transaction, stored.Id, _folder, UidValidity, summary.Uid, flags);
        if (_labels is not null && summary.Labels is { } labels)
        {
            _store.SetLabels(transaction, stored.Id, ResolveLabels(transaction, labels));
        }

        if (stored.Created && mapping.PreviewSnippet is { } snippet)
        {
            _store.SetSnippet(transaction, stored.Id, snippet);
        }

        // 已存在的郵件（例如繫結自己的搬移、其他用戶端搬回收件匣）不是新到達的
        if (stored.Created && _arrivals)
        {
            transaction.State<MailWriteLog>().MessageArrived(stored.Id);
        }

        return stored;
    }

    /// <summary>
    /// 以旗標摘要更新本機已有的副本：伺服器回傳了 FLAGS 時更新旗標，使用標籤的帳號回傳了 X-GM-LABELS 時整組取代標籤。
    /// </summary>
    /// <returns>副本存在。</returns>
    public bool UpdateFlags(IWriteTransaction transaction, FlagSummary summary)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(summary);
        long? message = transaction.Int64OrNull(
            "SELECT message_id FROM placement WHERE folder_id = @folder AND uid_validity = @validity AND uid = @uid",
            ("@folder", _folder.Value),
            ("@validity", (long)UidValidity),
            ("@uid", (long)summary.Uid));
        if (message is not { } messageId)
        {
            return false;
        }

        if (summary.Flags is { } flags)
        {
            _store.SetPlacementFlags(transaction, _folder, UidValidity, summary.Uid, MapFlags(flags, summary.Keywords));
        }

        if (_labels is not null && summary.Labels is { } labels)
        {
            _store.SetLabels(transaction, new MessageId(messageId), ResolveLabels(transaction, labels));
        }

        return true;
    }

    /// <summary>移除一份副本（伺服器上已不存在的郵件）。郵件失去最後一份副本時成為孤兒。</summary>
    /// <returns>副本存在。</returns>
    public bool Remove(IWriteTransaction transaction, uint uid) => _store.RemovePlacement(transaction, _folder, UidValidity, uid);

    /// <summary>
    /// 世代重設的副本移除：<paramref name="removeAll"/> 時移除資料夾的所有副本（世代相同而伺服器的 UIDNEXT 變小，舊的 UID 可能指向別的郵件），
    /// 否則只移除世代不是 <see cref="UidValidity"/> 的副本。被移除的副本的郵件成為孤兒，識別碼與內容保留。
    /// </summary>
    /// <returns>移除的副本數。</returns>
    public int RemoveForGenerationReset(IWriteTransaction transaction, bool removeAll)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        int removed = _store.RemovePlacementsOutsideEpoch(transaction, _folder, UidValidity);
        if (removeAll)
        {
            List<long> remaining = transaction.Query(
                "SELECT uid FROM placement WHERE folder_id = @folder AND uid_validity = @validity",
                r => r.GetInt64(0),
                ("@folder", _folder.Value),
                ("@validity", (long)UidValidity));
            foreach (long uid in remaining)
            {
                _store.RemovePlacement(transaction, _folder, UidValidity, uid);
            }

            removed += remaining.Count;
        }

        return removed;
    }

    /// <summary>對應 X-GM-LABELS；不認得的名稱以該名稱新增標籤集合並記入目錄。</summary>
    private List<FolderId> ResolveLabels(IWriteTransaction transaction, IReadOnlyList<GmailLabel> labels)
    {
        LabelResolution resolution = _labels!.Resolve(labels);
        var result = new List<FolderId>(resolution.Labels);
        foreach (string path in resolution.UnknownPaths)
        {
            FolderId created = _store.UpsertCollection(transaction, _account, CollectionKind.Label, path, _labels.Delimiter, CollectionRole.General);
            _labels.Add(path, created);
            result.Add(created);
            LabelsCreated = true;
        }

        return result;
    }
}
