using MailDesk.Core.Accounts;
using MailDesk.Core.Sync;
using MailKit;
using MailKit.Search;

namespace MailDesk.Infrastructure.Protocols.Imap;

/// <summary>同步的命令：旗標摘要、完整摘要、存在的 UID 與數量、按部分下載。</summary>
public sealed partial class ImapSession
{
    /// <summary>按部分下載時每個命令取得的位元組數。</summary>
    public const int DownloadChunkSize = 1024 * 1024;

    /// <summary>
    /// 抓取範圍的旗標摘要：<c>UID FETCH &lt;範圍&gt; (UID FLAGS [MODSEQ] [X-GM-LABELS])</c>。
    /// 指定 <paramref name="changedSince"/> 時加上 <c>CHANGEDSINCE</c>，只回傳 MODSEQ 大於它的郵件；QRESYNC 已啟用時
    /// 一併加上 <c>VANISHED</c>，被刪除的 UID 在 <see cref="FetchResult{T}.Vanished"/>。
    /// </summary>
    /// <param name="range">UID 範圍，涵蓋的 UID 數不超過伺服器的 MESSAGELIMIT。</param>
    /// <param name="changedSince">只取得這個 MODSEQ 之後的變更；需要開啟的資料夾有 HIGHESTMODSEQ。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>收到的摘要與結果是否完整；失敗時不擲出例外，錯誤在結果中，已收到的摘要仍然交回。</returns>
    /// <exception cref="ArgumentException">範圍超過 MESSAGELIMIT，或含有無法不以 <c>*</c> 寫出的 UID 4294967295。</exception>
    /// <exception cref="InvalidOperationException">沒有開啟資料夾，或指定了 <paramref name="changedSince"/> 而資料夾沒有 HIGHESTMODSEQ。</exception>
    public Task<FetchResult<FlagSummary>> FetchFlagsAsync(UidRange range, ulong? changedSince = null, CancellationToken cancellationToken = default)
    {
        CheckLimit(range);
        if (changedSince is not null)
        {
            ArgumentOutOfRangeException.ThrowIfZero(changedSince.Value, nameof(changedSince));
            lock (_lock)
            {
                if (_folderState?.HighestModSeq is null)
                {
                    throw new InvalidOperationException("CHANGEDSINCE needs an open folder that reports a HIGHESTMODSEQ.");
                }
            }
        }

        return FetchAsync([[range]], FlagRequest(changedSince), FlagMapper, changedSince is not null, cancellationToken);
    }

    /// <summary>抓取一組 UID 的旗標摘要；集合會被壓縮成區間並拆成多個命令（每個不超過 8,000 位元組與 MESSAGELIMIT）。</summary>
    /// <param name="uids">UID；空的時候不送任何命令。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="ArgumentException">含有 0 或 4294967295。</exception>
    /// <exception cref="InvalidOperationException">沒有開啟資料夾。</exception>
    public Task<FetchResult<FlagSummary>> FetchFlagsAsync(IEnumerable<uint> uids, CancellationToken cancellationToken = default) =>
        FetchAsync(Chunks(uids), FlagRequest(null), FlagMapper, false, cancellationToken);

    /// <summary>
    /// 抓取範圍的完整摘要：UID、FLAGS、INTERNALDATE、RFC822.SIZE、ENVELOPE、BODYSTRUCTURE、References 與退訂標頭；
    /// 有 CONDSTORE 時加 MODSEQ，伺服器宣告 PREVIEW 時加預覽文字，使用標籤的帳號加 X-GM-MSGID、X-GM-THRID、X-GM-LABELS。
    /// </summary>
    /// <param name="range">UID 範圍，涵蓋的 UID 數不超過伺服器的 MESSAGELIMIT。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>收到的摘要與結果是否完整；失敗時不擲出例外，錯誤在結果中，已收到的摘要仍然交回。</returns>
    /// <exception cref="ArgumentException">範圍超過 MESSAGELIMIT，或含有 UID 4294967295。</exception>
    /// <exception cref="InvalidOperationException">沒有開啟資料夾。</exception>
    public Task<FetchResult<FullMessageSummary>> FetchSummariesAsync(UidRange range, CancellationToken cancellationToken = default)
    {
        CheckLimit(range);
        return FetchAsync([[range]], SummaryRequest(), SummaryMapperFor, false, cancellationToken);
    }

