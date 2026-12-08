using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MailDesk.Core.Accounts;
using MailDesk.Core.Contacts;
using MailDesk.Infrastructure.Contacts.Sync;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.OAuth;

/// <summary>以 OAuth 的 access token 呼叫的 REST 回應。<see cref="ToString"/> 不輸出內容。</summary>
/// <param name="Status">HTTP 狀態碼。</param>
/// <param name="Body">本文（UTF-8 的 JSON）；沒有時是空的。</param>
public sealed record OAuthRestResponse(int Status, string Body)
{
    /// <summary>伺服器以 <c>Retry-After</c> 要求的等待時間。</summary>
    public TimeSpan? RetryAfter { get; init; }

    public bool IsSuccess => Status is >= 200 and < 300;

    /// <summary>本文解析成的 JSON 物件；不是 JSON 物件時為 <see langword="null"/>。</summary>
    public JsonObject? Json()
    {
        if (Body.Length == 0)
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(Body, documentOptions: new JsonDocumentOptions { MaxDepth = 64 }) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public override string ToString() => $"HTTP {Status}";
}

/// <summary>
/// 通訊錄的 REST 供應者（Google People API、Microsoft Graph）共用的請求：附上那個帳號通訊錄範圍的 access token，
/// 權杖被拒（401）時丟棄快取、立即以新的權杖重送同一個請求一次，仍被拒才交給呼叫端（依帳密被拒的規則重試）。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>只送往 API 的來源（與基底網址相同的協定、主機與埠）：伺服器回傳的分頁與同步網址也要通過這個檢查，權杖才不會被送到別處。</item>
/// <item>每個請求的逾時是 60 秒；回應的本文最多 20 MB。不自動跟隨轉址。</item>
/// <item>日誌只記錄方法、狀態碼與耗時，不記錄網址、權杖與內容。</item>
/// </list>
/// </remarks>
public sealed partial class OAuthRestClient
{
    /// <summary>每個請求的逾時。</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(60);

    /// <summary>回應本文的上限。</summary>
    public const int MaxResponseBytes = 20 * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly IOAuthAccessTokens _tokens;
    private readonly AccountConnectionSettings _connection;
    private readonly OAuthScopeKind _kind;
    private readonly Uri _origin;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    /// <param name="http">送出請求；不應自動跟隨轉址。</param>
    /// <param name="tokens">access token 的來源。</param>
    /// <param name="connection">帳號的連線設定（refresh token 與用戶端）。</param>
    /// <param name="kind">權杖的範圍。</param>
    /// <param name="apiBase">API 的基底網址；只有它的來源可以收到權杖。</param>
    /// <param name="time">逾時的時間來源。</param>
    /// <param name="logger">日誌。</param>
    public OAuthRestClient(HttpClient http, IOAuthAccessTokens tokens, AccountConnectionSettings connection, OAuthScopeKind kind, Uri apiBase, TimeProvider time, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(apiBase);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _http = http;
        _tokens = tokens;
        _connection = connection;
        _kind = kind;
        _origin = apiBase;
        _time = time;
        _logger = logger;
    }

    /// <summary>
    /// API 的基底網址必須是 https；只有測試用的本機回送位址可以是 http（權杖不會離開這台電腦）。
    /// </summary>
    /// <exception cref="ArgumentException">不符合時。</exception>
    public static Uri RequireApiBase(Uri apiBase)
    {
        ArgumentNullException.ThrowIfNull(apiBase);
        if (!apiBase.IsAbsoluteUri
            || !(apiBase.Scheme == Uri.UriSchemeHttps || (apiBase.Scheme == Uri.UriSchemeHttp && apiBase.IsLoopback))
            || !string.IsNullOrEmpty(apiBase.UserInfo) || !string.IsNullOrEmpty(apiBase.Query) || !apiBase.AbsolutePath.EndsWith('/'))
        {
            throw new ArgumentException("The API base must be an https address (or a loopback address for tests) ending with a slash.", nameof(apiBase));
        }

        return apiBase;
    }

