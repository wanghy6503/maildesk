using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Xml.Linq;
using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Protocols;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Dav;

/// <summary>
/// 一個帳號的一種 DAV 服務的連線：送出 <c>PROPFIND</c>、<c>REPORT</c> 與資源的讀寫，處理來源限制、轉址、逾時、大小上限與錯誤分類。
/// 由 <see cref="DavConnector.Open"/> 建立，用完釋放。可以同時使用，但同時最多 2 個請求，其餘等待。
/// </summary>
/// <remarks>
/// <para>
/// 每個請求（含轉址的每一段）在送出之前檢查網址：必須是 https，而且屬於服務的來源（見 <see cref="DavConnector.Open"/>）；
/// 通過之後才向 <see cref="DavAuthentication"/> 取得驗證標頭，所以帳密不會送往其他網域或明文的網址。
/// 讀取類的請求（<c>PROPFIND</c>、<c>REPORT</c>、<c>GET</c>）自己跟隨轉址，最多 5 次；寫入不跟隨轉址。
/// </para>
/// <para>日誌只記錄方法、狀態碼、耗時與失敗的種類，不記錄網址、帳密與內容。</para>
/// </remarks>
public sealed partial class DavClient : IDisposable
{
    private const int MaxRedirects = 5;
    private const int MaxConcurrentRequests = 2;

    /// <summary>寫入的錯誤回應只讀這麼多（用來找出伺服器說明的條件）；更長的本文不讀。</summary>
    private const int MaxErrorBodyBytes = 64 * 1024;

    private static readonly HttpMethod PropFindMethod = new("PROPFIND");
    private static readonly HttpMethod ReportMethod = new("REPORT");

    private readonly DavServiceProfile _profile;
    private readonly DavOrigin _origin;
    private readonly DavAuthentication _authentication;
    private readonly HttpMessageInvoker _http;
    private readonly DavCertificateTrust _trust;
    private readonly DavOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _slots = new(MaxConcurrentRequests, MaxConcurrentRequests);

    internal DavClient(
        DavServiceProfile profile,
        DavOrigin origin,
        DavAuthentication authentication,
        HttpMessageHandler handler,
        DavCertificateTrust trust,
        DavOptions options,
        TimeProvider time,
        ILogger logger)
    {
        _profile = profile;
        _origin = origin;
        _authentication = authentication;
        _http = new HttpMessageInvoker(handler, disposeHandler: true);
        _trust = trust;
        _options = options;
        _time = time;
        _logger = logger;
    }

    public DavServiceKind Kind => _profile.Kind;

    public void Dispose()
    {
        _http.Dispose();
        _slots.Dispose();
    }

    /// <summary>以 <c>PROPFIND</c> 取得 <paramref name="url"/>（<paramref name="depth"/> 為 1 時含它的成員）的屬性。</summary>
    /// <exception cref="DavException">網址不能送出、轉址失敗、連線失敗、狀態碼不是 207，或回應無法解讀或太大。</exception>
    public async Task<DavMultiStatus> PropfindAsync(Uri url, int depth, IEnumerable<XName> properties, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(properties);
        if (depth is not (0 or 1))
        {
            throw new ArgumentOutOfRangeException(nameof(depth), depth, "Depth must be 0 or 1.");
        }

        DavHttpResponse response = await SendAsync(
            new DavRequest(PropFindMethod, url)
            {
                Xml = DavXml.PropFind(properties),
                Depth = depth.ToString(CultureInfo.InvariantCulture),
                FollowRedirects = true,
                MaxBodyBytes = _options.MaxResponseBytes,
            },
            cancellationToken);
        return ReadMultiStatus(PropFindMethod, response);
    }

    /// <summary>
    /// 送出一個報告（例如行事曆的時間範圍查詢）；<paramref name="depth"/> 為 <see langword="null"/> 時不送 <c>Depth</c>。
    /// 同步與以網址清單讀取另有 <see cref="GetChangesAsync"/> 與 <see cref="FetchAsync"/>。
    /// </summary>
    /// <exception cref="DavException">同 <see cref="PropfindAsync"/>。</exception>
    public async Task<DavMultiStatus> ReportAsync(Uri url, XElement report, int? depth, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(report);
        DavHttpResponse response = await SendAsync(
            new DavRequest(ReportMethod, url)
            {
                Xml = report,
                Depth = depth?.ToString(CultureInfo.InvariantCulture),
                FollowRedirects = true,
                MaxBodyBytes = _options.MaxResponseBytes,
            },
            cancellationToken);
        return ReadMultiStatus(ReportMethod, response);
    }