    /// <summary>抓取一組 UID 的完整摘要（例如核對時補上缺少的副本）；集合會被壓縮並拆成多個命令。</summary>
    /// <param name="uids">UID；空的時候不送任何命令。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="ArgumentException">含有 0 或 4294967295。</exception>
    /// <exception cref="InvalidOperationException">沒有開啟資料夾。</exception>
    public Task<FetchResult<FullMessageSummary>> FetchSummariesAsync(IEnumerable<uint> uids, CancellationToken cancellationToken = default) =>
        FetchAsync(Chunks(uids), SummaryRequest(), SummaryMapperFor, false, cancellationToken);

    /// <summary>範圍內伺服器上存在的 UID：<c>UID SEARCH UID &lt;範圍&gt;</c>。</summary>
    /// <param name="range">UID 範圍，涵蓋的 UID 數不超過伺服器的 MESSAGELIMIT。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>由小到大的 UID；一定是完整的結果。</returns>
    /// <exception cref="MailErrorException">
    /// 失敗，或伺服器回應 <c>[MESSAGELIMIT]</c>（結果不完整，不能用來推論刪除；診斷碼含 <c>MESSAGELIMIT</c>）。
    /// </exception>
    /// <exception cref="ArgumentException">範圍超過 MESSAGELIMIT，或含有 UID 4294967295。</exception>
    /// <exception cref="InvalidOperationException">沒有開啟資料夾。</exception>
    public Task<IReadOnlyList<uint>> SearchExistingAsync(UidRange range, CancellationToken cancellationToken = default)
    {
        CheckLimit(range);
        IMailFolder folder = RequireFolder();
        return RunAsync<IReadOnlyList<uint>>(
            ImapOperation.Search,
            async ct =>
            {
                IList<UniqueId> found = await folder.SearchAsync(SearchQuery.Uids(UniqueIds([range])), ct);
                ThrowIfMessageLimit();
                return [.. found.Select(u => u.Id).Where(range.Contains).Distinct().Order()];
            },
            cancellationToken);
    }

    /// <summary>範圍內伺服器上存在的郵件數：<c>UID SEARCH RETURN (COUNT) UID &lt;範圍&gt;</c>。需要 ESEARCH。</summary>
    /// <param name="range">UID 範圍，涵蓋的 UID 數不超過伺服器的 MESSAGELIMIT。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="MailErrorException">失敗，或伺服器回應 <c>[MESSAGELIMIT]</c>（數量不完整）。</exception>
    /// <exception cref="ArgumentException">範圍超過 MESSAGELIMIT，或含有 UID 4294967295。</exception>
    /// <exception cref="InvalidOperationException">沒有開啟資料夾，或伺服器沒有 ESEARCH（改用 <see cref="SearchExistingAsync(UidRange, CancellationToken)"/>）。</exception>
    public Task<int> CountExistingAsync(UidRange range, CancellationToken cancellationToken = default)
    {
        CheckLimit(range);
        if (!Capabilities.ESearch)
        {
            throw new InvalidOperationException("Counting needs ESEARCH; search for the existing UIDs instead.");
        }

        IMailFolder folder = RequireFolder();
        return RunAsync(
            ImapOperation.Search,
            async ct =>
            {
                SearchResults results = await folder.SearchAsync(SearchOptions.Count, SearchQuery.Uids(UniqueIds([range])), ct);
                ThrowIfMessageLimit();
                return results.Count;
            },
            cancellationToken);
    }

