using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Anthropic.Exceptions;
using MailDesk.Core.Ai;
using MailDesk.Infrastructure.Ai.Providers.OpenAiCompatible;

namespace MailDesk.Infrastructure.Ai.Providers.Anthropic;

/// <summary>
/// 把 Anthropic SDK 的例外、串流中的錯誤事件與 HTTP 狀態對應成 <see cref="AiModelException"/>。
/// SDK 的例外訊息含回應的本文，所以從不當作內部例外附上；訊息只描述種類與狀態碼。
/// 伺服器的錯誤類型只在它像一個代碼（英數字與少數符號、長度有限）時保留。
/// </summary>
internal static partial class AnthropicErrors
{
    /// <summary>以錯誤類型回報、沒有 HTTP 狀態的錯誤（串流中的錯誤事件），依類型判斷種類。</summary>
    private static readonly Dictionary<string, AiFailureKind> KindsByType = new(StringComparer.Ordinal)
    {
        ["invalid_request_error"] = AiFailureKind.InvalidRequest,
        ["authentication_error"] = AiFailureKind.Authentication,
        ["permission_error"] = AiFailureKind.PermissionDenied,
        ["not_found_error"] = AiFailureKind.ModelNotFound,
        ["request_too_large"] = AiFailureKind.ContextTooLong,
        ["rate_limit_error"] = AiFailureKind.RateLimited,
        ["overloaded_error"] = AiFailureKind.Overloaded,
        ["api_error"] = AiFailureKind.ServerError,
        ["timeout_error"] = AiFailureKind.ServerError,
    };

    /// <summary>
    /// SDK 呼叫擲出的例外。回應是轉址時一律是 <see cref="AiFailureKind.Redirected"/>（附目標的來源）；
    /// HTTP 錯誤依 SDK 的例外型別對應種類，重試時間取自 <paramref name="capture"/> 記下的 <c>retry-after</c>；
    /// 串流中的錯誤事件依錯誤類型；連線失敗是 <see cref="AiFailureKind.Network"/>；回應無法解讀是 <see cref="AiFailureKind.InvalidResponse"/>。
    /// </summary>
    public static AiModelException FromException(Exception exception, AnthropicResponseCapture capture)
    {
        if (capture.IsRedirect)
        {
            return Redirected(capture);
        }

        return exception switch
        {
            AnthropicApiException api => FromStatus(api, capture),
            AnthropicSseException stream => FromErrorType(ErrorType(stream)),
            AnthropicIOException io => Network(io.InnerException),
            HttpRequestException or IOException => Network(exception),
            AnthropicInvalidDataException or JsonException => InvalidResponse("The response could not be decoded."),

            // 逾時與連線層的取消（呼叫端的取消在這之前已經處理）
            OperationCanceledException => Network(null),
            _ => InvalidResponse("The response could not be processed."),
        };
    }

    /// <summary>
    /// 回應本文中 <c>{"type": "error", "error": {"type": …}}</c> 的內層錯誤物件（一般請求的本文，或 SDK 沒有攔下的串流事件）；
    /// 依錯誤類型對應種類。
    /// </summary>
    public static AiModelException FromErrorObject(JsonElement? error) =>
        FromErrorType(Sanitize(error is { ValueKind: JsonValueKind.Object } value ? JsonFields.String(value, "type") : null));

    /// <summary>串流在訊息結束事件之前結束（正常關閉）；轉址的回應被 SDK 當成空的串流時仍以轉址回報。</summary>
    public static AiModelException StreamEndedEarly(AnthropicResponseCapture capture) =>
        capture.IsRedirect
            ? Redirected(capture)
            : new AiModelException(AiFailureKind.Network, "The response stream ended before the model finished.");

    /// <summary>連線、TLS 或中途中斷。</summary>
    public static AiModelException Network(Exception? innerException) =>
        new(AiFailureKind.Network, "The connection to the endpoint failed or was interrupted.", innerException);

    /// <summary>回應不是預期的格式。刻意不附上解析器的例外：它的訊息可能引用回應中的字元。</summary>
    public static AiModelException InvalidResponse(string message) => new(AiFailureKind.InvalidResponse, message);

    private static AiModelException FromStatus(AnthropicApiException exception, AnthropicResponseCapture capture)
    {
        int status = (int)exception.StatusCode;
        AiFailureKind kind = exception switch
        {
            AnthropicUnauthorizedException => AiFailureKind.Authentication,
            AnthropicForbiddenException => AiFailureKind.PermissionDenied,
            AnthropicNotFoundException => AiFailureKind.ModelNotFound,
            AnthropicContentTooLargeException => AiFailureKind.ContextTooLong,
            AnthropicRateLimitException => AiFailureKind.RateLimited,
            AnthropicOverloadedException or AnthropicServiceUnavailableException => AiFailureKind.Overloaded,
            Anthropic5xxException => AiFailureKind.ServerError,
            Anthropic4xxException => AiFailureKind.InvalidRequest,
            _ => status >= 500 ? AiFailureKind.ServerError : AiFailureKind.InvalidRequest,
        };

        return new AiModelException(kind, $"The endpoint responded with HTTP {status.ToString(CultureInfo.InvariantCulture)} ({kind}).")
        {
            StatusCode = status,
            RetryAfter = capture.StatusCode == status ? capture.RetryAfter : null,
            ServerErrorType = ErrorType(exception),
        };
    }

    private static AiModelException FromErrorType(string? type)
    {
        AiFailureKind kind = type is not null && KindsByType.TryGetValue(type, out AiFailureKind known) ? known : AiFailureKind.ServerError;
        return new AiModelException(kind, $"The endpoint reported an error in the response ({kind}).")
        {
            ServerErrorType = type,
        };
    }

    private static AiModelException Redirected(AnthropicResponseCapture capture)
    {
        int status = capture.StatusCode ?? 0;
        return new AiModelException(AiFailureKind.Redirected, $"The endpoint redirected the request (HTTP {status.ToString(CultureInfo.InvariantCulture)}); redirects are not followed.")
        {
            StatusCode = status,
            RedirectOrigin = capture.RedirectOrigin,
        };
    }

    /// <summary>SDK 從錯誤本文取出的錯誤類型；本文不是預期的格式時讀取會失敗，這時視為沒有類型。</summary>
    private static string? ErrorType(AnthropicServiceException exception)
    {
        try
        {
            return Sanitize(exception.Type?.Raw());
        }
        catch (Exception reading) when (reading is AnthropicInvalidDataException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string? Sanitize(string? value) => value is not null && ErrorTypePattern().IsMatch(value) ? value : null;

    [GeneratedRegex("^[A-Za-z0-9_.:-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex ErrorTypePattern();
}
