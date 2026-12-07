using MailDesk.Core.Accounts;
using MailDesk.Core.Sync;
using MailKit;
using MailKit.Search;
using MimeKit;

namespace MailDesk.Infrastructure.Protocols.Imap;

/// <summary>APPEND 成功時伺服器以 APPENDUID 回報的新副本。</summary>
/// <param name="UidValidity">資料夾的世代（UIDVALIDITY）。</param>
/// <param name="Uid">新副本的 UID。</param>
public sealed record AppendedCopy(uint UidValidity, uint Uid);

/// <summary>核對伺服器上的副本時抓取的一封郵件。</summary>
/// <param name="Uid">UID。</param>
/// <param name="MessageId">ENVELOPE 中的 Message-ID（不含角括號）；郵件沒有時為 <see langword="null"/>。</param>
/// <param name="Headers">
/// 要求的標頭中郵件有的那些：名稱（以要求時的寫法為鍵，不分大小寫）到展開折行、去掉前後空白的原始值（不解碼）。
/// </param>
/// <param name="GmailMessageId">X-GM-MSGID；只有伺服器宣告 Gmail 的擴充時才要求，其他伺服器為 <see langword="null"/>。</param>
public sealed record CopySummary(uint Uid, string? MessageId, IReadOnlyDictionary<string, string> Headers, ulong? GmailMessageId);

/// <summary>
/// 寄出類工作（草稿上傳、寄件副本）的命令：附加一封郵件並取得 APPENDUID、以 Message-ID 找候選、
/// 抓取 ENVELOPE 與指定的標頭核對候選，以及 Gmail 以 X-GM-MSGID 找到或取得郵件在開啟的信箱中的 UID。
/// </summary>
/// <remarks>
/// <para>
/// 這些命令都不清除任何郵件；刪除舊副本用 <see cref="StoreFlagAsync(IEnumerable{uint}, ImapFlagSet, bool, CancellationToken)"/>
/// 加 <see cref="ExpungeAsync(IEnumerable{uint}, CancellationToken)"/>，只清除指定的 UID。
/// </para>
/// <para>
/// 以 Message-ID 搜尋是子字串比對（<c>a@example.com</c> 也會找到 <c>xa@example.com</c>），所以搜尋的結果只是候選，
/// 一定要再以 <see cref="FetchCopiesAsync"/> 的 ENVELOPE 比對完全相同的 Message-ID。
/// </para>
/// </remarks>
public sealed partial class ImapSession
{
    /// <summary>
    /// 把一封郵件附加到資料夾：<c>APPEND &lt;資料夾&gt; (&lt;旗標&gt;) {n+}</c>。位元組必須是規範形式（CRLF、以換行結尾、7 位元），
    /// 伺服器保存的位元組才與傳入的完全相同。不需要開啟資料夾，也不改變開啟中的資料夾。
    /// </summary>
    /// <param name="path">資料夾的完整路徑（使用標籤的帳號可以是標籤的信箱，例如草稿標籤）。</param>
    /// <param name="message">郵件的位元組。</param>
    /// <param name="flags">附加時的旗標；不能包含刪除。</param>
    /// <param name="cancellationToken">取消；命令送出之後取消會中斷連線，伺服器是否已經保存只能事後核對。</param>
    /// <returns>伺服器以 APPENDUID 回報的新副本；伺服器沒有回報時為 <see langword="null"/>（郵件仍可能已經保存，要以 Message-ID 核對）。</returns>
    /// <exception cref="MailErrorException">
    /// 失敗；資料夾不存在（<c>[TRYCREATE]</c>）時是 <see cref="MailErrorReason.FolderMissing"/>。
    /// 連線在命令送出之後中斷時伺服器可能已經保存了郵件（與送出之前中斷無法分辨），要以 Message-ID 核對，不能直接重做。
    /// </exception>
    /// <exception cref="ArgumentException">路徑或郵件是空的，或旗標包含刪除。</exception>
    public Task<AppendedCopy?> AppendAsync(string path, ReadOnlyMemory<byte> message, ImapFlagSet flags, CancellationToken cancellationToken = default) =>
        AppendAsync(path, message, flags, internalDate: null, cancellationToken);