    /// <summary>
    /// 把一封郵件的一個部分（或完整原始內容）寫入 <paramref name="destination"/>：以 <c>BODY.PEEK[&lt;部分&gt;]&lt;位移.長度&gt;</c>
    /// 每次 1 MB 依序下載，不把整個部分放在記憶體中。寫入的是伺服器傳回的原始位元組（尚未解除傳輸編碼）。
    /// </summary>
    /// <param name="uid">郵件的 UID，在開啟的資料夾中。</param>
    /// <param name="partSpecifier">部分編號（<see cref="BodyStructurePart.PartSpecifier"/>，例如 <c>1.2</c>）；空字串表示完整原始內容。</param>
    /// <param name="destination">寫入的串流；失敗或取消時其中可能已有部分資料，由呼叫端捨棄。</param>
    /// <param name="progress">每段寫入後回報累計的位元組數。</param>
    /// <param name="cancellationToken">取消；命令進行中取消會中斷連線。</param>
    /// <exception cref="MailErrorException">失敗；郵件已不存在時是 <see cref="MailErrorReason.MessageMissing"/>。</exception>
    /// <exception cref="ArgumentException">部分編號不是數字與點組成，或 UID 是 0。</exception>
    /// <exception cref="InvalidOperationException">沒有開啟資料夾。</exception>
    public Task DownloadAsync(uint uid, string partSpecifier, Stream destination, IProgress<long>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(uid);
        ArgumentNullException.ThrowIfNull(partSpecifier);
        ArgumentNullException.ThrowIfNull(destination);
        if (partSpecifier.Length > 0 && !partSpecifier.Split('.').All(p => p.Length > 0 && p.All(char.IsAsciiDigit)))
        {
            throw new ArgumentException("A part specifier is a dotted list of part numbers, or empty for the whole message.", nameof(partSpecifier));
        }

        IMailFolder folder = RequireFolder();
        return RunAsync(
            ImapOperation.Download,
            async ct =>
            {
                long offset = 0;
                while (true)
                {
                    _observer.BeginCommand();
                    using Stream piece = await folder.GetStreamAsync(new UniqueId(uid), partSpecifier, offset, DownloadChunkSize, ct);
                    long length = piece.Length;
                    await piece.CopyToAsync(destination, ct);
                    offset += length;
                    progress?.Report(offset);
                    if (length < DownloadChunkSize)
                    {
                        return true;
                    }
                }
            },
            cancellationToken);
    }

    private static FlagSummary FlagMapper(IMessageSummary summary, bool usesLabels) => SummaryMapper.ToFlagSummary(summary, usesLabels);

    private static FullMessageSummary SummaryMapperFor(IMessageSummary summary, bool usesLabels) => SummaryMapper.ToFullSummary(summary, usesLabels);

    private FetchRequest FlagRequest(ulong? changedSince)
    {
        MessageSummaryItems items = MessageSummaryItems.UniqueId | MessageSummaryItems.Flags;
        if (Capabilities.CondStore)
        {
            items |= MessageSummaryItems.ModSeq;
        }

        if (Capabilities.GmailExtensions)
        {
            items |= MessageSummaryItems.GMailLabels;
        }

        return new FetchRequest(items) { ChangedSince = changedSince };
    }

    private FetchRequest SummaryRequest()
    {
        MessageSummaryItems items = MessageSummaryItems.UniqueId | MessageSummaryItems.Flags | MessageSummaryItems.InternalDate
            | MessageSummaryItems.Size | MessageSummaryItems.Envelope | MessageSummaryItems.BodyStructure | MessageSummaryItems.References;
        if (Capabilities.CondStore)
        {
            items |= MessageSummaryItems.ModSeq;
        }

        // 伺服器沒有 PREVIEW 時不要求：MailKit 會改為自行下載每封郵件的文字部分來產生預覽
        if (Capabilities.Preview)
        {
            items |= MessageSummaryItems.PreviewText;
        }

        if (Capabilities.GmailExtensions)
        {
            items |= MessageSummaryItems.GMailMessageId | MessageSummaryItems.GMailThreadId | MessageSummaryItems.GMailLabels;
        }

        return new FetchRequest(items)
        {
            Headers = new HeaderSet([SummaryMapper.ListUnsubscribeHeader, SummaryMapper.ListUnsubscribePostHeader]),
        };
    }

