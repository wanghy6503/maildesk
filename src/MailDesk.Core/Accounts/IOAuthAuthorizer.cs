namespace MailDesk.Core.Accounts;

/// <summary>OAuth 登入的結果種類。</summary>
public enum OAuthSignInOutcome
{
    /// <summary>登入成功：refresh token 已存成新的機密，這次取得的 access token 已放進快取。</summary>
    Succeeded,

    /// <summary>呼叫端取消了登入。沒有建立任何機密。</summary>
    Cancelled,

    /// <summary>等待瀏覽器轉址 10 分鐘後仍沒有完成。沒有建立任何機密。</summary>
    TimedOut,

    /// <summary>重新授權時，登入的帳號與預期的位址不同。沒有建立任何機密。</summary>
    WrongAccount,

    /// <summary>
    /// 失敗，原因見 <see cref="OAuthSignInResult.Error"/>：使用者拒絕授權（<see cref="MailErrorReason.AuthorizationDenied"/>）、
    /// 未授予郵件範圍（<see cref="MailErrorReason.ScopeNotGranted"/>）、授權端點或權杖端點的錯誤、無法連線、
    /// 用戶端密鑰讀不到等。沒有建立任何機密。
    /// </summary>
    Failed,
}

/// <summary>
/// OAuth 登入（新增帳號或重新授權）的結果。預期中的失敗都以結果表達，不以例外表達，取消也一樣。
/// </summary>
/// <remarks>
/// <see cref="ToString"/> 不輸出位址。只有 <see cref="OAuthSignInOutcome.Succeeded"/> 會建立機密，
/// 所以其他結果不需要清理任何東西。
/// </remarks>
public sealed class OAuthSignInResult
{
    private OAuthSignInResult(OAuthSignInOutcome outcome, SecretId? refreshToken, string? address, MailError? error, int rejectedRedirects)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(rejectedRedirects);
        Outcome = outcome;
        RefreshToken = refreshToken;
        Address = address;
        Error = error;
        RejectedRedirects = rejectedRedirects;
    }

    public OAuthSignInOutcome Outcome { get; }

    /// <summary>
    /// 只在成功時有值：新建立的 refresh token 機密。呼叫端負責它的去留：寫入帳號的連線設定，
    /// 或在登入檢查失敗、使用者取消時以 <see cref="ISecretStore.Delete"/> 刪除。
    /// </summary>
    public SecretId? RefreshToken { get; }

    /// <summary>
    /// 登入的帳號位址，取自權杖回應的 id_token。成功與 <see cref="OAuthSignInOutcome.WrongAccount"/> 時有值
    /// （後者是實際登入的位址，供介面說明）。
    /// </summary>
    public string? Address { get; }

    /// <summary>只在 <see cref="OAuthSignInOutcome.Failed"/> 時有值。</summary>
    public MailError? Error { get; }

    /// <summary>
    /// 被拒絕的轉址請求數：路徑正確，但 state 不符或缺少（以 400 回應、不交換權杖、繼續等待）。
    /// 取消或逾時而這個值大於 0，表示瀏覽器帶回的是無法驗證的回應，例如來自另一次登入的舊頁面。
    /// </summary>
    public int RejectedRedirects { get; }

    public bool Succeeded => Outcome == OAuthSignInOutcome.Succeeded;

    public static OAuthSignInResult Success(SecretId refreshToken, string address, int rejectedRedirects = 0)
    {
        if (refreshToken == default)
        {
            throw new ArgumentException("The refresh token reference has not been initialised.", nameof(refreshToken));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(address);
        return new OAuthSignInResult(OAuthSignInOutcome.Succeeded, refreshToken, address, null, rejectedRedirects);
    }

    public static OAuthSignInResult Cancelled(int rejectedRedirects = 0) =>
        new(OAuthSignInOutcome.Cancelled, null, null, null, rejectedRedirects);

    public static OAuthSignInResult TimedOut(int rejectedRedirects = 0) =>
        new(OAuthSignInOutcome.TimedOut, null, null, null, rejectedRedirects);

    /// <param name="address">實際登入的帳號位址。</param>
    /// <param name="rejectedRedirects">被拒絕的轉址請求數。</param>
    public static OAuthSignInResult WrongAccount(string address, int rejectedRedirects = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(address);
        return new OAuthSignInResult(OAuthSignInOutcome.WrongAccount, null, address, null, rejectedRedirects);
    }

    public static OAuthSignInResult Failed(MailError error, int rejectedRedirects = 0)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new OAuthSignInResult(OAuthSignInOutcome.Failed, null, null, error, rejectedRedirects);
    }

    public override string ToString() => Error is null ? $"{Outcome}" : $"{Outcome} {Error}";
}

/// <summary>授權網址已經產生、瀏覽器已嘗試開啟。介面據此顯示等待畫面與複製網址的方式。</summary>
/// <param name="AuthorizationUri">授權網址，一律是供應者描述中的 https 授權端點。</param>
/// <param name="BrowserOpened">系統瀏覽器是否成功開啟；沒有時介面應明確請使用者複製網址自行開啟。</param>
/// <remarks><see cref="ToString"/> 不輸出網址：其中有使用者自己的用戶端識別碼。</remarks>
public sealed record OAuthAuthorizationStarted(Uri AuthorizationUri, bool BrowserOpened)
{
    public override string ToString() => BrowserOpened ? "authorization started in the browser" : "authorization started; the browser did not open";
}

