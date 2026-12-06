using System.Buffers;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using MailDesk.Core.Ai;

namespace MailDesk.Infrastructure.Ai.Providers.OpenAiCompatible;

/// <summary>
/// 把 OpenAI 相容端點的失敗對應成 <see cref="AiModelException"/>。
/// 訊息只描述種類與狀態碼，不含回應的內容；伺服器的錯誤類型只在它像一個代碼（英數字與少數符號、長度有限）時保留，
/// 所以伺服器無法經由這個欄位把回應的內容帶進日誌或介面。
/// </summary>
internal static partial class OpenAiErrors
{
    /// <summary>讀取錯誤回應的本文時最多讀取的位元組數；只為了取出錯誤類型。</summary>
    private const int MaxErrorBodyBytes = 64 * 1024;

    /// <summary>表示輸入超過模型上限的錯誤代碼。</summary>
    private const string ContextLengthExceeded = "context_length_exceeded";

    /// <summary>以 HTTP 狀態碼之外的方式回報的錯誤（串流中的錯誤物件），依類型代碼判斷種類。</summary>
    private static readonly Dictionary<string, AiFailureKind> KindsByType = new(StringComparer.OrdinalIgnoreCase)
    {
        [ContextLengthExceeded] = AiFailureKind.ContextTooLong,
        ["invalid_request_error"] = AiFailureKind.InvalidRequest,
        ["authentication_error"] = AiFailureKind.Authentication,
        ["invalid_api_key"] = AiFailureKind.Authentication,
        ["permission_error"] = AiFailureKind.PermissionDenied,
        ["permission_denied"] = AiFailureKind.PermissionDenied,
        ["not_found_error"] = AiFailureKind.ModelNotFound,
        ["model_not_found"] = AiFailureKind.ModelNotFound,
        ["rate_limit_error"] = AiFailureKind.RateLimited,
        ["rate_limit_exceeded"] = AiFailureKind.RateLimited,
        ["insufficient_quota"] = AiFailureKind.RateLimited,
        ["overloaded"] = AiFailureKind.Overloaded,
        ["overloaded_error"] = AiFailureKind.Overloaded,
        ["service_unavailable"] = AiFailureKind.Overloaded,
        ["server_error"] = AiFailureKind.ServerError,
        ["internal_error"] = AiFailureKind.ServerError,
        ["api_error"] = AiFailureKind.ServerError,
    };

    /// <summary>
    /// 非 2xx 的回應。3xx 是 <see cref="AiFailureKind.Redirected"/>（附轉址目標的來源，不跟隨）；
    /// 其他依狀態碼對應種類，並取出 <c>retry-after</c>（秒數或 HTTP 日期）與伺服器的錯誤類型。
    /// </summary>
    public static async Task<AiModelException> FromResponseAsync(
        HttpResponseMessage response,
        Uri requestUri,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        int status = (int)response.StatusCode;
        if (status is >= 300 and < 400)
        {
            return new AiModelException(AiFailureKind.Redirected, $"The endpoint redirected the request (HTTP {status}); redirects are not followed.")
            {
                StatusCode = status,
                RedirectOrigin = RedirectOrigin(response, requestUri),
            };
        }

        (string? type, string? code) = await ReadErrorCodesAsync(response, cancellationToken).ConfigureAwait(false);
        AiFailureKind kind = KindForStatus(status, type, code);
        return new AiModelException(kind, $"The endpoint responded with HTTP {status.ToString(CultureInfo.InvariantCulture)} ({kind}).")
        {
            StatusCode = status,
            RetryAfter = RetryAfter(response, time),
            ServerErrorType = Sanitize(type ?? code),
        };
    }

    /// <summary>
    /// 回應本文中的錯誤物件（串流中的 <c>data: {"error": …}</c>，或狀態 200 的本文）。
    /// 錯誤物件帶 400 ～ 599 的數字狀態時依狀態對應，否則依類型代碼，都不認得時是 <see cref="AiFailureKind.ServerError"/>。
    /// </summary>
    public static AiModelException FromErrorObject(JsonElement root)
    {
        (string? type, string? code, int? status) = ErrorCodes(root);
        AiFailureKind kind = status is { } known
            ? KindForStatus(known, type, code)
            : KindForType(code) ?? KindForType(type) ?? AiFailureKind.ServerError;
        return new AiModelException(kind, $"The endpoint reported an error in the response body ({kind}).")
        {
            ServerErrorType = Sanitize(type ?? code),
        };
    }

    /// <summary>連線、TLS 或中途中斷。</summary>
    public static AiModelException Network(Exception innerException) =>
        new(AiFailureKind.Network, "The connection to the endpoint failed or was interrupted.", innerException);

