using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using MailDesk.Core.Mailbox;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Reading;

/// <summary>
/// 以 <see cref="HttpClient"/> 代替閱讀區的瀏覽器取得使用者放行的遠端圖片。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>只用 <c>http</c> 與 <c>https</c>，網址不得帶使用者名稱或密碼；不送 Cookie、認證、<c>Referer</c>、<c>Origin</c>，User-Agent 是固定的通用值，不透露應用程式。</description></item>
/// <item><description>不經過系統的代理伺服器：代理伺服器會替我們解析名稱並連線，位址的檢查就失去意義。</description></item>
/// <item><description>連線前檢查名稱解析出的每一個位址（<see cref="RemoteAddressPolicy"/>）；轉址自己處理，最多 <see cref="MaxRedirects"/> 次，每一次都重新檢查協定與位址。</description></item>
/// <item><description>宣告的型別必須是 <c>image/*</c>（SVG 除外），內容依開頭判斷必須是 PNG、JPEG、GIF 或 WebP；單張最多 <see cref="MaxBytes"/> 位元組，讀取途中超過就中止連線，不先讀完。</description></item>
/// <item><description>每張圖片（含等待連線、轉址與讀取）最多 <see cref="Timeout"/>；同時最多 <see cref="MaxConcurrentFetches"/> 個，其餘排隊，逾時從輪到它時開始計算。</description></item>
/// <item><description>同一封郵件的同一個網址在這次執行只取得一次：同時的請求共用同一次取得；取得或依政策拒絕的結果保留在記憶體（總量有上限，超過時丟棄最久沒用到的），連線失敗與逾時不保留，下一次開啟討論串時可以重試。</description></item>
/// </list>
/// 日誌只記錄郵件識別碼與原因，不記錄網址。
/// </remarks>
public sealed partial class RemoteImageFetcher : IRemoteImageFetcher, IDisposable
{
    /// <summary>最多跟隨的轉址次數。</summary>
    public const int MaxRedirects = 3;

    /// <summary>單張圖片的位元組上限。</summary>
    public const int MaxBytes = 5 * 1024 * 1024;

    /// <summary>同時進行的取得數上限。</summary>
    public const int MaxConcurrentFetches = 6;

    /// <summary>記憶體中保留的圖片位元組總量上限。</summary>
    public const long MaxCachedBytes = 64L * 1024 * 1024;

    /// <summary>記憶體中保留的結果數上限。</summary>
    public const int MaxCachedResults = 2000;

    /// <summary>固定的 User-Agent：一般瀏覽器的通用值，不含應用程式的名稱與版本。</summary>
    public const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36";

    /// <summary>每張圖片的時間上限。</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private static readonly string[] AcceptedTypes = ["image/png", "image/jpeg", "image/gif", "image/webp"];
    private static readonly RemoteImageResult Refused = new(RemoteImageOutcome.Refused);
    private static readonly RemoteImageResult Failed = new(RemoteImageOutcome.Failed);
    private static readonly RemoteImageResult TimedOut = new(RemoteImageOutcome.TimedOut);

    private readonly HttpClient _client;
    private readonly TimeProvider _time;
    private readonly ILogger<RemoteImageFetcher> _logger;
    private readonly SemaphoreSlim _slots = new(MaxConcurrentFetches, MaxConcurrentFetches);
    private readonly CancellationTokenSource _closing = new();
    private readonly Lock _gate = new();
    private readonly Dictionary<(MessageId Message, string Url), LinkedListNode<CacheEntry>> _cache = [];
    private readonly LinkedList<CacheEntry> _recency = new();
    private long _cachedBytes;

    /// <summary>以作業系統的名稱解析與連線建立。</summary>
    public RemoteImageFetcher(TimeProvider time, ILogger<RemoteImageFetcher> logger)
        : this(RemoteImageNetwork.System, time, logger)
    {
    }

    /// <param name="network">名稱解析與連線；位址的檢查在兩者之間，不受它影響。</param>
    /// <param name="time">逾時的時間來源。</param>
    /// <param name="logger">日誌。</param>
    public RemoteImageFetcher(RemoteImageNetwork network, TimeProvider time, ILogger<RemoteImageFetcher> logger)
    {
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _time = time;
        _logger = logger;
        _client = new HttpClient(CreateHandler(network))
        {
            // 逾時以時間來源控制，涵蓋轉址與讀取內容
            Timeout = global::System.Threading.Timeout.InfiniteTimeSpan,
        };
    }

    public async Task<RemoteImageResult> FetchAsync(MessageId message, Uri url, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsFetchable(url))
        {
            RemoteImageRefused(_logger, message.Value, RefusalReason.Address);
            return Refused;
        }

