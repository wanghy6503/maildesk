using System.Collections.Frozen;
using System.Globalization;
using System.Net;
using MailDesk.Core.Accounts;

namespace MailDesk.Infrastructure.OAuth;

/// <summary>
/// 把授權端點與權杖端點的錯誤分類成 <see cref="MailErrorReason"/>。只依 OAuth 的 <c>error</c> 欄位、
/// Microsoft 回應中數字的 <c>error_codes</c> 與 HTTP 狀態碼判斷，不比對任何描述文字：描述會隨語系與版本改變。
/// </summary>
internal static class OAuthErrorClassifier
{
    /// <summary>
    /// Microsoft 身分識別平台的錯誤代碼（回應中的 <c>error_codes</c>，訊息中顯示為 AADSTS 加上代碼）。
    /// 這些代碼的分類優先於 <c>error</c> 欄位：例如條件式存取的封鎖以 <c>invalid_grant</c> 回應，
    /// 但重新登入也無法解決，屬於政策而不是授權失效。不在表中的代碼依 <c>error</c> 欄位分類。
    /// </summary>
    internal static readonly FrozenDictionary<long, MailErrorReason> MicrosoftErrorCodes = new Dictionary<long, MailErrorReason>
    {
        // 條件式存取：裝置必須符合組織的規範
        [53000] = MailErrorReason.AccessBlocked,

        // 條件式存取：裝置必須加入網域
        [53001] = MailErrorReason.AccessBlocked,

        // 條件式存取：只允許核准的用戶端應用程式
        [53002] = MailErrorReason.AccessBlocked,

        // 條件式存取原則封鎖了這次存取
        [53003] = MailErrorReason.AccessBlocked,

        // 因為登入風險，無法註冊多重要素驗證而被封鎖
        [53004] = MailErrorReason.AccessBlocked,

        // 租用戶的安全性原則封鎖了這次存取
        [530032] = MailErrorReason.AccessBlocked,

        // 條件式存取的一般失敗
        [50131] = MailErrorReason.AccessBlocked,

        // 系統管理員沒有把使用者指派給這個應用程式
        [50105] = MailErrorReason.AccessBlocked,

        // 使用者帳號已被停用
        [50057] = MailErrorReason.AccessBlocked,

        // 帳號被鎖定，或來自可疑 IP 位址的登入被封鎖
        [50053] = MailErrorReason.AccessBlocked,

        // 這個授權需要系統管理員同意
        [90094] = MailErrorReason.AccessBlocked,

        // 這個授權需要系統管理員同意，使用者已送出核准要求
        [90095] = MailErrorReason.AccessBlocked,

        // 轉址位址與應用程式註冊的不符
        [50011] = MailErrorReason.ClientRegistrationInvalid,

        // 單一租用戶的應用程式不能使用 common 端點，要指定租用戶或改為多租用戶
        [50194] = MailErrorReason.ClientRegistrationInvalid,

        // 在目錄中找不到這個應用程式（識別碼錯誤，或應用程式不屬於這個租用戶）
        [700016] = MailErrorReason.ClientRegistrationInvalid,

        // 用戶端密鑰錯誤
        [7000215] = MailErrorReason.ClientRegistrationInvalid,

        // 應用程式要求用戶端密鑰或憑證：註冊時沒有允許公開用戶端流程
        [7000218] = MailErrorReason.ClientRegistrationInvalid,
    }.ToFrozenDictionary();

    /// <summary>權杖端點的錯誤回應。</summary>
    /// <param name="status">HTTP 狀態碼。</param>
    /// <param name="error">回應的 <c>error</c> 欄位；沒有時為 <see langword="null"/>。</param>
    /// <param name="microsoftCodes">Microsoft 的 <c>error_codes</c>。</param>
    public static MailErrorReason ClassifyTokenError(HttpStatusCode status, string? error, IReadOnlyList<long> microsoftCodes)
    {
        ArgumentNullException.ThrowIfNull(microsoftCodes);

        // 一個回應可能帶有多個代碼；政策優先，因為它是重新授權也無法解決的原因
        MailErrorReason? fromCodes = null;
        foreach (long code in microsoftCodes)
        {
            if (MicrosoftErrorCodes.TryGetValue(code, out MailErrorReason reason) && fromCodes != MailErrorReason.AccessBlocked)
            {
                fromCodes = reason;
            }
        }

        if (fromCodes is { } classified)
        {
            return classified;
        }

        return error switch
        {
            // 被撤銷、過期、密碼變更、同意被撤回、需要多重要素驗證：使用者重新登入就能解決
            "invalid_grant" or "interaction_required" or "consent_required" => MailErrorReason.AuthorizationRevoked,
            "invalid_client" or "unauthorized_client" => MailErrorReason.ClientRegistrationInvalid,
            "access_denied" => MailErrorReason.AccessBlocked,
            "temporarily_unavailable" or "server_error" => MailErrorReason.ServerUnavailable,
            _ when IsRetryableStatus(status) => MailErrorReason.ServerUnavailable,
            _ => MailErrorReason.UnexpectedResponse,
        };
    }

    /// <summary>
    /// 授權端點經由轉址帶回的錯誤（state 相符時）。使用者在登入或同意畫面拒絕是 <c>access_denied</c>。
    /// </summary>
    public static MailErrorReason ClassifyAuthorizationError(string error) => error switch
    {
        "access_denied" => MailErrorReason.AuthorizationDenied,

        // 用戶端識別碼錯誤、應用程式類型不允許授權碼流程、範圍不被這個用戶端接受：都要重新設定用戶端
        "unauthorized_client" or "invalid_client" or "invalid_scope" or "unsupported_response_type" => MailErrorReason.ClientRegistrationInvalid,
        "server_error" or "temporarily_unavailable" => MailErrorReason.ServerUnavailable,
        _ => MailErrorReason.UnexpectedResponse,
    };

    /// <summary>HTTP 5xx 與 429（請求過多）是伺服器的暫時狀態，可以退避後重試。</summary>
    /// <summary>
    /// 刷新郵件以外的範圍時，伺服器表示使用者沒有同意這個範圍：<c>consent_required</c>、<c>invalid_scope</c>，
    /// 或 Microsoft 的「使用者或系統管理員沒有同意」（AADSTS65001，以 <c>invalid_grant</c> 回應）。
    /// </summary>
    public static bool IsScopeNotConsented(string? error, IReadOnlyList<long> microsoftCodes)
    {
        ArgumentNullException.ThrowIfNull(microsoftCodes);
        return error is "consent_required" or "invalid_scope" || microsoftCodes.Contains(65001);
    }

    public static bool IsRetryableStatus(HttpStatusCode status) => (int)status >= 500 || status == HttpStatusCode.TooManyRequests;

    /// <summary>
    /// 只保留看起來是錯誤代碼的值寫入診斷與日誌：回應可能被攔截網頁改寫，任意內容都不寫出去。
    /// </summary>
    public static string SafeCode(string? value) =>
        value is { Length: > 0 and <= 64 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.')
            ? value
            : "unrecognised";

    /// <summary>追蹤識別碼只接受 GUID，以標準格式寫出。</summary>
    public static string? SafeTraceId(string? value) =>
        Guid.TryParse(value, out Guid id) ? id.ToString("D", CultureInfo.InvariantCulture) : null;
}
