namespace MailDesk.Core.Accounts;

/// <summary>一個伺服器的登入檢查結果。</summary>
/// <param name="Service">收信或寄信。</param>
/// <param name="Error">失敗的原因；成功時為 <see langword="null"/>。</param>
public sealed record ServerSignInCheck(MailService Service, MailError? Error)
{
    public bool Succeeded => Error is null;

    /// <summary>
    /// 伺服器的憑證不受信任時，供使用者檢視後放行的憑證資訊；其他情形為 <see langword="null"/>。
    /// 放行時把它的 <see cref="ServerCertificateInfo.Sha256"/> 寫入這個伺服器的設定，再重新檢查。
    /// </summary>
    public ServerCertificateInfo? UntrustedCertificate =>
        Error is { Reason: MailErrorReason.CertificateUntrusted } error ? error.Certificate : null;

    public override string ToString() => Error is null ? $"{Service} succeeded" : $"{Service} failed {Error}";
}

/// <summary>登入檢查的結果：收信與寄信分別回報。</summary>
/// <param name="Incoming">收信伺服器。</param>
/// <param name="Outgoing">寄信伺服器。</param>
public sealed record SignInCheckResult(ServerSignInCheck Incoming, ServerSignInCheck Outgoing)
{
    /// <summary>兩個伺服器都可以登入。</summary>
    public bool Succeeded => Incoming.Succeeded && Outgoing.Succeeded;

    /// <summary>指定伺服器的結果。</summary>
    public ServerSignInCheck For(MailService service) => service switch
    {
        MailService.Incoming => Incoming,
        MailService.Outgoing => Outgoing,
        _ => throw new ArgumentOutOfRangeException(nameof(service), service, "The mail service is not a defined value."),
    };

    public override string ToString() => $"{Incoming}; {Outgoing}";
}

/// <summary>
/// 登入檢查：只確認可以登入，不寄送任何郵件。
/// 收信——連線、TLS 驗證、驗證、列出資料夾並確認有收件匣（使用標籤的帳號另確認有所有郵件），然後登出；
/// 寄信——連線、TLS 驗證、EHLO、驗證，然後結束連線，不送出 MAIL、RCPT、DATA。每個步驟的逾時 30 秒。
/// </summary>
public interface ISignInCheck
{
    /// <summary>以 <paramref name="settings"/> 檢查收信與寄信伺服器；兩者同時進行、分別回報。</summary>
    /// <param name="settings">要檢查的連線設定；憑證經由機密儲存或 OAuth 取得，所以參照的機密必須已經存在。</param>
    /// <param name="cancellationToken">使用者取消。</param>
    /// <returns>
    /// 每個伺服器的結果。預期中的失敗（無法連線、逾時、憑證不受信任、密碼被拒、找不到收件匣等）都以結果表達：
    /// 錯誤附有類別與原因，憑證不受信任時附有憑證資訊。找不到收件匣或所有郵件時原因是 <see cref="MailErrorReason.FolderMissing"/>。
    /// </returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> 被取消。</exception>
    Task<SignInCheckResult> CheckAsync(AccountConnectionSettings settings, CancellationToken cancellationToken = default);
}
