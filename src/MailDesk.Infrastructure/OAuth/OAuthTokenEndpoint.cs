using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using MailDesk.Core.Accounts;

namespace MailDesk.Infrastructure.OAuth;

/// <summary>權杖端點的成功回應。<see cref="ToString"/> 不輸出任何權杖。</summary>
internal sealed class OAuthTokenResponse(string accessToken, TimeSpan? expiresIn, string? refreshToken, string? scope, string? idToken)
{
    public string AccessToken { get; } = accessToken;

    /// <summary>回應的 <c>expires_in</c>；沒有、不是正數或無法解讀時為 <see langword="null"/>。</summary>
    public TimeSpan? ExpiresIn { get; } = expiresIn;

    public string? RefreshToken { get; } = refreshToken;

    /// <summary>授予的範圍（以空白分隔）；回應沒有這個欄位時為 <see langword="null"/>，表示與請求相同。</summary>
    public string? Scope { get; } = scope;

    public string? IdToken { get; } = idToken;

    public override string ToString() => "OAuth token response";
}

/// <summary>
/// 對權杖端點與撤銷端點送出表單請求，並把失敗轉成 <see cref="MailErrorException"/>。
/// 請求與回應的內容不寫入日誌，也不放進例外：它們含有授權碼、權杖與用戶端密鑰。
/// </summary>
/// <remarks>
/// 每個請求以注入的時間來源計時，30 秒沒有完成就以逾時失敗，不依賴 <see cref="HttpClient.Timeout"/>。
/// 回應最多讀取 64 KiB：權杖回應很小，超過的內容不會是權杖端點的回應。
/// </remarks>
internal sealed class OAuthTokenEndpoint(HttpClient httpClient, TimeProvider timeProvider)
{
    internal static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    private const int MaxResponseBytes = 64 * 1024;

    private static readonly JsonDocumentOptions JsonOptions = new() { MaxDepth = 16 };

    /// <summary>送出權杖請求（授權碼交換或刷新）。</summary>
    /// <exception cref="MailErrorException">端點回應錯誤、回應無法解讀、無法連線或逾時。</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> 被取消。</exception>
    /// <param name="endpoint">權杖端點。</param>
    /// <param name="form">表單的欄位。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <param name="additionalScope">
    /// 請求的是郵件以外的範圍（通訊錄、行事曆）：伺服器表示沒有同意這個範圍的錯誤分類為未授予範圍，而不是授權失效，
    /// 讓介面請使用者同意那個範圍，郵件不受影響。
    /// </param>
    public async Task<OAuthTokenResponse> RequestTokenAsync(Uri endpoint, IEnumerable<KeyValuePair<string, string>> form, CancellationToken cancellationToken, bool additionalScope = false)
    {
        (HttpStatusCode status, byte[] body) = await PostAsync(endpoint, form, cancellationToken).ConfigureAwait(false);
        using JsonDocument? document = TryParse(body);
        if (document is null || document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw Unreadable(status, "not-json");
        }

        JsonElement root = document.RootElement;
        if (root.TryGetProperty("error", out _) || !IsSuccess(status))
        {
            throw Failure(status, root, additionalScope);
        }

        string? accessToken = StringProperty(root, "access_token");
        if (string.IsNullOrEmpty(accessToken))
        {
            throw Unreadable(status, "no-access-token");
        }

        // 郵件的 XOAUTH2 只能使用 bearer 權杖；權杖類型的比對依 OAuth 的規定不分大小寫
        if (StringProperty(root, "token_type") is { } tokenType && !tokenType.Equals("Bearer", StringComparison.OrdinalIgnoreCase))
        {
            throw Unreadable(status, "token-type");
        }

        return new OAuthTokenResponse(
            accessToken,
            ExpiresIn(root),
            NonEmpty(StringProperty(root, "refresh_token")),
            StringProperty(root, "scope"),
            NonEmpty(StringProperty(root, "id_token")));
    }

    /// <summary>以撤銷端點撤銷權杖；2xx 表示成功。</summary>
    /// <exception cref="MailErrorException">端點拒絕、無法連線或逾時。</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> 被取消。</exception>
    public async Task RevokeAsync(Uri endpoint, string token, CancellationToken cancellationToken)
    {
        (HttpStatusCode status, byte[] body) = await PostAsync(endpoint, [new("token", token)], cancellationToken).ConfigureAwait(false);
        if (IsSuccess(status))
        {
            return;
        }

        using JsonDocument? document = TryParse(body);
        throw document is { RootElement.ValueKind: JsonValueKind.Object }
            ? Failure(status, document.RootElement)
            : Unreadable(status, "not-json");
    }

    private static bool IsSuccess(HttpStatusCode status) => (int)status is >= 200 and < 300;

    private static JsonDocument? TryParse(byte[] body)
    {
        try
        {
            return JsonDocument.Parse(body, JsonOptions);
        }
        catch (JsonException)
        {
            // 例外的訊息可能引用回應的片段，不保留
            return null;
        }
    }

