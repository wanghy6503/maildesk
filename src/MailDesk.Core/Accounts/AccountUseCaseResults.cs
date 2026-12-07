using MailDesk.Core.Accounts.Providers;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Accounts;

/// <summary>以密碼新增帳號的請求。</summary>
/// <param name="Servers">
/// 收信與寄信伺服器：<see cref="Providers.ProviderAutofill"/> 的建議值加上使用者的修改。兩個伺服器的驗證方式都必須是密碼。
/// 位址取自 <see cref="ConnectionSuggestion.Address"/>，供應者種類取自 <see cref="ConnectionSuggestion.Provider"/>。
/// </param>
/// <param name="DisplayName">帳號的顯示名稱；可以是空字串。</param>
public sealed record PasswordAccountRequest(ConnectionSuggestion Servers, string DisplayName)
{
    /// <summary>使用者在先前的登入檢查中檢視後放行的收信伺服器憑證指紋；沒有時為 <see langword="null"/>。</summary>
    public string? IncomingPinnedCertificate { get; init; }

    /// <summary>使用者放行的寄信伺服器憑證指紋；沒有時為 <see langword="null"/>。</summary>
    public string? OutgoingPinnedCertificate { get; init; }

    /// <summary>
    /// 重新設定這個既有的帳號：不依位址與收信主機尋找相同的帳號，而是以新的設定與機密取代它的（即使它原本的設定無法使用、
    /// 或使用者改了主機），結果是 <see cref="AccountSetupOutcome.Reconnected"/>。位址必須與帳號的位址相同（不分大小寫），
    /// 否則擲出 <see cref="ArgumentException"/>；帳號在寫入之前被移除時擲出 <see cref="InvalidOperationException"/>。
    /// 顯示名稱不改變。<see langword="null"/> 時是一般的新增。
    /// </summary>
    public AccountId? ReplacesAccount { get; init; }
}

/// <summary>以 OAuth 新增帳號的請求。位址取自登入的結果，伺服器依 <see cref="Provider"/> 的描述與該位址帶入。</summary>
/// <param name="Provider">供應者的描述；必須以 OAuth 驗證（<see cref="MailProviderDescriptor.OAuthProvider"/> 不是 <see langword="null"/>）。</param>
/// <param name="DisplayName">帳號的顯示名稱；可以是空字串。</param>
public sealed record OAuthAccountRequest(MailProviderDescriptor Provider, string DisplayName)
{
    /// <summary>使用者放行的收信伺服器憑證指紋；沒有時為 <see langword="null"/>。</summary>
    public string? IncomingPinnedCertificate { get; init; }

    /// <summary>使用者放行的寄信伺服器憑證指紋；沒有時為 <see langword="null"/>。</summary>
    public string? OutgoingPinnedCertificate { get; init; }

    /// <summary>
    /// 重新設定這個既有的帳號：登入時要求登入的位址等於帳號的位址（不相符時結果是 <see cref="AccountSetupOutcome.OAuthSignInFailed"/>，
    /// 登入結果是 <see cref="OAuthSignInOutcome.WrongAccount"/>，沒有寫入任何東西），之後以新的用戶端複本、設定與機密取代帳號的，
    /// 結果是 <see cref="AccountSetupOutcome.Reconnected"/>。顯示名稱不改變。<see langword="null"/> 時是一般的新增。
    /// </summary>
    public AccountId? ReplacesAccount { get; init; }
}

/// <summary>新增帳號的結果種類。</summary>
public enum AccountSetupOutcome
{
    /// <summary>建立了新的帳號，並已啟動它的同步。</summary>
    Added,

    /// <summary>相同位址、相同收信主機的帳號已經存在：以新的設定與機密取代它的（重新連線），舊的機密已刪除。</summary>
    Reconnected,

    /// <summary>登入檢查失敗，見 <see cref="AccountSetupResult.Check"/>；剛建立的機密已刪除，沒有寫入任何東西。</summary>
    SignInCheckFailed,

    /// <summary>OAuth 登入沒有成功（取消、逾時、拒絕等），見 <see cref="AccountSetupResult.OAuthSignIn"/>；沒有寫入任何東西。</summary>
    OAuthSignInFailed,

    /// <summary>
    /// 無法取得供應者的 OAuth 用戶端：沒有匯入（<see cref="AccountSetupResult.Error"/> 為 <see langword="null"/>），
    /// 或登錄的密鑰不存在、無法解密（錯誤說明原因）；使用者要匯入用戶端。沒有寫入任何東西。
    /// </summary>
    OAuthClientUnavailable,

    /// <summary>使用者在登入檢查或寫入之前取消；剛建立的機密已刪除，沒有寫入任何東西。</summary>
    Cancelled,
}

