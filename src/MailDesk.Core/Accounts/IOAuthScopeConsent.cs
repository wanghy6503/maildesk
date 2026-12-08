using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Accounts;

/// <summary>
/// OAuth 授權範圍的種類。郵件的範圍在新增帳號時取得；通訊錄與行事曆的範圍在使用者開啟同步時以漸進同意另外取得，
/// access token 也依種類分別快取（不同的資源有不同的權杖）。
/// </summary>
public enum OAuthScopeKind
{
    /// <summary>收信與寄信。</summary>
    Mail,

    /// <summary>通訊錄（Google People API、Microsoft Graph 的聯絡人）。</summary>
    Contacts,

    /// <summary>行事曆（Google 的 CalDAV）。</summary>
    Calendar,
}

/// <summary>帳號對某一種授權範圍的狀態。</summary>
public enum OAuthScopeStatus
{
    /// <summary>帳號不是以 OAuth 登入（密碼類帳號不需要同意）。</summary>
    NotApplicable,

    /// <summary>這個供應者不支援這種範圍（例如 Microsoft 的行事曆）。</summary>
    NotSupported,

    /// <summary>還沒有授予：開啟同步之前要先在瀏覽器同意。</summary>
    NotGranted,

    /// <summary>已授予。授予的範圍之後仍可能失效（例如使用者在供應者的網站撤銷），同步時會再以「未授予範圍」回報。</summary>
    Granted,
}

/// <summary>漸進同意的結果種類。</summary>
public enum OAuthConsentOutcome
{
    /// <summary>已授予：帳號的 refresh token 已更新為涵蓋新範圍的那一個，已授予的範圍已保存。</summary>
    Granted,

    /// <summary>使用者取消。沒有改變任何東西。</summary>
    Cancelled,

    /// <summary>等待瀏覽器轉址 10 分鐘後仍沒有完成。沒有改變任何東西。</summary>
    TimedOut,

    /// <summary>登入的帳號與這個帳號不同。沒有改變任何東西。</summary>
    WrongAccount,

    /// <summary>帳號不是 OAuth 帳號、不存在，或供應者不支援這種範圍。沒有改變任何東西。</summary>
    NotSupported,

    /// <summary>
    /// 失敗，原因見 <see cref="OAuthConsentResult.Error"/>：使用者拒絕（<see cref="MailErrorReason.AuthorizationDenied"/>）、
    /// 同意畫面中取消勾選了這個範圍（<see cref="MailErrorReason.ScopeNotGranted"/>）、權杖端點的錯誤、無法連線等。沒有改變任何東西。
    /// </summary>
    Failed,
}

/// <summary>漸進同意的結果。預期中的失敗都以結果表達，不以例外表達。<see cref="ToString"/> 不輸出位址。</summary>
public sealed class OAuthConsentResult
{
    private OAuthConsentResult(OAuthConsentOutcome outcome, MailError? error, string? address)
    {
        Outcome = outcome;
        Error = error;
        Address = address;
    }

    public OAuthConsentOutcome Outcome { get; }

    /// <summary>只在 <see cref="OAuthConsentOutcome.Failed"/> 時有值。</summary>
    public MailError? Error { get; }

    /// <summary>只在 <see cref="OAuthConsentOutcome.WrongAccount"/> 時有值：實際登入的位址，供介面說明。</summary>
    public string? Address { get; }

    public bool Granted => Outcome == OAuthConsentOutcome.Granted;

    public static OAuthConsentResult Success() => new(OAuthConsentOutcome.Granted, null, null);

    public static OAuthConsentResult Of(OAuthConsentOutcome outcome) =>
        outcome is OAuthConsentOutcome.Cancelled or OAuthConsentOutcome.TimedOut or OAuthConsentOutcome.NotSupported
            ? new(outcome, null, null)
            : throw new ArgumentOutOfRangeException(nameof(outcome), "Use the dedicated factory for this outcome.");

    public static OAuthConsentResult WrongAccount(string address)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(address);
        return new(OAuthConsentOutcome.WrongAccount, null, address);
    }

    public static OAuthConsentResult Failed(MailError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new(OAuthConsentOutcome.Failed, error, null);
    }

    public override string ToString() => Error is null ? $"{Outcome}" : $"{Outcome} {Error}";
}

/// <summary>
/// OAuth 帳號的漸進同意：開啟通訊錄或行事曆同步之前，在系統瀏覽器要求那一種授權範圍（加上已授予的範圍），
/// 核對登入的位址與帳號相同，成功時更新帳號的 refresh token 並保存已授予的範圍。取消或拒絕時不改變任何東西。
/// </summary>
public interface IOAuthScopeConsent
{
    /// <summary>帳號對 <paramref name="kind"/> 的狀態（只讀本機的設定，不連線）；帳號不存在時是 <see cref="OAuthScopeStatus.NotApplicable"/>。</summary>
    Task<OAuthScopeStatus> GetStatusAsync(AccountId account, OAuthScopeKind kind, CancellationToken cancellationToken = default);

    /// <summary>
    /// 在系統預設瀏覽器要求 <paramref name="kind"/> 的授權（授權碼流程，與登入相同的 PKCE、state 與本機轉址）。
    /// </summary>
    /// <param name="account">OAuth 帳號。</param>
    /// <param name="kind">要取得的範圍；不能是 <see cref="OAuthScopeKind.Mail"/>（郵件的範圍以重新授權取得）。</param>
    /// <param name="authorizationStarted">授權網址產生、嘗試開啟瀏覽器之後呼叫一次，讓介面顯示等待畫面並提供複製網址。</param>
    /// <param name="cancellationToken">使用者取消；以 <see cref="OAuthConsentOutcome.Cancelled"/> 結束，不擲出例外。</param>
    Task<OAuthConsentResult> RequestAsync(
        AccountId account,
        OAuthScopeKind kind,
        Action<OAuthAuthorizationStarted>? authorizationStarted = null,
        CancellationToken cancellationToken = default);
}
