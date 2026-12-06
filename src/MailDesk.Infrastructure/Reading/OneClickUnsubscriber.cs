using System.Net;
using System.Net.Http.Headers;
using System.Text;
using MailDesk.Core.Reading;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Reading;

/// <summary>
/// 以 <see cref="HttpClient"/> 送出一鍵退訂的 POST：本體是 <c>List-Unsubscribe=One-Click</c>，
/// <c>Content-Type</c> 是 <c>application/x-www-form-urlencoded</c>（不帶字元集參數）。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>除了 <c>Host</c>、<c>Content-Type</c>、<c>Content-Length</c> 與通用的 <c>User-Agent</c>（不透露應用程式）之外不送任何標頭：沒有 Cookie、認證、<c>Referer</c>、<c>Origin</c>。</description></item>
/// <item><description>不跟隨轉址：轉址回應即為結果（<see cref="OneClickUnsubscribeOutcome.Redirected"/>），轉址的目標不會收到請求。</description></item>
/// <item><description>從送出到收到回應的狀態最多 <see cref="Timeout"/>，以注入的時間來源計時；不讀取回應的內容。</description></item>
/// <item><description>日誌只記錄結果與狀態碼，不記錄網址。</description></item>
/// </list>
/// 傳入的 <see cref="HttpClient"/> 必須不使用 Cookie、不自動轉址（<see cref="CreateHttpClient"/> 建立的就是這樣），
/// 由這個物件擁有並在處置時一併處置。
/// </remarks>
public sealed partial class OneClickUnsubscriber : IOneClickUnsubscriber, IDisposable
{
    /// <summary>等待回應的時間上限。</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private const string FormType = "application/x-www-form-urlencoded";

    private static readonly byte[] Body = Encoding.ASCII.GetBytes(ListUnsubscribe.OneClickBody);

    private readonly HttpClient _client;
    private readonly TimeProvider _time;
    private readonly ILogger<OneClickUnsubscriber> _logger;

    /// <param name="client">送出請求的用戶端；必須不使用 Cookie、不自動轉址（以 <see cref="CreateHttpClient"/> 建立）。</param>
    /// <param name="time">計算逾時的時間來源。</param>
    /// <param name="logger">日誌。</param>
    public OneClickUnsubscriber(HttpClient client, TimeProvider time, ILogger<OneClickUnsubscriber> logger)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _client = client;
        _time = time;
        _logger = logger;
    }

    /// <summary>
    /// 建立一鍵退訂用的用戶端：不使用 Cookie、不自動轉址、不送認證、不要求壓縮；逾時由 <see cref="OneClickUnsubscriber"/> 以時間來源控制。
    /// 連線經過系統設定的代理伺服器，與使用者以瀏覽器開啟退訂網頁時相同。
    /// </summary>
    public static HttpClient CreateHttpClient() =>
        new(new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false,
            Credentials = null,
            PreAuthenticate = false,
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        })
        {
            Timeout = global::System.Threading.Timeout.InfiniteTimeSpan,
        };

    public async Task<OneClickUnsubscribeResult> UnsubscribeAsync(Uri target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!target.IsAbsoluteUri
            || (target.Scheme != Uri.UriSchemeHttps && target.Scheme != Uri.UriSchemeHttp)
            || target.IdnHost.Length == 0
            || target.UserInfo.Length > 0)
        {
            throw new ArgumentException("The one-click unsubscribe target must be an absolute http or https URL without user information.", nameof(target));
        }

        using var timeout = new CancellationTokenSource(Timeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        using var request = new HttpRequestMessage(HttpMethod.Post, target)
        {
            Content = new ByteArrayContent(Body),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(FormType);
        request.Headers.UserAgent.ParseAdd(RemoteImageFetcher.UserAgent);

        OneClickUnsubscribeResult result;
        try
        {
            using HttpResponseMessage response = await _client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token)
                .ConfigureAwait(false);
            int status = (int)response.StatusCode;
            result = status switch
            {
                >= 200 and < 300 => new OneClickUnsubscribeResult(OneClickUnsubscribeOutcome.Succeeded, status),
                >= 300 and < 400 => new OneClickUnsubscribeResult(OneClickUnsubscribeOutcome.Redirected, status),
                _ => new OneClickUnsubscribeResult(OneClickUnsubscribeOutcome.Refused, status),
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            result = new OneClickUnsubscribeResult(OneClickUnsubscribeOutcome.TimedOut);
        }
        catch (HttpRequestException)
        {
            result = new OneClickUnsubscribeResult(OneClickUnsubscribeOutcome.Unreachable);
        }

        UnsubscribeFinished(_logger, result.Outcome, result.StatusCode);
        return result;
    }

    public void Dispose() => _client.Dispose();

    [LoggerMessage(Level = LogLevel.Information, Message = "One-click unsubscribe finished: {Outcome} (status {StatusCode})")]
    private static partial void UnsubscribeFinished(ILogger logger, OneClickUnsubscribeOutcome outcome, int? statusCode);
}