    private static string? StringProperty(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? NonEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    /// <summary>
    /// <c>expires_in</c> 應該是秒數；部分伺服器以字串表示。沒有、不是正數或無法解讀時回傳 <see langword="null"/>，由呼叫端使用預設的有效期間。
    /// </summary>
    private static TimeSpan? ExpiresIn(JsonElement root)
    {
        if (!root.TryGetProperty("expires_in", out JsonElement value))
        {
            return null;
        }

        long seconds = value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out long number) => number,
            JsonValueKind.String when long.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out long number) => number,
            _ => 0,
        };

        // 上限一年：防止不合理的值讓權杖在快取中永遠不刷新，或溢位
        return seconds is > 0 and <= 366 * 24 * 3600 ? TimeSpan.FromSeconds(seconds) : null;
    }

    /// <summary>錯誤回應：依 <c>error</c>、Microsoft 的 <c>error_codes</c> 與狀態碼分類，診斷附上代碼與追蹤識別碼。</summary>
    private static MailErrorException Failure(HttpStatusCode status, JsonElement root, bool additionalScope = false)
    {
        string? error = StringProperty(root, "error");
        var codes = new List<long>();
        if (root.TryGetProperty("error_codes", out JsonElement errorCodes) && errorCodes.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement code in errorCodes.EnumerateArray())
            {
                if (code.ValueKind == JsonValueKind.Number && code.TryGetInt64(out long value))
                {
                    codes.Add(value);
                }
            }
        }

        MailErrorReason reason = additionalScope && OAuthErrorClassifier.IsScopeNotConsented(error, codes)
            ? MailErrorReason.ScopeNotGranted
            : OAuthErrorClassifier.ClassifyTokenError(status, error, codes);
        var diagnostic = new StringBuilder().Append(CultureInfo.InvariantCulture, $"http={(int)status}");
        if (error is not null)
        {
            diagnostic.Append(CultureInfo.InvariantCulture, $"; error={OAuthErrorClassifier.SafeCode(error)}");
        }

        if (codes.Count > 0)
        {
            diagnostic.Append("; codes=").AppendJoin(',', codes.Select(code => "AADSTS" + code.ToString(CultureInfo.InvariantCulture)));
        }

        if (OAuthErrorClassifier.SafeTraceId(StringProperty(root, "trace_id")) is { } traceId)
        {
            diagnostic.Append("; trace_id=").Append(traceId);
        }

        if (OAuthErrorClassifier.SafeTraceId(StringProperty(root, "correlation_id")) is { } correlationId)
        {
            diagnostic.Append("; correlation_id=").Append(correlationId);
        }

        return new MailErrorException(new MailError(reason, diagnostic.ToString()));
    }

    /// <summary>無法解讀的回應：5xx 與 429 仍是伺服器的暫時狀態，其他（例如被攔截網頁改寫成 HTML）是無法解讀。</summary>
    private static MailErrorException Unreadable(HttpStatusCode status, string what) =>
        new(new MailError(
            OAuthErrorClassifier.IsRetryableStatus(status) ? MailErrorReason.ServerUnavailable : MailErrorReason.UnexpectedResponse,
            $"http={(int)status}; {what}"));

    private static MailErrorReason NetworkReason(HttpRequestError error) => error switch
    {
        HttpRequestError.ResponseEnded => MailErrorReason.ConnectionLost,
        HttpRequestError.InvalidResponse or HttpRequestError.HttpProtocolError => MailErrorReason.UnexpectedResponse,
        _ => MailErrorReason.Unreachable,
    };

    private async Task<(HttpStatusCode Status, byte[] Body)> PostAsync(Uri endpoint, IEnumerable<KeyValuePair<string, string>> form, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(RequestTimeout, timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new FormUrlEncodedContent(form) };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        try
        {
            using HttpResponseMessage response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            byte[] body = await ReadBoundedAsync(response.Content, linked.Token).ConfigureAwait(false);
            return (response.StatusCode, body);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // 這裡的期限或 HttpClient 自己的逾時
            throw new MailErrorException(new MailError(MailErrorReason.TimedOut, "token-endpoint"));
        }
        catch (HttpRequestException exception)
        {
            // 例外的訊息只含主機與錯誤種類；請求的內容不在其中
            throw new MailErrorException(new MailError(NetworkReason(exception.HttpRequestError), $"token-endpoint; {exception.HttpRequestError}"), exception);
        }
        catch (IOException)
        {
            throw new MailErrorException(new MailError(MailErrorReason.ConnectionLost, "token-endpoint"));
        }
    }

    private static async Task<byte[]> ReadBoundedAsync(HttpContent content, CancellationToken cancellationToken)
    {
        Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var buffer = new MemoryStream();
            byte[] chunk = new byte[8192];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > MaxResponseBytes)
                {
                    throw new MailErrorException(new MailError(MailErrorReason.UnexpectedResponse, "token-endpoint; response-too-large"));
                }

                buffer.Write(chunk, 0, read);
            }

            return buffer.ToArray();
        }
    }
}