    /// <summary>
    /// 列出首頁集合 <paramref name="home"/> 中這種服務的集合（<c>resourcetype</c> 含通訊錄或行事曆，首頁本身也可能是），
    /// 並取得 <paramref name="properties"/>。不屬於服務來源的集合略過並記錄。
    /// </summary>
    /// <exception cref="DavException">同 <see cref="PropfindAsync"/>。</exception>
    public async Task<IReadOnlyList<DavResponse>> ListCollectionsAsync(Uri home, IEnumerable<XName> properties, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(properties);
        DavMultiStatus listing = await PropfindAsync(home, 1, [DavNames.ResourceType, .. properties], cancellationToken);
        var collections = new List<DavResponse>();
        foreach (DavResponse response in listing.Responses)
        {
            if (!response.HasResourceType(_profile.CollectionType) || collections.Any(c => DavHref.Same(c.Href, response.Href)))
            {
                continue;
            }

            if (!_origin.Contains(response.Href))
            {
                SkippedOutsideOrigin(_logger, "collection");
                continue;
            }

            collections.Add(response);
        }

        return collections;
    }

    /// <summary>網址可以在這個連線上使用（https 而且屬於服務的來源）。</summary>
    internal bool Allows(Uri url) => _origin.Contains(url);

    private DavMultiStatus ReadMultiStatus(HttpMethod method, DavHttpResponse response)
    {
        if (response.BodyTooLarge)
        {
            throw Failed(method, DavErrors.ResponseTooLarge());
        }

        if (response.Status is not (207 or 200))
        {
            throw Failed(method, DavErrors.Status(response.Status, response.RetryAfter));
        }

        try
        {
            return DavMultiStatus.Parse(DavXml.Parse(response.Body, _options.MaxResponseBytes), response.Url);
        }
        catch (DavException ex)
        {
            throw Failed(method, ex);
        }
    }

    private DavException Failed(HttpMethod method, DavException exception)
    {
        RequestFailed(_logger, method.Method, exception.Failure, exception.Error.Category, exception.Error.Reason, exception.StatusCode);
        return exception;
    }

    /// <summary>送出請求，讀取類的請求跟隨轉址；每一段在送出之前都檢查網址。</summary>
    private async Task<DavHttpResponse> SendAsync(DavRequest request, CancellationToken cancellationToken)
    {
        Uri url = DavHref.Canonical(request.Url);
        Ensure(request.Method, url);
        for (int redirects = 0; ; redirects++)
        {
            DavHttpResponse response = await SendOnceAsync(request, url, cancellationToken);
            if (!request.FollowRedirects || response.Status is not (301 or 302 or 303 or 307 or 308) || response.Location is null)
            {
                return response;
            }

            if (redirects == MaxRedirects)
            {
                throw Failed(request.Method, DavErrors.TooManyRedirects());
            }

            url = DavHref.Resolve(url, response.Location) ?? throw Failed(request.Method, DavErrors.InvalidResponse("location"));
            Ensure(request.Method, url);
        }
    }

    private void Ensure(HttpMethod method, Uri url)
    {
        try
        {
            _origin.Ensure(url);
        }
        catch (DavException ex)
        {
            RequestRefused(_logger, method.Method, ex.Failure);
            throw;
        }
    }

