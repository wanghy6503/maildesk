using System.Runtime.CompilerServices;
using System.Text;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Dav;

public sealed partial class DavClient
{
    /// <summary>同步報告的結果被伺服器分段時，最多接續這麼多段；超過視為伺服器的回應有問題。</summary>
    private const int MaxSyncPages = 1000;

    /// <summary>
    /// 取得一個集合從上次同步之後的變更：
    /// <list type="number">
    /// <item>嘗試同步報告時，有權杖就取得增量的變更，沒有權杖就以空的權杖完整列出並與本機已知的資源比對；
    /// 伺服器回報權杖無效（403 或 409 加上 <c>valid-sync-token</c>）時捨棄權杖，改做第 2 步；
    /// 伺服器回報不支援（501，或 403 而沒有 <c>valid-sync-token</c>）時也改做第 2 步，並在結果中標示不支援。</item>
    /// <item>比對：<c>getctag</c> 與上次相同就沒有變更；不同時以 <c>Depth: 1</c> 列出所有資源的 <c>getetag</c> 與本機已知的比對。
    /// 權杖被判定無效時一律列出比對、不以 <c>getctag</c> 提早結束：以同步報告同步的期間沒有更新保存的 <c>getctag</c>，
    /// 而有些伺服器的 <c>getctag</c> 由內容算出，內容回到從前的狀態時會等於舊值，提早結束會讓本機的差異永遠留下。</item>
    /// </list>
    /// 結果的新權杖與 <c>getctag</c> 要在這一輪的變更全部寫入之後才保存，而且兩者都以結果的值取代（<see langword="null"/> 也是），
    /// 不保留舊值；中途失敗時下一輪從舊的狀態重新開始。
    /// </summary>
    /// <param name="state">上次同步留下的狀態。</param>
    /// <param name="knownETags">本機已有的資源與它們的 ETag；用來判斷消失的資源，以及略過 ETag 沒有改變的資源。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="DavException">連線、狀態碼或回應的錯誤；集合不存在時是 <see cref="DavFailure.NotFound"/>。</exception>
    public async Task<DavChanges> GetChangesAsync(DavCollectionState state, IReadOnlyDictionary<Uri, string> knownETags, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(knownETags);
        Uri collection = DavHref.Canonical(state.Collection);
        var known = new Dictionary<Uri, string>();
        foreach ((Uri href, string etag) in knownETags)
        {
            known[DavHref.Canonical(href)] = etag;
        }

        bool supported = state.SyncCollectionSupported;
        bool tokenRejected = false;
        if (supported)
        {
            SyncPage result = await SyncCollectionAsync(collection, state.SyncToken, cancellationToken);
            switch (result.Outcome)
            {
                case SyncOutcome.Completed:
                    DavChanges changes = Collected(result, known, state.SyncToken is null);
                    ChangesFound(_logger, _profile.Kind, changes.Source, changes.Changed.Count, changes.Removed.Count);
                    return changes;
                case SyncOutcome.TokenRejected:
                    tokenRejected = true;
                    SyncTokenRejected(_logger, _profile.Kind);
                    break;
                default:
                    supported = false;
                    SyncCollectionUnsupported(_logger, _profile.Kind);
                    break;
            }
        }

        DavChanges compared = await CompareAsync(collection, state.CTag, known, supported, tokenRejected, cancellationToken);
        ChangesFound(_logger, _profile.Kind, compared.Source, compared.Changed.Count, compared.Removed.Count);
        return compared;
    }

    /// <summary>
    /// 以網址清單分批讀取資源（每批 <paramref name="batchSize"/> 個，一次一批）。每個要求的網址在它的那一批中恰好有一筆結果：
    /// 取得、太大（超過單一資源的上限，不回傳內容）或已不存在。一批的回應超過本文上限時，把這一批對半分開重讀，
    /// 單一資源仍然超過時回報太大，所以很大的資源不會讓整個集合無法同步。
    /// </summary>
    /// <exception cref="DavException">連線、狀態碼或回應的錯誤。</exception>
    public async IAsyncEnumerable<IReadOnlyList<DavFetchedResource>> FetchAsync(
        Uri collection,
        IReadOnlyList<Uri> hrefs,
        int batchSize,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(hrefs);
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        Uri target = DavHref.Canonical(collection);
        for (int start = 0; start < hrefs.Count; start += batchSize)
        {
            Uri[] batch = [.. hrefs.Skip(start).Take(batchSize).Select(DavHref.Canonical)];
            yield return await FetchBatchAsync(target, batch, cancellationToken);
        }
    }