        Lazy<Task<RemoteImageResult>> fetch;
        lock (_gate)
        {
            (MessageId, string) key = (message, url.AbsoluteUri);
            if (_cache.TryGetValue(key, out LinkedListNode<CacheEntry>? node))
            {
                _recency.Remove(node);
                _recency.AddFirst(node);
                fetch = node.Value.Fetch;
            }
            else
            {
                var entry = new CacheEntry(key);
                entry.Fetch = new Lazy<Task<RemoteImageResult>>(() => FetchAndRememberAsync(entry, url));
                _cache[key] = _recency.AddFirst(entry);
                fetch = entry.Fetch;
            }
        }

        // 取得不隨某一個呼叫端取消：其他等待同一張圖片的呼叫端仍需要結果，而取得本身有逾時
        return await fetch.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 中止進行中的取得（結果為 <see cref="RemoteImageOutcome.Failed"/>）並釋放連線。
    /// 取消來源與號誌不釋放：進行中的取得在結束時仍會用到它們。
    /// </summary>
    public void Dispose()
    {
        _closing.Cancel();
        _client.Dispose();
    }

    private static bool IsFetchable(Uri url) =>
        url.IsAbsoluteUri
        && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps)
        && url.UserInfo.Length == 0
        && url.IdnHost.Length > 0
        && (url.HostNameType is not (UriHostNameType.IPv4 or UriHostNameType.IPv6) || RemoteAddressPolicy.IsAllowed(IPAddress.Parse(url.IdnHost)));

    private static bool IsRedirect(HttpStatusCode status) => status is
        HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
        or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    /// <summary>
    /// 對郵件作者指定的網址連線用的處理常式：不用 Cookie、不自動轉址、不經過代理伺服器、不送認證、不要求壓縮，
    /// 連線前檢查名稱解析出的每一個位址（<see cref="RemoteAddressPolicy"/>），有一個不允許就拒絕。一鍵退訂也使用它。
    /// </summary>
    internal static SocketsHttpHandler CreateHandler(RemoteImageNetwork network) => new()
    {
        UseCookies = false,
        AllowAutoRedirect = false,
        UseProxy = false,
        Credentials = null,
        PreAuthenticate = false,
        AutomaticDecompression = DecompressionMethods.None,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectCallback = async (context, cancellationToken) =>
        {
            string host = context.DnsEndPoint.Host;
            IPAddress[] addresses = IPAddress.TryParse(host.Trim('[', ']'), out IPAddress? literal)
                ? [literal]
                : await network.ResolveAsync(host, cancellationToken).ConfigureAwait(false);
            if (addresses.Length == 0)
            {
                throw new SocketException((int)SocketError.HostNotFound);
            }

            // 只要有一個位址不允許就整個拒絕：同時解析到公開與內部位址的名稱，正是用來繞過檢查的手法
            if (!addresses.All(RemoteAddressPolicy.IsAllowed))
            {
                throw new AddressRefusedException();
            }

            Exception? last = null;
            foreach (IPAddress address in addresses)
            {
                try
                {
                    return await network.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is SocketException or IOException)
                {
                    last = exception;
                }
            }

            throw last!;
        },
    };

    private async Task<RemoteImageResult> FetchAndRememberAsync(CacheEntry entry, Uri url)
    {
        RemoteImageResult result = await FetchCoreAsync(entry.Key.Message, url).ConfigureAwait(false);
        lock (_gate)
        {
            if (!_cache.TryGetValue(entry.Key, out LinkedListNode<CacheEntry>? node) || node.Value != entry)
            {
                return result;
            }

            if (result.Outcome is RemoteImageOutcome.Failed or RemoteImageOutcome.TimedOut)
            {
                // 暫時的錯誤不保留，下一次開啟討論串時重試
                _cache.Remove(entry.Key);
                _recency.Remove(node);
                return result;
            }

            entry.Size = result.Image?.Bytes.Length ?? 0;
            entry.Completed = true;
            _cachedBytes += entry.Size;
            Trim();
        }

        return result;
    }

    /// <summary>丟棄最久沒用到、已經完成的結果，直到總量與數量都在上限內。進行中的取得不丟棄。</summary>
    private void Trim()
    {
        LinkedListNode<CacheEntry>? node = _recency.Last;
        while (node is not null && (_cachedBytes > MaxCachedBytes || _cache.Count > MaxCachedResults))
        {
            LinkedListNode<CacheEntry>? previous = node.Previous;
            if (node.Value.Completed)
            {
                _cachedBytes -= node.Value.Size;
                _cache.Remove(node.Value.Key);
                _recency.Remove(node);
            }

            node = previous;
        }
    }

    private async Task<RemoteImageResult> FetchCoreAsync(MessageId message, Uri url)
    {
        try
        {
            await _slots.WaitAsync(_closing.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException)
        {
            return Failed;
        }

        try
        {
            using var timeout = new CancellationTokenSource(Timeout, _time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, _closing.Token);
            try
            {
                (RemoteImageResult result, RefusalReason? reason) = await FollowAsync(url, linked.Token).ConfigureAwait(false);
                if (reason is { } refusal)
                {
                    RemoteImageRefused(_logger, message.Value, refusal);
                }

                return result;
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                RemoteImageTimedOut(_logger, message.Value);
                return TimedOut;
            }
            catch (OperationCanceledException) when (_closing.IsCancellationRequested)
            {
                return Failed;
            }
            catch (HttpRequestException exception) when (exception.InnerException is AddressRefusedException)
            {
                RemoteImageRefused(_logger, message.Value, RefusalReason.Address);
                return Refused;
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException or SocketException)
            {
                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    string exceptionType = exception.GetType().Name;
                    RemoteImageFailed(_logger, message.Value, exceptionType);
                }

                return Failed;
            }
        }
        finally
        {
            _slots.Release();
        }
    }

    private async Task<(RemoteImageResult Result, RefusalReason? Reason)> FollowAsync(Uri url, CancellationToken cancellationToken)
    {
        Uri current = url;
        for (int redirects = 0; ; redirects++)
        {
            if (!IsFetchable(current))
            {
                return (Refused, RefusalReason.Address);
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            foreach (string accepted in AcceptedTypes)
            {
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accepted));
            }

            using HttpResponseMessage response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (IsRedirect(response.StatusCode))
            {
                if (redirects == MaxRedirects)
                {
                    return (Refused, RefusalReason.TooManyRedirects);
                }

                if (response.Headers.Location is not { } location)
                {
                    return (Failed, null);
                }

                current = location.IsAbsoluteUri ? location : new Uri(current, location);
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                return (Failed, null);
            }

            string declared = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? string.Empty;
            if (!declared.StartsWith("image/", StringComparison.Ordinal) || declared == "image/svg+xml")
            {
                return (Refused, RefusalReason.NotAnImage);
            }

            if (response.Content.Headers.ContentLength > MaxBytes)
            {
                return (Refused, RefusalReason.TooLarge);
            }

            byte[]? content = await ReadLimitedAsync(response, cancellationToken).ConfigureAwait(false);
            if (content is null)
            {
                return (Refused, RefusalReason.TooLarge);
            }

            return ImageSignature.Detect(content) is { } mediaType
                ? (new RemoteImageResult(RemoteImageOutcome.Fetched, new RemoteImage(content, mediaType)), null)
                : (Refused, RefusalReason.NotAnImage);
        }
    }

    /// <summary>讀取內容；超過上限時立即停止並傳回 <see langword="null"/>（釋放回應時連線隨之中止）。</summary>
    private static async Task<byte[]?> ReadLimitedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        Stream body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (body.ConfigureAwait(false))
        {
            using var content = new MemoryStream();
            byte[] buffer = ArrayPool<byte>.Shared.Rent(81920);
            try
            {
                int read;
                while ((read = await body.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    if (content.Length + read > MaxBytes)
                    {
                        return null;
                    }

                    content.Write(buffer, 0, read);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            return content.ToArray();
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "A remote image of message {MessageId} was refused ({Reason})")]
    private static partial void RemoteImageRefused(ILogger logger, long messageId, RefusalReason reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Fetching a remote image of message {MessageId} failed ({ExceptionType})")]
    private static partial void RemoteImageFailed(ILogger logger, long messageId, string exceptionType);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Fetching a remote image of message {MessageId} timed out")]
    private static partial void RemoteImageTimedOut(ILogger logger, long messageId);

    private enum RefusalReason
    {
        Address,
        TooManyRedirects,
        NotAnImage,
        TooLarge,
    }

    private sealed class CacheEntry((MessageId Message, string Url) key)
    {
        public (MessageId Message, string Url) Key { get; } = key;

        public Lazy<Task<RemoteImageResult>> Fetch { get; set; } = null!;

        public long Size { get; set; }

        public bool Completed { get; set; }
    }

    /// <summary>解析出的位址不允許連線。</summary>
    private sealed class AddressRefusedException : IOException
    {
        public AddressRefusedException()
            : base("The resolved address is not a public unicast address.")
        {
        }
    }
}
