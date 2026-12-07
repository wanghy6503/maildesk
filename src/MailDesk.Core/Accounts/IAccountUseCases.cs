using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;

namespace MailDesk.Core.Accounts;

/// <summary>
/// 帳號的用例：新增（含重新連線）、停用與啟用、移除、重新授權與放行憑證。介面在使用者的動作之後呼叫它們；
/// 它們寫入帳號與機密，並以 <see cref="IMailSyncService"/> 讓同步跟上。所有方法都可以從任何執行緒呼叫。
/// </summary>
/// <remarks>
/// 機密只在有了新的有效值之後才取代，無法解密的機密只有重新授權會覆寫；任何失敗都不留下無主的新機密。
/// </remarks>
public interface IAccountUseCases
{
    /// <summary>
    /// 以密碼新增帳號：先把密碼存成機密，再做登入檢查；成功後在一個交易中建立帳號並寫入連線設定，然後啟動同步。
    /// 相同位址（不分大小寫）、相同收信主機的帳號已經存在時改為重新連線：以新的設定與機密取代它的，再刪除舊的機密；
    /// 請求沒有放行憑證而主機與連接埠沒變時，沿用既有帳號放行的憑證。檢查失敗或取消時刪除剛建立的機密。
    /// </summary>
    /// <param name="request">伺服器與顯示名稱。</param>
    /// <param name="password">使用者輸入的密碼；收信與寄信共用。</param>
    /// <param name="cancellationToken">使用者取消：寫入開始之前有效，結果是 <see cref="AccountSetupOutcome.Cancelled"/>。</param>
    /// <exception cref="ArgumentException">伺服器的驗證方式不是密碼、密碼是空的，或伺服器的值不合法。</exception>
    Task<AccountSetupResult> AddPasswordAccountAsync(PasswordAccountRequest request, string password, CancellationToken cancellationToken = default);

    /// <summary>
    /// 以 OAuth 新增帳號：為帳號複製一份登錄的 OAuth 用戶端，在系統瀏覽器登入，以登入的位址帶入伺服器，做登入檢查；
    /// 之後與 <see cref="AddPasswordAccountAsync"/> 相同（含重新連線）。失敗或取消時刪除 refresh token 與複製的用戶端密鑰。
    /// </summary>
    /// <param name="request">供應者與顯示名稱。</param>
    /// <param name="authorizationStarted">授權網址產生、瀏覽器嘗試開啟之後呼叫一次，讓介面顯示等待畫面並提供複製網址。</param>
    /// <param name="cancellationToken">使用者取消：寫入開始之前有效。</param>
    /// <exception cref="ArgumentException">供應者不以 OAuth 驗證。</exception>
    Task<AccountSetupResult> AddOAuthAccountAsync(
        OAuthAccountRequest request,
        Action<OAuthAuthorizationStarted>? authorizationStarted = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 停用或啟用帳號：寫入是否啟用，再停止（<see cref="AccountStopReason.Disabled"/>，完成時已沒有任何連線）或啟動同步。
    /// 郵件、設定與機密都保留。
    /// </summary>
    /// <returns>沒有這個帳號時為 <see langword="false"/>，不做任何事。</returns>
    Task<bool> SetEnabledAsync(AccountId account, bool enabled, CancellationToken cancellationToken = default);

    /// <summary>
    /// 移除帳號：停止同步（完成時已沒有連線、已排入的寫入已完成）→ 撤銷 OAuth 授權（失敗不阻止移除）→ 取得設定參照的機密
    /// → 在一個交易中刪除帳號與它的所有資料（郵件、集合、檢查點、收件者歷史）→ 刪除不再被參照的內容檔案 → 刪除取得的機密。
    /// 其他帳號的資料、設定、機密與 OAuth 用戶端登錄都不受影響。開始之後不能取消。
    /// 還原後的暫停期間不撤銷授權（不連線），其餘步驟照常。
    /// </summary>
    Task<AccountRemovalResult> RemoveAccountAsync(AccountId account);

    /// <summary>
    /// 以使用者重新輸入的密碼重新授權：以新的密碼做登入檢查，通過後以它取代帳號原本的密碼機密（即使原本的無法解密），
    /// 再通知同步重新讀取設定並重新連線。檢查失敗時原本的機密不變。
    /// </summary>
    /// <exception cref="ArgumentException">密碼是空的。</exception>
    Task<ReauthorizationResult> ReauthorizeWithPasswordAsync(AccountId account, string password, CancellationToken cancellationToken = default);

    /// <summary>
    /// 以 OAuth 重新授權：以帳號自己的用戶端在系統瀏覽器登入，登入的位址必須等於帳號的位址（不分大小寫，否則不寫入任何東西）；
    /// 以新的 refresh token 做登入檢查，通過後以它的值取代原本的 refresh token 機密（即使原本的無法解密），刪除新的機密並丟掉舊的
    /// access token 快取，再通知同步重新讀取設定並重新連線。
    /// </summary>
    Task<ReauthorizationResult> ReauthorizeWithOAuthAsync(
        AccountId account,
        Action<OAuthAuthorizationStarted>? authorizationStarted = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 放行使用者檢視過的伺服器憑證：以寫入指紋的設定重新檢查，伺服器出示的正是這個憑證時把指紋寫入該伺服器的設定，
    /// 並通知同步重新讀取設定並重新連線（帳號因此離開需要處理）。
    /// </summary>
    /// <param name="account">帳號。</param>
    /// <param name="service">憑證屬於收信或寄信伺服器。</param>
    /// <param name="sha256">使用者檢視的 <see cref="ServerCertificateInfo.Sha256"/>。</param>
    /// <param name="cancellationToken">取消檢查；寫入之前有效。</param>
    /// <exception cref="ArgumentException"><paramref name="sha256"/> 不是 64 個小寫十六進位字元。</exception>
    Task<CertificateTrustResult> TrustCertificateAsync(AccountId account, MailService service, string sha256, CancellationToken cancellationToken = default);

    /// <summary>
    /// 改變有伺服器的帳號的顯示名稱：前後的空白修剪掉，空字串表示沒有名稱（介面改以位址顯示）。帳號身分的寄件者名稱不變。
    /// 資料夾窗格等讀取帳號的介面經由帳號目錄的變更通知更新。本機封存的名稱經由本機封存的改名。
    /// </summary>
    /// <returns>沒有這個帳號或它是本機封存時為 <see langword="false"/>，不做任何事。</returns>
    Task<bool> RenameAsync(AccountId account, string displayName, CancellationToken cancellationToken = default);

    /// <summary>改變帳號（含本機封存）的識別色。</summary>
    /// <param name="account">帳號。</param>
    /// <param name="identityColor">識別色的索引，1 到 8。</param>
    /// <param name="cancellationToken">寫入開始之前有效。</param>
    /// <returns>沒有這個帳號時為 <see langword="false"/>。</returns>
    /// <exception cref="ArgumentOutOfRangeException">顏色不在 1 到 8 之間。</exception>
    Task<bool> SetIdentityColorAsync(AccountId account, int identityColor, CancellationToken cancellationToken = default);

    /// <summary>
    /// 重新排列帳號（資料夾窗格、帳號清單與其他依帳號順序的地方）：<paramref name="order"/> 中的帳號依序排在最前面，
    /// 其餘帳號依原本的順序接在後面；不存在或重複的帳號略過。
    /// </summary>
    Task ReorderAsync(IReadOnlyList<AccountId> order, CancellationToken cancellationToken = default);
}