    private async Task<IReadOnlyList<DavFetchedResource>> FetchBatchAsync(Uri collection, Uri[] batch, CancellationToken cancellationToken)
    {
        DavHttpResponse response = await SendAsync(
            new DavRequest(ReportMethod, collection)
            {
                Xml = DavXml.Multiget(_profile, batch.Select(href => DavHref.ForRequestBody(href, collection))),
                Depth = _profile.MultigetDepthZero ? "0" : null,
                FollowRedirects = true,
                MaxBodyBytes = _options.MaxResponseBytes,
            },
            cancellationToken);
        if (response.BodyTooLarge)
        {
            if (batch.Length == 1)
            {
                return [new DavFetchedResource(batch[0], DavFetchStatus.TooLarge, null, null)];
            }

            MultigetSplit(_logger, batch.Length);
            int half = batch.Length / 2;
            IReadOnlyList<DavFetchedResource> first = await FetchBatchAsync(collection, batch[..half], cancellationToken);
            IReadOnlyList<DavFetchedResource> second = await FetchBatchAsync(collection, batch[half..], cancellationToken);
            return [.. first, .. second];
        }

        DavMultiStatus status = ReadMultiStatus(ReportMethod, response);
        var results = new List<DavFetchedResource>(batch.Length);
        foreach (Uri href in batch)
        {
            results.Add(Fetched(href, status.Find(href)));
        }

        return results;
    }

    private DavFetchedResource Fetched(Uri href, DavResponse? response)
    {
        if (response is null || response.Status is 404 or 410 || !response.Properties.TryGetValue(_profile.Data, out XElement? data))
        {
            return new DavFetchedResource(href, DavFetchStatus.Missing, null, null);
        }

        string? etag = response.Text(DavNames.GetETag);
        string content = data.Value;
        return Encoding.UTF8.GetByteCount(content) > _options.MaxResourceBytes
            ? new DavFetchedResource(href, DavFetchStatus.TooLarge, etag, null)
            : new DavFetchedResource(href, DavFetchStatus.Fetched, etag, Crlf(content));
    }

    /// <summary>
    /// 換行一律改成 CRLF。vCard 與 iCalendar 的換行是 CRLF，但 XML 的解析會把它變成 LF；
    /// 只處理 CR 與 LF，其他 Unicode 的換行字元是內容的一部分，不改動。
    /// </summary>
    internal static string Crlf(string text)
    {
        var builder = new StringBuilder(text.Length + 64);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                builder.Append("\r\n");
            }
            else if (c == '\n')
            {
                builder.Append("\r\n");
            }
            else
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    /// <summary>送出同步報告，伺服器分段時以新的權杖接續，合併各段的結果（後面的為準）。</summary>
    private async Task<SyncPage> SyncCollectionAsync(Uri collection, string? token, CancellationToken cancellationToken)
    {
        var changed = new Dictionary<Uri, string?>();
        var removed = new HashSet<Uri>();
        string? current = token;
        for (int page = 0; page < MaxSyncPages; page++)
        {
            DavHttpResponse response = await SendAsync(
                new DavRequest(ReportMethod, collection)
                {
                    Xml = DavXml.SyncCollection(current),
                    Depth = "0",
                    FollowRedirects = true,
                    MaxBodyBytes = _options.MaxResponseBytes,
                },
                cancellationToken);
            if (response.Status is 403 or 409 && !response.BodyTooLarge
                && DavXml.ErrorCondition(response.Body, _options.MaxResponseBytes) == DavNames.ValidSyncToken)
            {
                return new SyncPage(SyncOutcome.TokenRejected, changed, removed, null);
            }

            if (response.Status is 501 or 403)
            {
                return new SyncPage(SyncOutcome.Unsupported, changed, removed, null);
            }

            DavMultiStatus status = ReadMultiStatus(ReportMethod, response);
            bool truncated = false;
            foreach (DavResponse item in status.Responses)
            {
                if (DavHref.Same(item.Href, collection))
                {
                    // 結果被截斷時，集合本身的回應是 507；要以新的權杖接續
                    truncated |= item.Status == 507;
                    continue;
                }

                if (item.Status is 404 or 410)
                {
                    removed.Add(item.Href);
                    changed.Remove(item.Href);
                    continue;
                }

                if (!IsMember(item))
                {
                    continue;
                }

                changed[item.Href] = item.Text(DavNames.GetETag);
                removed.Remove(item.Href);
            }

            string next = status.SyncToken ?? throw Failed(ReportMethod, DavErrors.InvalidResponse("no-sync-token"));
            if (!truncated)
            {
                return new SyncPage(SyncOutcome.Completed, changed, removed, next);
            }

            if (string.Equals(next, current, StringComparison.Ordinal))
            {
                throw Failed(ReportMethod, DavErrors.InvalidResponse("sync-not-advancing"));
            }

            current = next;
        }

        throw Failed(ReportMethod, DavErrors.InvalidResponse("sync-pages"));
    }