    /// <summary>串流在結束原因之前結束。</summary>
    public static AiModelException StreamEndedEarly(Exception? innerException) =>
        new(AiFailureKind.Network, "The response stream ended before the model finished.", innerException);

    /// <summary>
    /// 回應不是預期的格式。刻意不附上解析器的例外：它的訊息可能引用回應中的字元。
    /// </summary>
    public static AiModelException InvalidResponse(string message) => new(AiFailureKind.InvalidResponse, message);

    /// <summary>本文是否含錯誤物件（<c>error</c> 欄位，或 <c>"object": "error"</c>）。</summary>
    public static bool IsErrorObject(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object
        && ((root.TryGetProperty("error", out JsonElement error) && error.ValueKind is JsonValueKind.Object or JsonValueKind.String)
            || (root.TryGetProperty("object", out JsonElement kind) && kind.ValueKind == JsonValueKind.String && kind.ValueEquals("error")));

    private static AiFailureKind KindForStatus(int status, string? type, string? code) => status switch
    {
        400 => IsContextTooLong(type, code) ? AiFailureKind.ContextTooLong : AiFailureKind.InvalidRequest,
        401 => AiFailureKind.Authentication,
        403 => AiFailureKind.PermissionDenied,
        404 => AiFailureKind.ModelNotFound,
        413 => AiFailureKind.ContextTooLong,
        429 => AiFailureKind.RateLimited,
        503 or 529 => AiFailureKind.Overloaded,
        >= 500 => AiFailureKind.ServerError,
        _ => AiFailureKind.InvalidRequest,
    };

    private static AiFailureKind? KindForType(string? value) =>
        value is not null && KindsByType.TryGetValue(value, out AiFailureKind kind) ? kind : null;

    private static bool IsContextTooLong(string? type, string? code) =>
        string.Equals(code, ContextLengthExceeded, StringComparison.OrdinalIgnoreCase)
        || string.Equals(type, ContextLengthExceeded, StringComparison.OrdinalIgnoreCase);

    private static TimeSpan? RetryAfter(HttpResponseMessage response, TimeProvider time)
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

    /// <summary>轉址目標的 scheme、主機與連接埠（不含使用者資訊與路徑）；沒有可用的 <c>Location</c> 時是 <see langword="null"/>。</summary>
    private static string? RedirectOrigin(HttpResponseMessage response, Uri requestUri)
    {
        if (response.Headers.Location is not { } location)
        {
            return null;
        }

        Uri target = location.IsAbsoluteUri ? location : new Uri(requestUri, location);
        return target.Scheme is "http" or "https"
            ? target.GetComponents(UriComponents.Scheme | UriComponents.Host | UriComponents.StrongPort, UriFormat.UriEscaped)
            : target.Scheme;
    }

    private static async Task<(string? Type, string? Code)> ReadErrorCodesAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(MaxErrorBodyBytes);
        try
        {
            int length = 0;
            Stream body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (body.ConfigureAwait(false))
            {
                int read;
                while (length < MaxErrorBodyBytes
                    && (read = await body.ReadAsync(buffer.AsMemory(length, MaxErrorBodyBytes - length), cancellationToken).ConfigureAwait(false)) > 0)
                {
                    length += read;
                }
            }

            using JsonDocument document = JsonDocument.Parse(buffer.AsMemory(0, length));
            (string? type, string? code, _) = ErrorCodes(document.RootElement);
            return (type, code);
        }
        catch (Exception exception) when (exception is JsonException or IOException or HttpRequestException)
        {
            // 錯誤的本文只用來取出類型代碼；讀不到或不是 JSON 時仍以狀態碼回報
            cancellationToken.ThrowIfCancellationRequested();
            return (null, null);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// 取出錯誤的類型、代碼與數字狀態。支援 <c>{"error": {"type", "code"}}</c>、<c>{"error": "文字"}</c>
    /// 與把欄位放在最外層的 <c>{"object": "error", "type", "code"}</c>。
    /// </summary>
    private static (string? Type, string? Code, int? Status) ErrorCodes(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return (null, null, null);
        }

        JsonElement error = root.TryGetProperty("error", out JsonElement nested) ? nested : root;
        if (error.ValueKind != JsonValueKind.Object)
        {
            return (null, null, null);
        }

        string? type = JsonFields.String(error, "type");
        string? code = JsonFields.String(error, "code");
        long? number = JsonFields.Int64(error, "code") ?? JsonFields.Int64(error, "status");
        int? status = number is >= 400 and < 600 ? (int)number.Value : null;
        return (type, code, status);
    }

    private static string? Sanitize(string? value) => value is not null && ErrorTypePattern().IsMatch(value) ? value : null;

    [GeneratedRegex("^[A-Za-z0-9_.:-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex ErrorTypePattern();
}
