namespace MailDesk.Infrastructure.Ai.Providers.Anthropic;

/// <summary>
/// 一次呼叫專用的訊息處理常式：把請求交給配接器共用的連線處理常式，並記下回應的狀態碼、<c>retry-after</c>
/// 與轉址的目標。SDK 的例外不帶回應的標頭，所以重試時間與轉址的來源從這裡取得。
/// </summary>
/// <remarks>
/// 只記錄最後一個回應（SDK 的重試已關閉，一次呼叫只有一個請求）。處置時不處置共用的連線處理常式。
/// </remarks>
internal sealed class AnthropicResponseCapture(HttpMessageHandler transport, TimeProvider time) : HttpMessageHandler
{
    private readonly HttpMessageInvoker _transport = new(transport, disposeHandler: false);

    /// <summary>回應的 HTTP 狀態碼；還沒有回應時是 <see langword="null"/>。</summary>
    public int? StatusCode { get; private set; }

    /// <summary>回應的 <c>retry-after</c>（秒數或 HTTP 日期換算成的等待時間）。</summary>
    public TimeSpan? RetryAfter { get; private set; }

    /// <summary>回應是否為轉址（3xx）。</summary>
    public bool IsRedirect => StatusCode is >= 300 and < 400;

    /// <summary>轉址目標的 scheme、主機與連接埠（不含使用者資訊與路徑）；不是轉址或沒有可用的 <c>Location</c> 時是 <see langword="null"/>。</summary>
    public string? RedirectOrigin { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpResponseMessage response = await _transport.SendAsync(request, cancellationToken).ConfigureAwait(false);
        StatusCode = (int)response.StatusCode;
        RetryAfter = ReadRetryAfter(response);
        RedirectOrigin = IsRedirect ? ReadRedirectOrigin(response, request.RequestUri) : null;
        return response;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _transport.Dispose();
        }

        base.Dispose(disposing);
    }

    private TimeSpan? ReadRetryAfter(HttpResponseMessage response)
    {
        if (response.Headers.RetryAfter is not { } retryAfter)
        {
            return null;
        }

        if (retryAfter.Delta is { } delta)
        {
            return delta;
        }

        if (retryAfter.Date is { } date)
        {
            TimeSpan wait = date - time.GetUtcNow();
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }

        return null;
    }

    private static string? ReadRedirectOrigin(HttpResponseMessage response, Uri? requestUri)
    {
        if (response.Headers.Location is not { } location || (!location.IsAbsoluteUri && requestUri is null))
        {
            return null;
        }

        Uri target = location.IsAbsoluteUri ? location : new Uri(requestUri!, location);
        return target.Scheme is "http" or "https"
            ? target.GetComponents(UriComponents.Scheme | UriComponents.Host | UriComponents.StrongPort, UriFormat.UriEscaped)
            : target.Scheme;
    }
}