/// <summary>新增帳號的結果。</summary>
/// <param name="Outcome">結果種類。</param>
/// <remarks><see cref="object.ToString"/> 不含位址與機密。</remarks>
public sealed record AccountSetupResult(AccountSetupOutcome Outcome)
{
    /// <summary>新增或重新連線的帳號；其他結果為 <see langword="null"/>。</summary>
    public AccountId? Account { get; init; }

    /// <summary>登入檢查的結果；沒有做到登入檢查時為 <see langword="null"/>。</summary>
    public SignInCheckResult? Check { get; init; }

    /// <summary>OAuth 登入的結果；以密碼新增時為 <see langword="null"/>。</summary>
    public OAuthSignInResult? OAuthSignIn { get; init; }

    /// <summary><see cref="AccountSetupOutcome.OAuthClientUnavailable"/> 時登錄的密鑰無法使用的原因。</summary>
    public MailError? Error { get; init; }

    public bool Succeeded => Outcome is AccountSetupOutcome.Added or AccountSetupOutcome.Reconnected;
}

/// <summary>重新授權的結果種類。</summary>
public enum ReauthorizationOutcome
{
    /// <summary>新的密碼或 refresh token 已取代原本的機密，帳號離開需要重新授權並重新連線。</summary>
    Reauthorized,

    /// <summary>以新的密碼或權杖做的登入檢查失敗，見 <see cref="ReauthorizationResult.Check"/>；原本的機密不變。</summary>
    SignInCheckFailed,

    /// <summary>
    /// OAuth 登入沒有成功，見 <see cref="ReauthorizationResult.OAuthSignIn"/>；登入的是另一個帳號時是
    /// <see cref="OAuthSignInOutcome.WrongAccount"/>。沒有寫入任何東西。
    /// </summary>
    OAuthSignInFailed,

    /// <summary>
    /// 帳號的連線設定無法使用（需要重新設定），或它的驗證方式不是這種重新授權（例如以密碼重新授權 OAuth 帳號）。沒有寫入任何東西。
    /// </summary>
    NotApplicable,

    /// <summary>沒有這個帳號。</summary>
    AccountNotFound,

    /// <summary>使用者在取代機密之前取消；原本的機密不變。</summary>
    Cancelled,
}

/// <summary>重新授權的結果。</summary>
/// <param name="Outcome">結果種類。</param>
public sealed record ReauthorizationResult(ReauthorizationOutcome Outcome)
{
    /// <summary>登入檢查的結果；沒有做到登入檢查時為 <see langword="null"/>。</summary>
    public SignInCheckResult? Check { get; init; }

    /// <summary>OAuth 登入的結果；以密碼重新授權時為 <see langword="null"/>。</summary>
    public OAuthSignInResult? OAuthSignIn { get; init; }

    public bool Succeeded => Outcome == ReauthorizationOutcome.Reauthorized;
}

/// <summary>放行憑證的結果種類。</summary>
public enum CertificateTrustOutcome
{
    /// <summary>
    /// 指紋已寫入伺服器的設定，重新檢查時憑證被接受，並已通知同步重新連線。重新檢查可能因為其他原因失敗（見
    /// <see cref="CertificateTrustResult.Check"/>），那些問題由帳號狀態回報。
    /// </summary>
    Trusted,

    /// <summary>重新檢查時伺服器出示的不是這個憑證（例如憑證剛換過）；沒有寫入任何東西，新的憑證資訊在檢查結果中。</summary>
    NotAccepted,

    /// <summary>帳號的連線設定無法使用，或這個伺服器不加密（沒有憑證可以放行）。沒有寫入任何東西。</summary>
    NotApplicable,

    /// <summary>沒有這個帳號。</summary>
    AccountNotFound,
}

/// <summary>放行憑證的結果。</summary>
/// <param name="Outcome">結果種類。</param>
public sealed record CertificateTrustResult(CertificateTrustOutcome Outcome)
{
    /// <summary>放行後重新檢查的結果；沒有做到檢查時為 <see langword="null"/>。</summary>
    public SignInCheckResult? Check { get; init; }
}

/// <summary>移除帳號的結果。</summary>
/// <param name="Removed">帳號已移除；沒有這個帳號時為 <see langword="false"/>。</param>
public sealed record AccountRemovalResult(bool Removed)
{
    /// <summary>
    /// 撤銷授權的結果；不是 OAuth 帳號或設定無法使用時為 <see langword="null"/>。
    /// <see cref="OAuthRevocationOutcome.NotSupported"/>（Microsoft）時介面說明使用者可以在帳號的安全設定中移除應用程式的權限；
    /// 撤銷失敗不阻止移除。
    /// </summary>
    public OAuthRevocationResult? Revocation { get; init; }
}
