using MailDesk.Core.Accounts;
using MailDesk.Core.Sync;
using MailKit;
using MailKit.Search;

namespace MailDesk.Infrastructure.Protocols.Imap;

/// <summary>
/// 郵件操作送出的寫入類命令：以讀寫開啟資料夾、加減一個旗標或一個 Gmail 標籤、搬移、複製、只清除指定的 UID，
/// 以及核對用的 UID 搜尋。
/// </summary>
/// <remarks>
/// <para>
/// 這裡每一個命令都只以 UID 指稱郵件，UID 集合壓縮成區間並拆成多個命令（每個不超過 8,000 位元組與 MESSAGELIMIT），
/// 依序送出。集合是空的時候不送出任何命令。
/// </para>
/// <para>
/// 搬移與只清除指定郵件的命令都要求伺服器宣告對應的能力：沒有能力時直接擲出 <see cref="InvalidOperationException"/>，
/// 不送出任何命令。這是刻意的——退回一般 EXPUNGE 會連其他用戶端剛標記刪除的郵件一起永久清除。
/// 唯一允許一般 EXPUNGE 的是使用者確認過的清空資料夾（<see cref="ExpungeAllAsync"/>）。
/// </para>
/// </remarks>
public sealed partial class ImapSession
{
    /// <summary>已轉寄的關鍵字 <c>$Forwarded</c>（各用戶端共用的登記名稱）；同步讀取時不分大小寫。</summary>
    public const string ForwardedKeyword = "$Forwarded";

