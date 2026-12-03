using System.Text.Json.Serialization;

namespace MailDesk.Core.Accounts;

/// <summary>帳號的兩個伺服器。</summary>
public enum MailService
{
    /// <summary>收信（IMAP）。</summary>
    Incoming,

    /// <summary>寄信（SMTP）。</summary>
    Outgoing,
}

/// <summary>向伺服器證明身分所用的憑證：<see cref="PasswordCredential"/> 或 <see cref="AccessTokenCredential"/>。</summary>
/// <remarks>任何憑證的 <see cref="object.ToString"/> 都不含機密。</remarks>
public abstract class MailCredential
{
    private protected MailCredential(string userName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        UserName = userName;
    }

    /// <summary>登入的使用者名稱。</summary>
    public string UserName { get; }
}

/// <summary>以密碼登入。</summary>
public sealed class PasswordCredential : MailCredential
{
    public PasswordCredential(string userName, string password)
        : base(userName)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        Password = password;
    }

    /// <summary>密碼的明文。只交給連線的驗證，不寫入日誌、例外訊息或任何檔案。</summary>
    [JsonIgnore]
    public string Password { get; }

    public override string ToString() => nameof(PasswordCredential);
}

/// <summary>以 OAuth 的 access token 登入（XOAUTH2）。</summary>
public sealed class AccessTokenCredential : MailCredential
{
    public AccessTokenCredential(string userName, string accessToken, DateTimeOffset expiresAt)
        : base(userName)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);
        AccessToken = accessToken;
        ExpiresAt = expiresAt;
    }

    /// <summary>access token。只交給連線的驗證，不寫入日誌、例外訊息或任何檔案。</summary>
    [JsonIgnore]
    public string AccessToken { get; }

    public DateTimeOffset ExpiresAt { get; }

    public override string ToString() => nameof(AccessTokenCredential);
}

/// <summary>
/// 連線時取得憑證：密碼由機密儲存讀取；OAuth 回傳記憶體中快取的 access token，快取沒有或即將到期時先以 refresh token 刷新。
/// 尚未建立帳號的設定（新增帳號時的登入檢查）也可以使用，所以以設定而不是帳號識別。
/// </summary>
public interface IMailCredentialSource
{
    /// <summary>取得連線到 <paramref name="settings"/> 的 <paramref name="service"/> 所需的憑證。</summary>
    /// <exception cref="MailErrorException">
    /// 無法取得：機密不存在或無法解密、授權失效、OAuth 用戶端無效、權杖端點無法連線或拒絕等，原因見例外的 <see cref="MailErrorException.Error"/>。
    /// </exception>
    ValueTask<MailCredential> GetAsync(AccountConnectionSettings settings, MailService service, CancellationToken cancellationToken = default);

    /// <summary>
    /// 伺服器拒絕了 <paramref name="rejected"/>。OAuth 只在快取中仍是這個 access token 時丟棄它，下一次 <see cref="GetAsync"/> 重新刷新，
    /// 不會丟掉其他連線剛刷新的權杖；密碼不做任何事。
    /// </summary>
    void Reject(AccountConnectionSettings settings, MailService service, MailCredential rejected);
}