    /// <summary>
    /// 同 <see cref="AppendAsync(string, ReadOnlyMemory{byte}, ImapFlagSet, CancellationToken)"/>，並指定伺服器上的接收時間（INTERNALDATE），
    /// 例如把舊的郵件放回伺服器時保留它原本的時間，郵件才不會在依接收時間排序的清單中顯示成剛收到的。
    /// </summary>
    /// <param name="path">資料夾的完整路徑。</param>
    /// <param name="message">郵件的位元組。</param>
    /// <param name="flags">附加時的旗標；不能包含刪除。</param>
    /// <param name="internalDate">接收時間；<see langword="null"/> 時由伺服器決定（通常是現在）。</param>
    /// <param name="cancellationToken">取消；同上。</param>
    public Task<AppendedCopy?> AppendAsync(string path, ReadOnlyMemory<byte> message, ImapFlagSet flags, DateTimeOffset? internalDate, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (message.IsEmpty)
        {
            throw new ArgumentException("The message to append is empty.", nameof(message));
        }

        if ((flags & ImapFlagSet.Deleted) != 0)
        {
            throw new ArgumentException("A message is never appended marked deleted.", nameof(flags));
        }

        MessageFlags appendFlags = AppendFlags(flags);
        byte[] bytes = message.ToArray();
        return RunAsync<AppendedCopy?>(
            ImapOperation.Append,
            async ct =>
            {
                IMailFolder folder = await _client.GetFolderAsync(path, ct);
                using var stream = new MemoryStream(bytes, writable: false);
                using MimeMessage parsed = MimeMessage.Load(stream, ct);
                UniqueId? assigned = await folder.AppendAsync(new AppendRequest(parsed, appendFlags) { InternalDate = internalDate }, ct);
                return assigned is { IsValid: true } uid && uid.Validity > 0 ? new AppendedCopy(uid.Validity, uid.Id) : null;
            },
            cancellationToken);
    }

    /// <summary>
    /// 開啟的資料夾中 Message-ID 標頭含有這個值的郵件：<c>UID SEARCH HEADER Message-ID &lt;值&gt;</c>。
    /// 這是子字串比對，結果只是候選。
    /// </summary>
    /// <param name="messageId">Message-ID，可以帶角括號（搜尋時去掉）。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>由小到大的候選 UID。</returns>
    /// <exception cref="MailErrorException">失敗，或伺服器回應 <c>[MESSAGELIMIT]</c>（結果不完整）。</exception>
    /// <exception cref="ArgumentException">Message-ID 是空的。</exception>
    /// <exception cref="InvalidOperationException">沒有開啟資料夾。</exception>
    public Task<IReadOnlyList<uint>> SearchMessageIdAsync(string messageId, CancellationToken cancellationToken = default)
    {
        string value = Unbracketed(messageId);
        if (value.Length == 0)
        {
            throw new ArgumentException("The Message-ID to search for is empty.", nameof(messageId));
        }

        IMailFolder folder = RequireFolder();
        return RunAsync<IReadOnlyList<uint>>(
            ImapOperation.Search,
            async ct =>
            {
                IList<UniqueId> found = await folder.SearchAsync(SearchQuery.HeaderContains("Message-ID", value), ct);
                ThrowIfMessageLimit();
                return [.. found.Select(uid => uid.Id).Distinct().Order()];
            },
            cancellationToken);
    }

    /// <summary>
    /// 抓取開啟的資料夾中這些郵件的 UID、ENVELOPE 與指定的標頭（<c>BODY.PEEK[HEADER.FIELDS (...)]</c>，不會把郵件標為已讀）；
    /// 伺服器宣告 Gmail 的擴充時一併取得 X-GM-MSGID。已不存在的 UID 不在結果中。
    /// </summary>
    /// <param name="uids">UID；空的時候不送任何命令。集合會被壓縮並拆成多個命令。</param>
    /// <param name="headers">要取得的標頭名稱，例如 <c>X-MailDesk-Draft-Revision</c>；可以是空的。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>依 UID 由小到大。</returns>
    /// <exception cref="MailErrorException">失敗。</exception>
    /// <exception cref="ArgumentException">UID 含有 0 或 4294967295。</exception>
    /// <exception cref="InvalidOperationException">沒有開啟資料夾。</exception>
    public Task<IReadOnlyList<CopySummary>> FetchCopiesAsync(IEnumerable<uint> uids, IReadOnlyList<string> headers, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(headers);
        IReadOnlyList<IReadOnlyList<UidRange>> chunks = Chunks(uids);
        IMailFolder folder = RequireFolder();
        MessageSummaryItems items = MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope;
        if (Capabilities.GmailExtensions)
        {
            items |= MessageSummaryItems.GMailMessageId;
        }

        FetchRequest request = headers.Count > 0 ? new FetchRequest(items) { Headers = new HeaderSet(headers) } : new FetchRequest(items);
        bool gmail = Capabilities.GmailExtensions;
        return RunAsync<IReadOnlyList<CopySummary>>(
            ImapOperation.Fetch,
            async ct =>
            {
                var found = new SortedDictionary<uint, CopySummary>();
                foreach (IReadOnlyList<UidRange> chunk in chunks)
                {
                    _observer.BeginCommand();
                    foreach (IMessageSummary summary in await folder.FetchAsync(UniqueIds(chunk), request, ct))
                    {
                        if (!summary.UniqueId.IsValid || !chunk.Any(range => range.Contains(summary.UniqueId.Id)))
                        {
                            continue;
                        }

                        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        foreach (string header in headers)
                        {
                            if (SummaryMapper.RawHeader(summary.Headers, header) is { } value)
                            {
                                values[header] = value;
                            }
                        }

                        found[summary.UniqueId.Id] = new CopySummary(
                            summary.UniqueId.Id,
                            summary.Envelope?.MessageId,
                            values,
                            gmail ? summary.GMailMessageId : null);
                    }
                }

                return [.. found.Values];
            },
            cancellationToken);
    }