    /// <summary>
    /// 依序執行每一段的抓取。收到的資料（包括中斷前在事件中收到的）都放進結果；某一段失敗時停止，結果標為不完整並附上錯誤；
    /// 回應帶 <c>[MESSAGELIMIT]</c> 時標為不完整，但繼續抓取其他段，盡量取得資料。
    /// </summary>
    private async Task<FetchResult<T>> FetchAsync<T>(
        IReadOnlyList<IReadOnlyList<UidRange>> chunks,
        FetchRequest request,
        Func<IMessageSummary, bool, T> map,
        bool onlyChanges,
        CancellationToken cancellationToken)
    {
        IMailFolder folder = RequireFolder();
        var received = new SortedDictionary<uint, T>();
        var vanished = new SortedSet<uint>();
        bool messageLimit = false;
        MailError? error = null;
        Enter();
        try
        {
            foreach (IReadOnlyList<UidRange> chunk in chunks)
            {
                _observer.BeginCommand();
                var collector = new FetchCollector();
                lock (_lock)
                {
                    _collector = collector;
                }

                IList<IMessageSummary>? summaries = null;
                try
                {
                    summaries = await folder.FetchAsync(UniqueIds(chunk), request, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    MarkBrokenIfDisconnected();
                    throw;
                }
                catch (Exception ex) when (IsProtocolFailure(ex))
                {
                    MarkBrokenIfDisconnected();
                    error = ImapErrorClassifier.Classify(ex, ImapOperation.Fetch);
                    OperationFailed(_logger, ImapOperation.Fetch, error.Category, error.Reason, error.Diagnostic, IsConnected);
                }
                finally
                {
                    lock (_lock)
                    {
                        _collector = null;
                    }
                }

                // 完整時用回傳的清單；中斷時回傳值遺失，改用事件中收到的摘要
                Absorb(summaries ?? collector.Received, chunk, map, received);
                vanished.UnionWith(collector.Vanished);
                messageLimit |= _observer.Saw("MESSAGELIMIT");
                if (error is not null)
                {
                    break;
                }
            }
        }
        finally
        {
            Exit();
        }

        return new FetchResult<T>([.. received.Values], [.. vanished], messageLimit, error, onlyChanges, item => UidOf(item));

        static uint UidOf(T item) => item switch
        {
            FlagSummary flags => flags.Uid,
            FullMessageSummary full => full.Uid,
            _ => throw new InvalidOperationException("Unknown summary type."),
        };
    }

    /// <summary>
    /// 把一段抓取收到的摘要分成兩類：UID 在要求的範圍內的放進結果；其他的是伺服器順帶送來的旗標變更（未經請求的 FETCH），
    /// 記錄成未經請求的變更。
    /// </summary>
    private void Absorb<T>(IEnumerable<IMessageSummary> summaries, IReadOnlyList<UidRange> chunk, Func<IMessageSummary, bool, T> map, SortedDictionary<uint, T> received)
    {
        lock (_lock)
        {
            foreach (IMessageSummary summary in summaries)
            {
                if (summary.UniqueId.IsValid && chunk.Any(r => r.Contains(summary.UniqueId.Id)))
                {
                    received[summary.UniqueId.Id] = map(summary, Capabilities.GmailExtensions);
                    continue;
                }

                uint uid = summary.UniqueId.IsValid ? summary.UniqueId.Id : UidAt(summary.Index);
                if (uid != 0 && summary.Flags is { } flags && _folder is { } folder)
                {
                    Pending(folder).Flags.Add(new UnsolicitedFlagChange(uid, SummaryMapper.ToFlags(flags) ?? ImapFlagSet.None, [.. summary.Keywords], summary.ModSeq));
                }
            }
        }
    }

    private void CheckLimit(UidRange range)
    {
        if (Capabilities.MessageLimit is { } limit && range.Count > limit)
        {
            throw new ArgumentException($"The range covers {range.Count} UIDs but the server processes at most {limit} per command (MESSAGELIMIT).", nameof(range));
        }
    }

    private IReadOnlyList<IReadOnlyList<UidRange>> Chunks(IEnumerable<uint> uids)
    {
        ArgumentNullException.ThrowIfNull(uids);
        return UidSets.Split(UidSets.Compress(uids), UidSets.MaxSetLength, Capabilities.MessageLimit);
    }

    private void ThrowIfMessageLimit()
    {
        if (_observer.Saw("MESSAGELIMIT"))
        {
            throw new MailErrorException(new MailError(MailErrorReason.ServerFailure, "SEARCH OK [MESSAGELIMIT]"));
        }
    }

    /// <summary>
    /// 轉成 MailKit 的 UID 集合。MailKit 把上界是 4294967295 的區間寫成 <c>*</c>，所以不接受這個 UID：
    /// 實際的伺服器不會指派到它，送出含 <c>*</c> 的範圍卻會在某些伺服器上得到錯誤的結果。
    /// </summary>
    private static IList<UniqueId> UniqueIds(IReadOnlyList<UidRange> ranges)
    {
        if (ranges.Any(r => r.Last == uint.MaxValue))
        {
            throw new ArgumentOutOfRangeException(nameof(ranges), "UID 4294967295 cannot be sent without writing '*'.");
        }

        // MailKit 把單一 UID 的區間寫成 n:n；集合才寫成 n
        if (ranges.Count == 1 && ranges[0].First != ranges[0].Last)
        {
            return new UniqueIdRange(new UniqueId(ranges[0].First), new UniqueId(ranges[0].Last));
        }

        var set = new UniqueIdSet(SortOrder.Ascending);
        foreach (UidRange range in ranges)
        {
            for (uint uid = range.First; ; uid++)
            {
                set.Add(new UniqueId(uid));
                if (uid == range.Last)
                {
                    break;
                }
            }
        }

        return set;
    }
}