    private async Task<DavHttpResponse> SendOnceAsync(DavRequest request, Uri url, CancellationToken cancellationToken)
    {
        await _slots.WaitAsync(cancellationToken);
        try
        {
            using var timeout = new CancellationTokenSource(_options.RequestTimeout, _time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            long started = _time.GetTimestamp();
            try
            {
                using HttpRequestMessage message = await CreateMessageAsync(request, url, linked.Token);
                using HttpResponseMessage response = await _http.SendAsync(message, linked.Token);
                (byte[] body, bool tooLarge) = await ReadBodyAsync(response.Content, request.MaxBodyBytes, linked.Token);
                int status = (int)response.StatusCode;
                double elapsed = _time.GetElapsedTime(started).TotalMilliseconds;
                RequestCompleted(_logger, request.Method.Method, status, elapsed);

                string? etag = response.Headers.NonValidated.TryGetValues("ETag", out HeaderStringValues values) ? values.FirstOrDefault() : null;
                return new DavHttpResponse(status, url, body, tooLarge)
                {
                    ETag = string.IsNullOrWhiteSpace(etag) ? null : etag.Trim(),
                    RetryAfter = RetryAfter(response),
                    Location = response.Headers.Location?.OriginalString,
                };
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw Failed(request.Method, DavErrors.Network(MailErrorReason.TimedOut, "timeout", ex));
            }
            catch (HttpRequestException ex)
            {
                // 例外的訊息只含主機與錯誤的種類，不含路徑與內容
                if (ex.HttpRequestError == HttpRequestError.SecureConnectionError && _trust.Rejected is { } certificate)
                {
                    throw Failed(request.Method, DavErrors.CertificateUntrusted(certificate, ex));
                }

                throw Failed(request.Method, ex.HttpRequestError switch
                {
                    HttpRequestError.ResponseEnded => DavErrors.Network(MailErrorReason.ConnectionLost, "response-ended", ex),
                    HttpRequestError.InvalidResponse or HttpRequestError.HttpProtocolError => DavErrors.InvalidResponse("http-protocol"),
                    _ => DavErrors.Network(MailErrorReason.Unreachable, ex.HttpRequestError.ToString(), ex),
                });
            }
            catch (IOException ex)
            {
                throw Failed(request.Method, DavErrors.Network(MailErrorReason.ConnectionLost, "io", ex));
            }
        }
        finally
        {
            _slots.Release();
        }
    }

    private async Task<HttpRequestMessage> CreateMessageAsync(DavRequest request, Uri url, CancellationToken cancellationToken)
    {
        // 網址已通過檢查才取得驗證標頭
        AuthenticationHeaderValue authorization = await _authentication.GetHeaderAsync(cancellationToken);
        var message = new HttpRequestMessage(request.Method, url);
        message.Headers.Authorization = authorization;
        if (request.Depth is { } depth)
        {
            message.Headers.TryAddWithoutValidation("Depth", depth);
        }

        if (request.IfMatch is { } etag)
        {
            message.Headers.TryAddWithoutValidation("If-Match", etag);
        }

        if (request.IfNoneMatchAny)
        {
            message.Headers.TryAddWithoutValidation("If-None-Match", "*");
        }

        if (request.Xml is { } xml)
        {
            message.Content = new ByteArrayContent(DavXml.Serialize(xml));
            message.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/xml; charset=utf-8");
        }
        else if (request.Body is { } body)
        {
            message.Content = new ByteArrayContent(body);
            message.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(_profile.ContentType);
        }

        return message;
    }

    /// <summary>讀取最多 <paramref name="limit"/> 個位元組；超過時停止讀取（釋放回應時中止連線），並回報太大。</summary>
    private static async Task<(byte[] Body, bool TooLarge)> ReadBodyAsync(HttpContent content, long limit, CancellationToken cancellationToken)
    {
        Stream stream = await content.ReadAsStreamAsync(cancellationToken);
        await using (stream)
        {
            using var buffer = new MemoryStream();
            byte[] chunk = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
            {
                if (buffer.Length + read > limit)
                {
                    return ([], true);
                }

                buffer.Write(chunk, 0, read);
            }

            return (buffer.ToArray(), false);
        }
    }

    private TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        if (response.Headers.RetryAfter is not { } retryAfter)
        {
            return null;
        }

        if (retryAfter.Delta is { } delta)
        {
            return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        }

        if (retryAfter.Date is { } date)
        {
            TimeSpan wait = date - _time.GetUtcNow();
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }

        return null;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "DAV {Method} answered {Status} in {ElapsedMilliseconds:0} ms")]
    private static partial void RequestCompleted(ILogger logger, string method, int status, double elapsedMilliseconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "DAV {Method} failed: {Failure} ({Category}/{Reason}, status {Status})")]
    private static partial void RequestFailed(ILogger logger, string method, DavFailure failure, MailErrorCategory category, MailErrorReason reason, int? status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "DAV {Method} was not sent: {Failure}")]
    private static partial void RequestRefused(ILogger logger, string method, DavFailure failure);

    [LoggerMessage(Level = LogLevel.Information, Message = "A DAV {What} outside the service origin was skipped")]
    private static partial void SkippedOutsideOrigin(ILogger logger, string what);
}

/// <summary>一個 DAV 請求。</summary>
internal sealed record DavRequest(HttpMethod Method, Uri Url)
{
    public XElement? Xml { get; init; }

    public byte[]? Body { get; init; }

    public string? Depth { get; init; }

    public string? IfMatch { get; init; }

    public bool IfNoneMatchAny { get; init; }

    public bool FollowRedirects { get; init; }

    public long MaxBodyBytes { get; init; }
}

/// <summary>一個 HTTP 回應：狀態碼、回應它的網址、本文（太大時是空的）與用到的標頭。</summary>
internal sealed record DavHttpResponse(int Status, Uri Url, byte[] Body, bool BodyTooLarge)
{
    public string? ETag { get; init; }

    public TimeSpan? RetryAfter { get; init; }

    public string? Location { get; init; }
}

/// <summary>
/// TLS 交握的憑證驗證：作業系統驗證通過就接受；失敗時只有伺服器憑證的指紋等於帳號放行的其中一個才接受，
/// 否則記下憑證資訊，讓請求以「憑證不受信任」失敗。驗證與指紋沿用郵件連線的規則。
/// </summary>
internal sealed class DavCertificateTrust(IReadOnlyCollection<string> trustedCertificates)
{
    private ServerCertificateInfo? _rejected;

    /// <summary>最近一次被拒絕的憑證。</summary>
    public ServerCertificateInfo? Rejected => Volatile.Read(ref _rejected);

    public bool Validate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        var check = new CertificateCheck(null);
        if (check.Validate(sender, certificate, chain, errors))
        {
            return true;
        }

        if (certificate is not null && trustedCertificates.Contains(CertificateCheck.Fingerprint(certificate), StringComparer.Ordinal))
        {
            return true;
        }

        Volatile.Write(ref _rejected, check.Rejected);
        return false;
    }
}