/// <summary>撤銷授權的結果種類。</summary>
public enum OAuthRevocationOutcome
{
    /// <summary>供應者已撤銷 refresh token。</summary>
    Revoked,

    /// <summary>供應者沒有撤銷 refresh token 的端點（Microsoft）；介面說明使用者可以在帳號的安全設定中移除應用程式的權限。</summary>
    NotSupported,

    /// <summary>撤銷失敗，原因見 <see cref="OAuthRevocationResult.Error"/>；失敗已記錄在日誌，移除帳號照常繼續。</summary>
    Failed,
}

/// <summary>撤銷授權的結果。撤銷從不擲出例外：移除帳號不因它停下。</summary>
public sealed class OAuthRevocationResult
{
    private OAuthRevocationResult(OAuthRevocationOutcome outcome, MailError? error)
    {
        Outcome = outcome;
        Error = error;
    }

    public static OAuthRevocationResult Revoked { get; } = new(OAuthRevocationOutcome.Revoked, null);

    public static OAuthRevocationResult NotSupported { get; } = new(OAuthRevocationOutcome.NotSupported, null);

    public OAuthRevocationOutcome Outcome { get; }

    /// <summary>只在 <see cref="OAuthRevocationOutcome.Failed"/> 時有值。</summary>
    public MailError? Error { get; }

    public static OAuthRevocationResult Failed(MailError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new OAuthRevocationResult(OAuthRevocationOutcome.Failed, error);
    }

    public override string ToString() => Error is null ? $"{Outcome}" : $"{Outcome} {Error}";
}

/// <summary>
/// OAuth 授權的取得與撤銷：新增帳號與重新授權時在系統瀏覽器登入，移除帳號時撤銷。
/// 連線時取得 access token 不在這裡，經由 <see cref="IMailCredentialSource"/>。
/// </summary>
public interface IOAuthAuthorizer
{
    /// <summary>
    /// 以 <paramref name="client"/> 在系統預設瀏覽器完成授權碼流程（PKCE 與本機轉址），交換權杖，
    /// 成功時把 refresh token 存成新的機密並把 access token 放進快取。
    /// </summary>
    /// <param name="client">
    /// 要使用的用戶端：新增帳號時是為帳號複製的一份（<see cref="IOAuthClientRegistry.CopyForAccountAsync"/>），
    /// 重新授權時是帳號連線設定中的那一份；refresh token 綁定這個用戶端。
    /// </param>
    /// <param name="expectedAddress">
    /// 重新授權時帳號的位址：登入的位址不相符（不分大小寫）時以 <see cref="OAuthSignInOutcome.WrongAccount"/> 結束，不建立任何機密。
    /// 新增帳號時為 <see langword="null"/>。
    /// </param>
    /// <param name="authorizationStarted">
    /// 授權網址產生、嘗試開啟瀏覽器之後在呼叫端的執行緒上呼叫一次，讓介面顯示等待畫面並提供複製網址。
    /// </param>
    /// <param name="cancellationToken">使用者取消；取消以 <see cref="OAuthSignInOutcome.Cancelled"/> 結束，不擲出例外。</param>
    /// <returns>
    /// 結果。成功時呼叫端擁有新建立的機密：做登入檢查，失敗或取消時刪除它；重新授權通過檢查後，
    /// 以它的值取代原本的 refresh token 機密、刪除它，並呼叫 <see cref="ForgetAccessToken"/> 丟掉原本那個機密的快取。
    /// </returns>
    /// <exception cref="IOException">無法寫入新的機密（磁碟錯誤）；這時沒有建立任何機密。</exception>
    Task<OAuthSignInResult> SignInAsync(
        OAuthClientRegistration client,
        string? expectedAddress = null,
        Action<OAuthAuthorizationStarted>? authorizationStarted = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 移除帳號時撤銷 refresh token：供應者有撤銷端點時（Google）以它呼叫；沒有時回報不支援。
    /// 不論結果都丟掉這個 refresh token 的 access token 快取。失敗只記錄並回報，不擲出例外。
    /// </summary>
    /// <param name="client">帳號連線設定中的用戶端。</param>
    /// <param name="refreshToken">帳號的 refresh token 機密；撤銷不刪除它，刪除是移除帳號的下一步。</param>
    /// <param name="cancellationToken">取消時擲出 <see cref="OperationCanceledException"/>。</param>
    Task<OAuthRevocationResult> RevokeAsync(OAuthClientRegistration client, SecretId refreshToken, CancellationToken cancellationToken = default);

    /// <summary>
    /// 丟掉以 <paramref name="refreshToken"/> 為鍵快取的 access token。在 refresh token 機密的內容被外部取代
    /// （重新授權）或刪除（移除帳號）之後呼叫，下一次取得時重新刷新。
    /// </summary>
    void ForgetAccessToken(SecretId refreshToken);
}