    /// <summary>
    /// 以 SELECT（讀寫）開啟資料夾並回傳它的狀態；其他行為與 <see cref="ExamineAsync"/> 相同。
    /// 執行郵件操作之前用它，之後的同步步驟照常以 <see cref="ExamineAsync"/> 開啟。
    /// </summary>
    /// <param name="path">資料夾的路徑。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="MailErrorException">
    /// 無法開啟；資料夾不存在時是 <see cref="MailErrorReason.FolderMissing"/>，伺服器只給唯讀時是
    /// <see cref="MailErrorReason.AccessBlocked"/>（診斷碼 <c>SELECT [READ-ONLY]</c>）。
    /// </exception>
    public Task<FolderServerState> SelectAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return RunAsync(ImapOperation.Select, ct => OpenCoreAsync(path, FolderAccess.ReadWrite, ct), cancellationToken);
    }

    /// <summary>
    /// 加上或去掉一個系統旗標：<c>UID STORE &lt;uids&gt; +FLAGS.SILENT (&lt;旗標&gt;)</c> 或 <c>-FLAGS.SILENT</c>。
    /// 只動這一個旗標，不覆寫整組旗標，所以其他用戶端同時改變的旗標保留；不使用 <c>UNCHANGEDSINCE</c>，
    /// 衝突時以本機的意圖為準。冪等。
    /// </summary>
    /// <param name="uids">目標的 UID，在開啟的資料夾中。</param>
    /// <param name="flag">要改變的旗標，只能是一個。</param>
    /// <param name="value">加上（<see langword="true"/>）或去掉（<see langword="false"/>）。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="MailErrorException">失敗。</exception>
    /// <exception cref="ArgumentException"><paramref name="flag"/> 不是單一旗標，或 UID 含有 0 或 4294967295。</exception>
    /// <exception cref="InvalidOperationException">沒有以讀寫開啟資料夾。</exception>
    public Task StoreFlagAsync(IEnumerable<uint> uids, ImapFlagSet flag, bool value, CancellationToken cancellationToken = default)
    {
        MessageFlags flags = SystemFlag(flag);
        IMailFolder folder = RequireWritableFolder();
        return ChunkedAsync(
            ImapOperation.Store,
            uids,
            (chunk, ct) => value
                ? folder.AddFlagsAsync(chunk, flags, true, ct)
                : folder.RemoveFlagsAsync(chunk, flags, true, ct),
            cancellationToken);
    }

    /// <summary>
    /// 加上或去掉一個系統旗標，作用在一整段 UID 範圍（清空資料夾的上界範圍）；其餘與
    /// <see cref="StoreFlagAsync(IEnumerable{uint}, ImapFlagSet, bool, CancellationToken)"/> 相同。
    /// </summary>
    /// <param name="range">UID 範圍。</param>
    /// <param name="flag">要改變的旗標，只能是一個。</param>
    /// <param name="value">加上或去掉。</param>
    /// <param name="cancellationToken">取消。</param>
    public Task StoreFlagAsync(UidRange range, ImapFlagSet flag, bool value, CancellationToken cancellationToken = default)
    {
        MessageFlags flags = SystemFlag(flag);
        IMailFolder folder = RequireWritableFolder();
        return ChunkedAsync(
            ImapOperation.Store,
            Split(range),
            (chunk, ct) => value
                ? folder.AddFlagsAsync(chunk, flags, true, ct)
                : folder.RemoveFlagsAsync(chunk, flags, true, ct),
            cancellationToken);
    }

    /// <summary>
    /// 加上或去掉一個關鍵字：<c>UID STORE &lt;uids&gt; +FLAGS.SILENT (&lt;關鍵字&gt;)</c> 或 <c>-FLAGS.SILENT</c>，例如已轉寄的
    /// <c>$Forwarded</c>。只動這一個關鍵字，系統旗標與其他關鍵字保留；不使用 <c>UNCHANGEDSINCE</c>。冪等。
    /// </summary>
    /// <param name="uids">目標的 UID，在開啟的資料夾中。</param>
    /// <param name="keyword">關鍵字，不能是以 <c>\</c> 開頭的系統旗標，也不能含有空白或括號。</param>
    /// <param name="value">加上（<see langword="true"/>）或去掉（<see langword="false"/>）。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="MailErrorException">失敗。</exception>
    /// <exception cref="ArgumentException">關鍵字不合法，或 UID 含有 0 或 4294967295。</exception>
    /// <exception cref="InvalidOperationException">沒有以讀寫開啟資料夾。</exception>
    public Task StoreKeywordAsync(IEnumerable<uint> uids, string keyword, bool value, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(keyword);
        if (keyword[0] == '\\' || keyword.Any(c => c <= ' ' || c is '(' or ')' or '{' or '%' or '*' or '"' or '\\' or ']' || c > '~'))
        {
            throw new ArgumentException("A keyword is an atom that is not a system flag.", nameof(keyword));
        }

        IMailFolder folder = RequireWritableFolder();
        string[] keywords = [keyword];
        return ChunkedAsync(
            ImapOperation.Store,
            uids,
            (chunk, ct) => folder.StoreAsync(chunk, new StoreFlagsRequest(value ? StoreAction.Add : StoreAction.Remove, keywords) { Silent = true }, ct),
            cancellationToken);
    }

    /// <summary>
    /// 加上或去掉一個 Gmail 標籤：<c>UID STORE &lt;uids&gt; +X-GM-LABELS (&lt;標籤&gt;)</c> 或 <c>-X-GM-LABELS</c>。
    /// 只動這一個標籤，使用者其他的分類保留。冪等。
    /// </summary>
    /// <param name="uids">目標的 UID，在開啟的資料夾（所有郵件）中。</param>
    /// <param name="label">標籤：收件匣是 <c>\Inbox</c>，其他以路徑表示。</param>
    /// <param name="value">加上（<see langword="true"/>）或去掉（<see langword="false"/>）。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="MailErrorException">失敗。</exception>
    /// <exception cref="ArgumentException">UID 含有 0 或 4294967295。</exception>
    /// <exception cref="InvalidOperationException">沒有以讀寫開啟資料夾，或伺服器沒有 Gmail 的擴充。</exception>
    public Task StoreLabelAsync(IEnumerable<uint> uids, string label, bool value, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(label);
        if (!Capabilities.GmailExtensions)
        {
            throw new InvalidOperationException("Labels are stored with X-GM-LABELS, which this server does not support.");
        }

        IMailFolder folder = RequireWritableFolder();
        string[] labels = [label];
        return ChunkedAsync(
            ImapOperation.Store,
            uids,
            (chunk, ct) => value
                ? folder.AddLabelsAsync(chunk, labels, true, ct)
                : folder.RemoveLabelsAsync(chunk, labels, true, ct),
            cancellationToken);
    }

    /// <summary>
    /// 搬移到另一個資料夾：<c>UID MOVE &lt;uids&gt; &lt;目的地&gt;</c>。不採用 COPYUID 回應的新 UID
    /// （有些伺服器會錯配），搬移後的副本由目的資料夾的同步以識別鍵繫結。
    /// </summary>
    /// <param name="uids">目標的 UID，在開啟的資料夾中。</param>
    /// <param name="destination">目的資料夾的路徑。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="MailErrorException">失敗；目的資料夾不存在時是 <see cref="MailErrorReason.FolderMissing"/>。</exception>
    /// <exception cref="ArgumentException">UID 含有 0 或 4294967295。</exception>
    /// <exception cref="InvalidOperationException">沒有以讀寫開啟資料夾，或伺服器沒有 MOVE。</exception>
    public Task MoveAsync(IEnumerable<uint> uids, string destination, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(destination);
        if (!Capabilities.Move)
        {
            throw new InvalidOperationException("This server does not support MOVE; copy, mark deleted and UID EXPUNGE instead.");
        }

        IMailFolder folder = RequireWritableFolder();
        return ChunkedAsync(
            ImapOperation.Move,
            uids,
            async (chunk, ct) =>
            {
                IMailFolder target = await _client.GetFolderAsync(destination, ct);
                await folder.MoveToAsync(chunk, target, ct);
            },
            cancellationToken);
    }

    /// <summary>
    /// 複製到另一個資料夾：<c>UID COPY &lt;uids&gt; &lt;目的地&gt;</c>。沒有 MOVE 時搬移的第一步；
    /// 同樣不採用 COPYUID 回應的新 UID。
    /// </summary>
    /// <param name="uids">目標的 UID，在開啟的資料夾中。</param>
    /// <param name="destination">目的資料夾的路徑。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="MailErrorException">失敗；目的資料夾不存在時是 <see cref="MailErrorReason.FolderMissing"/>。</exception>
    /// <exception cref="ArgumentException">UID 含有 0 或 4294967295。</exception>
    /// <exception cref="InvalidOperationException">
    /// 沒有以讀寫開啟資料夾，或伺服器沒有 UIDPLUS（沒有 UIDPLUS 時複製會改以序號指稱郵件，而且接下來的清除無法只針對這些郵件）。
    /// </exception>
    public Task CopyAsync(IEnumerable<uint> uids, string destination, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(destination);
        RequireUidPlus();
        IMailFolder folder = RequireWritableFolder();
        return ChunkedAsync(
            ImapOperation.Copy,
            uids,
            async (chunk, ct) =>
            {
                IMailFolder target = await _client.GetFolderAsync(destination, ct);
                await folder.CopyToAsync(chunk, target, ct);
            },
            cancellationToken);
    }

    /// <summary>
    /// 只清除指定的 UID：<c>UID EXPUNGE &lt;uids&gt;</c>。其他用戶端剛標記刪除的郵件不受影響。冪等。
    /// </summary>
    /// <param name="uids">要清除的 UID，都已經標記刪除。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="MailErrorException">失敗。</exception>
    /// <exception cref="ArgumentException">UID 含有 0 或 4294967295。</exception>
    /// <exception cref="InvalidOperationException">沒有以讀寫開啟資料夾，或伺服器沒有 UIDPLUS。</exception>
    public Task ExpungeAsync(IEnumerable<uint> uids, CancellationToken cancellationToken = default)
    {
        RequireUidPlus();
        IReadOnlyList<IReadOnlyList<UidRange>> chunks = Chunks(uids);
        IMailFolder folder = RequireWritableFolder();
        return ChunkedAsync(ImapOperation.Expunge, chunks, (chunk, ct) => folder.ExpungeAsync(chunk, ct), cancellationToken);
    }

    /// <summary>
    /// 只清除一整段 UID 範圍中標記刪除的郵件：<c>UID EXPUNGE &lt;範圍&gt;</c>（清空資料夾的上界範圍）。
    /// 範圍之後才到達的郵件不受影響。
    /// </summary>
    /// <param name="range">UID 範圍。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="MailErrorException">失敗。</exception>
    /// <exception cref="InvalidOperationException">沒有以讀寫開啟資料夾，或伺服器沒有 UIDPLUS。</exception>
    public Task ExpungeAsync(UidRange range, CancellationToken cancellationToken = default)
    {
        RequireUidPlus();
        IMailFolder folder = RequireWritableFolder();
        return ChunkedAsync(ImapOperation.Expunge, Split(range), (chunk, ct) => folder.ExpungeAsync(chunk, ct), cancellationToken);
    }

    /// <summary>
    /// 清除資料夾中所有標記刪除的郵件：一般 <c>EXPUNGE</c>。任何用戶端標記刪除的郵件都會被永久清除，
    /// 所以只用在使用者確認過的清空資料夾，而且只在伺服器沒有 UIDPLUS 時。
    /// </summary>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="MailErrorException">失敗。</exception>
    /// <exception cref="InvalidOperationException">沒有以讀寫開啟資料夾。</exception>
    public Task ExpungeAllAsync(CancellationToken cancellationToken = default)
    {
        IMailFolder folder = RequireWritableFolder();
        return RunAsync(
            ImapOperation.Expunge,
            async ct =>
            {
                await folder.ExpungeAsync(ct);
                return true;
            },
            cancellationToken);
    }

    /// <summary>
    /// 這些 UID 中伺服器上還存在的：<c>UID SEARCH UID &lt;uids&gt;</c>。核對搬移的結果時用它判斷哪些目標還在來源。
    /// </summary>
    /// <param name="uids">要查的 UID；空的時候不送任何命令。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>由小到大、仍然存在的 UID。</returns>
    /// <exception cref="MailErrorException">失敗，或伺服器回應 <c>[MESSAGELIMIT]</c>（結果不完整）。</exception>
    /// <exception cref="ArgumentException">UID 含有 0 或 4294967295。</exception>
    /// <exception cref="InvalidOperationException">沒有開啟資料夾。</exception>
    public Task<IReadOnlyList<uint>> SearchExistingAsync(IEnumerable<uint> uids, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<IReadOnlyList<UidRange>> chunks = Chunks(uids);
        IMailFolder folder = RequireFolder();
        return RunAsync<IReadOnlyList<uint>>(
            ImapOperation.Search,
            async ct =>
            {
                var found = new SortedSet<uint>();
                foreach (IReadOnlyList<UidRange> chunk in chunks)
                {
                    _observer.BeginCommand();
                    IList<UniqueId> result = await folder.SearchAsync(SearchQuery.Uids(UniqueIds(chunk)), ct);
                    ThrowIfMessageLimit();
                    found.UnionWith(result.Select(u => u.Id).Where(uid => chunk.Any(range => range.Contains(uid))));
                }

                return [.. found];
            },
            cancellationToken);
    }

    private static MessageFlags SystemFlag(ImapFlagSet flag) => flag switch
    {
        ImapFlagSet.Seen => MessageFlags.Seen,
        ImapFlagSet.Flagged => MessageFlags.Flagged,
        ImapFlagSet.Answered => MessageFlags.Answered,
        ImapFlagSet.Draft => MessageFlags.Draft,
        ImapFlagSet.Deleted => MessageFlags.Deleted,
        _ => throw new ArgumentException("A store changes exactly one system flag.", nameof(flag)),
    };

    /// <summary>把一整段範圍拆成多個命令，每個不超過伺服器的 MESSAGELIMIT。</summary>
    private IReadOnlyList<IReadOnlyList<UidRange>> Split(UidRange range) =>
        UidSets.Split([range], UidSets.MaxSetLength, Capabilities.MessageLimit);

    private Task<bool> ChunkedAsync(
        ImapOperation operation,
        IEnumerable<uint> uids,
        Func<IList<UniqueId>, CancellationToken, Task> action,
        CancellationToken cancellationToken) =>
        ChunkedAsync(operation, Chunks(uids), action, cancellationToken);

    /// <summary>把 UID 集合拆成多個命令依序送出；每一段都是一個新的命令，失敗時停在那一段。</summary>
    private Task<bool> ChunkedAsync(
        ImapOperation operation,
        IReadOnlyList<IReadOnlyList<UidRange>> chunks,
        Func<IList<UniqueId>, CancellationToken, Task> action,
        CancellationToken cancellationToken)
    {
        return RunAsync(
            operation,
            async ct =>
            {
                foreach (IReadOnlyList<UidRange> chunk in chunks)
                {
                    _observer.BeginCommand();
                    await action(UniqueIds(chunk), ct);
                }

                return true;
            },
            cancellationToken);
    }

    private void RequireUidPlus()
    {
        if (!Capabilities.UidPlus)
        {
            throw new InvalidOperationException("This server does not support UIDPLUS; expunging would also remove messages another client marked deleted.");
        }
    }

    private IMailFolder RequireWritableFolder()
    {
        lock (_lock)
        {
            return _folder is { Access: FolderAccess.ReadWrite } folder
                ? folder
                : throw new InvalidOperationException("No folder is open for writing; call SelectAsync first.");
        }
    }
}