    /// <summary>
    /// 開啟的信箱中 X-GM-MSGID 等於這個值的郵件：<c>UID SEARCH X-GM-MSGID &lt;值&gt;</c>。使用標籤的帳號以它在草稿標籤的信箱
    /// 找到一封郵件在那裡的 UID（同一封郵件在每個標籤的信箱中 UID 都不同）。
    /// </summary>
    /// <param name="gmailMessageId">X-GM-MSGID。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>由小到大的 UID；郵件不在這個信箱時是空的。</returns>
    /// <exception cref="MailErrorException">失敗。</exception>
    /// <exception cref="InvalidOperationException">沒有開啟資料夾，或伺服器沒有 Gmail 的擴充。</exception>
    public Task<IReadOnlyList<uint>> SearchGmailMessageIdAsync(ulong gmailMessageId, CancellationToken cancellationToken = default)
    {
        if (!Capabilities.GmailExtensions)
        {
            throw new InvalidOperationException("X-GM-MSGID needs the Gmail extensions, which this server does not support.");
        }

        IMailFolder folder = RequireFolder();
        return RunAsync<IReadOnlyList<uint>>(
            ImapOperation.Search,
            async ct =>
            {
                IList<UniqueId> found = await folder.SearchAsync(SearchQuery.GMailMessageId(gmailMessageId), ct);
                ThrowIfMessageLimit();
                return [.. found.Select(uid => uid.Id).Distinct().Order()];
            },
            cancellationToken);
    }

    /// <summary>
    /// 開啟的信箱中這些郵件的 X-GM-MSGID：<c>UID FETCH &lt;uids&gt; (UID X-GM-MSGID)</c>。附加到草稿標籤的信箱之後，
    /// 以它取得新副本的 X-GM-MSGID（郵件在所有郵件中的識別鍵）。
    /// </summary>
    /// <param name="uids">UID；空的時候不送任何命令。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>UID 到 X-GM-MSGID；已不存在或伺服器沒有回報的 UID 不在其中。</returns>
    /// <exception cref="MailErrorException">失敗。</exception>
    /// <exception cref="ArgumentException">UID 含有 0 或 4294967295。</exception>
    /// <exception cref="InvalidOperationException">沒有開啟資料夾，或伺服器沒有 Gmail 的擴充。</exception>
    public Task<IReadOnlyDictionary<uint, ulong>> FetchGmailMessageIdsAsync(IEnumerable<uint> uids, CancellationToken cancellationToken = default)
    {
        if (!Capabilities.GmailExtensions)
        {
            throw new InvalidOperationException("X-GM-MSGID needs the Gmail extensions, which this server does not support.");
        }

        IReadOnlyList<IReadOnlyList<UidRange>> chunks = Chunks(uids);
        IMailFolder folder = RequireFolder();
        var request = new FetchRequest(MessageSummaryItems.UniqueId | MessageSummaryItems.GMailMessageId);
        return RunAsync<IReadOnlyDictionary<uint, ulong>>(
            ImapOperation.Fetch,
            async ct =>
            {
                var found = new SortedDictionary<uint, ulong>();
                foreach (IReadOnlyList<UidRange> chunk in chunks)
                {
                    _observer.BeginCommand();
                    foreach (IMessageSummary summary in await folder.FetchAsync(UniqueIds(chunk), request, ct))
                    {
                        if (summary.UniqueId.IsValid && chunk.Any(range => range.Contains(summary.UniqueId.Id)) && summary.GMailMessageId is { } id)
                        {
                            found[summary.UniqueId.Id] = id;
                        }
                    }
                }

                return found;
            },
            cancellationToken);
    }

    private static MessageFlags AppendFlags(ImapFlagSet flags)
    {
        MessageFlags result = MessageFlags.None;
        if ((flags & ImapFlagSet.Seen) != 0)
        {
            result |= MessageFlags.Seen;
        }

        if ((flags & ImapFlagSet.Answered) != 0)
        {
            result |= MessageFlags.Answered;
        }

        if ((flags & ImapFlagSet.Flagged) != 0)
        {
            result |= MessageFlags.Flagged;
        }

        if ((flags & ImapFlagSet.Draft) != 0)
        {
            result |= MessageFlags.Draft;
        }

        return result;
    }

    private static string Unbracketed(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        string trimmed = value.Trim();
        return trimmed.Length >= 2 && trimmed[0] == '<' && trimmed[^1] == '>' ? trimmed[1..^1].Trim() : trimmed;
    }
}