    /// <summary><paramref name="url"/> 與 API 同一個來源（協定、主機與埠）。</summary>
    public bool IsSameOrigin(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return url.IsAbsoluteUri && Uri.Compare(url, _origin, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;
    }

    /// <summary>送出請求；權杖被拒時刷新並重送一次。</summary>
    /// <param name="method">方法。</param>
    /// <param name="url">網址；必須與 API 同一個來源。</param>
    /// <param name="body">JSON 本文；沒有時為 <see langword="null"/>。</param>
    /// <param name="headers">額外的標頭（例如 <c>If-Match</c>）。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="ContactSyncException">網址不屬於 API、無法取得權杖、無法連線、逾時或回應太大。</exception>
    public async Task<OAuthRestResponse> SendAsync(HttpMethod method, Uri url, JsonNode? body, IEnumerable<KeyValuePair<string, string>>? headers, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(url);
        if (!IsSameOrigin(url))
        {
            throw new ContactSyncException(ContactSyncFailure.OutsideOrigin);
        }

        string? payload = body?.ToJsonString();
        string token = await TokenAsync(cancellationToken).ConfigureAwait(false);
        OAuthRestResponse response = await SendOnceAsync(method, url, payload, headers, token, cancellationToken).ConfigureAwait(false);
        if (response.Status != (int)HttpStatusCode.Unauthorized)
        {
            return response;
        }

        // 權杖被拒：丟棄快取並立即以新的權杖重送一次；仍被拒時交給呼叫端
        TokenRejected(_logger, method.Method, _kind);
        _tokens.Reject(_connection, token);
        token = await TokenAsync(cancellationToken).ConfigureAwait(false);
        response = await SendOnceAsync(method, url, payload, headers, token, cancellationToken).ConfigureAwait(false);
        if (response.Status == (int)HttpStatusCode.Unauthorized)
        {
            // 新的權杖也被拒：同樣丟棄，依帳密被拒的規則等待之後的下一輪再刷新
            _tokens.Reject(_connection, token);
        }

        return response;
    }

    /// <summary>
    /// 失敗的回應對應到同步的錯誤（列出與取得變更時使用）：401 帳密被拒、403 存取被拒、404 與 410 找不到、408、429 與 5xx 暫時無法服務（附 <c>Retry-After</c>），其他是無法解讀。
    /// </summary>
    public static ContactSyncException Failure(OAuthRestResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        ContactSyncFailure failure = response.Status switch
        {
            401 => ContactSyncFailure.CredentialRejected,
            403 => ContactSyncFailure.Forbidden,
            404 or 410 => ContactSyncFailure.ServiceNotFound,
            408 or 429 or >= 500 => ContactSyncFailure.ServerUnavailable,
            _ => ContactSyncFailure.InvalidResponse,
        };
        return new ContactSyncException(failure) { StatusCode = response.Status, RetryAfter = response.RetryAfter };
    }

    /// <summary>寫入的結果（套用意圖時使用）：版本衝突由呼叫端先判斷，其他依狀態碼。</summary>
    public static RemoteResult Result(OAuthRestResponse response, RemoteItem? item = null)
    {
        ArgumentNullException.ThrowIfNull(response);
        RemoteOutcome outcome = response.Status switch
        {
            >= 200 and < 300 => RemoteOutcome.Succeeded,
            401 => RemoteOutcome.CredentialRejected,
            404 or 410 => RemoteOutcome.NotFound,
            412 => RemoteOutcome.VersionConflict,
            408 or 429 or >= 500 => RemoteOutcome.Transient,
            _ => RemoteOutcome.Rejected,
        };
        return new RemoteResult(outcome)
        {
            Item = outcome == RemoteOutcome.Succeeded ? item : null,
            StatusCode = response.Status,
            RetryAfter = response.RetryAfter,
            Failure = outcome switch
            {
                RemoteOutcome.CredentialRejected => ContactSyncFailure.CredentialRejected,
                RemoteOutcome.Transient => ContactSyncFailure.ServerUnavailable,
                _ => ContactSyncFailure.None,
            },
        };
    }

    /// <summary>取得權杖的失敗對應到同步的錯誤。</summary>
    internal static ContactSyncException TokenFailure(MailErrorException ex) => new(
        ex.Error.Reason switch
        {
            MailErrorReason.ScopeNotGranted => ContactSyncFailure.ScopeNotGranted,
            MailErrorReason.Unreachable or MailErrorReason.ConnectionLost or MailErrorReason.TimedOut => ContactSyncFailure.Unreachable,
            MailErrorReason.ServerUnavailable or MailErrorReason.TooManyConnections or MailErrorReason.ServerFailure => ContactSyncFailure.ServerUnavailable,
            MailErrorReason.AccessBlocked or MailErrorReason.AuthorizationDenied => ContactSyncFailure.Forbidden,

            // refresh token 被撤銷或過期：依帳密被拒的規則重試，之後標示需要重新登入（只影響通訊錄同步）
            MailErrorReason.AuthorizationRevoked => ContactSyncFailure.CredentialRejected,
            _ => ContactSyncFailure.AccountUnusable,
        },
        ex);

    private async Task<string> TokenAsync(CancellationToken cancellationToken)
    {
        try
        {
            return (await _tokens.GetAsync(_connection, _kind, cancellationToken).ConfigureAwait(false)).Value;
        }
        catch (MailErrorException ex)
        {
            throw TokenFailure(ex);
        }
    }

    private async Task<OAuthRestResponse> SendOnceAsync(HttpMethod method, Uri url, string? payload, IEnumerable<KeyValuePair<string, string>>? headers, string token, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(RequestTimeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        long started = _time.GetTimestamp();
        using var message = new HttpRequestMessage(method, url);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        foreach ((string name, string value) in headers ?? [])
        {
            message.Headers.TryAddWithoutValidation(name, value);
        }

        if (payload is not null)
        {
            message.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(payload));
            message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        }

        try
        {
            using HttpResponseMessage response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            string body = await ReadAsync(response.Content, linked.Token).ConfigureAwait(false);
            int status = (int)response.StatusCode;
            long elapsed = (long)_time.GetElapsedTime(started).TotalMilliseconds;
            RequestCompleted(_logger, method.Method, status, elapsed);
            return new OAuthRestResponse(status, body) { RetryAfter = RetryAfter(response) };
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ContactSyncException(ContactSyncFailure.Unreachable, ex);
        }
        catch (HttpRequestException ex)
        {
            // 例外的訊息只含主機與錯誤的種類；不記錄網址的路徑
            RequestFailed(_logger, method.Method, ex.HttpRequestError);
            throw new ContactSyncException(ContactSyncFailure.Unreachable, ex);
        }
        catch (IOException ex)
        {
            throw new ContactSyncException(ContactSyncFailure.Unreachable, ex);
        }
    }

    private static async Task<string> ReadAsync(HttpContent content, CancellationToken cancellationToken)
    {
        Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var buffer = new MemoryStream();
            byte[] chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > MaxResponseBytes)
                {
                    throw new ContactSyncException(ContactSyncFailure.InvalidResponse);
                }

                buffer.Write(chunk, 0, read);
            }

            return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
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
            return delta;
        }

        return retryAfter.Date is { } date ? date - _time.GetUtcNow() : null;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "REST {Method} finished with HTTP {Status} in {ElapsedMs} ms")]
    private static partial void RequestCompleted(ILogger logger, string method, int status, long elapsedMs);

    [LoggerMessage(Level = LogLevel.Information, Message = "REST {Method} failed ({Error})")]
    private static partial void RequestFailed(ILogger logger, string method, HttpRequestError error);

    [LoggerMessage(Level = LogLevel.Information, Message = "REST {Method}: the {Kind} access token was rejected; retrying once with a new token")]
    private static partial void TokenRejected(ILogger logger, string method, OAuthScopeKind kind);

    /// <summary>以不變文化格式化整數（查詢字串用）。</summary>
    internal static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