    private static DavChanges Collected(SyncPage page, Dictionary<Uri, string> known, bool initial)
    {
        DavMember[] changed = [.. page.Changed.Where(pair => !Unchanged(known, pair.Key, pair.Value)).Select(pair => new DavMember(pair.Key, pair.Value))];

        // 以空的權杖列出的是集合的全部成員：本機有而列表中沒有的就是消失了
        Uri[] removed = initial
            ? [.. known.Keys.Where(href => !page.Changed.ContainsKey(href)).Union(page.Removed)]
            : [.. page.Removed];
        return new DavChanges(
            changed,
            removed,
            page.Token,
            null,
            initial ? DavChangeSource.Initial : DavChangeSource.Incremental,
            SyncCollectionSupported: true,
            SyncTokenRejected: false);
    }

    private async Task<DavChanges> CompareAsync(Uri collection, string? ctag, Dictionary<Uri, string> known, bool supported, bool tokenRejected, CancellationToken cancellationToken)
    {
        DavMultiStatus self = await PropfindAsync(collection, 0, supported ? [DavNames.GetCTag, DavNames.SyncToken] : [DavNames.GetCTag], cancellationToken);
        DavResponse? me = self.Find(collection) ?? self.First;
        string? serverCTag = me?.Text(DavNames.GetCTag);
        string? token = supported ? me?.Text(DavNames.SyncToken) : null;
        if (!tokenRejected && ctag is not null && string.Equals(ctag, serverCTag, StringComparison.Ordinal))
        {
            return new DavChanges([], [], token, serverCTag, DavChangeSource.Unchanged, supported, tokenRejected);
        }

        DavMultiStatus listing = await PropfindAsync(collection, 1, [DavNames.GetETag, DavNames.ResourceType], cancellationToken);
        var members = new Dictionary<Uri, string?>();
        foreach (DavResponse item in listing.Responses)
        {
            if (DavHref.Same(item.Href, collection) || item.HasResourceType(DavNames.Collection) || item.Status is 404 or 410 || !IsMember(item))
            {
                continue;
            }

            members[item.Href] = item.Text(DavNames.GetETag);
        }

        DavMember[] changed = [.. members.Where(pair => !Unchanged(known, pair.Key, pair.Value)).Select(pair => new DavMember(pair.Key, pair.Value))];
        Uri[] removed = [.. known.Keys.Where(href => !members.ContainsKey(href))];
        return new DavChanges(changed, removed, token, serverCTag, DavChangeSource.Compared, supported, tokenRejected);
    }

    /// <summary>集合中的資源：網址不以斜線結尾（子集合）、屬於服務的來源；不屬於的略過並記錄。</summary>
    private bool IsMember(DavResponse item)
    {
        if (item.Href.AbsolutePath.EndsWith('/'))
        {
            return false;
        }

        if (!_origin.Contains(item.Href))
        {
            SkippedOutsideOrigin(_logger, "resource");
            return false;
        }

        return true;
    }

    private static bool Unchanged(Dictionary<Uri, string> known, Uri href, string? etag) =>
        etag is not null && known.TryGetValue(href, out string? local) && string.Equals(local, etag, StringComparison.Ordinal);

    [LoggerMessage(Level = LogLevel.Information, Message = "DAV changes ({Kind}): {Source}, {Changed} changed, {Removed} removed")]
    private static partial void ChangesFound(ILogger logger, DavServiceKind kind, DavChangeSource source, int changed, int removed);

    [LoggerMessage(Level = LogLevel.Information, Message = "DAV sync token rejected ({Kind}); comparing ETags instead")]
    private static partial void SyncTokenRejected(ILogger logger, DavServiceKind kind);

    [LoggerMessage(Level = LogLevel.Information, Message = "DAV sync report not supported ({Kind}); comparing ETags instead")]
    private static partial void SyncCollectionUnsupported(ILogger logger, DavServiceKind kind);

    [LoggerMessage(Level = LogLevel.Information, Message = "A DAV multiget response of {Count} resources exceeded the size limit; splitting the batch")]
    private static partial void MultigetSplit(ILogger logger, int count);

    private enum SyncOutcome
    {
        Completed,
        TokenRejected,
        Unsupported,
    }

    private sealed record SyncPage(SyncOutcome Outcome, Dictionary<Uri, string?> Changed, HashSet<Uri> Removed, string? Token);
}
