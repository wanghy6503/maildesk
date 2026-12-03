namespace MailDesk.Core.Accounts;

/// <summary>錯誤的類別。類別決定重試的方式與帳號的狀態。</summary>
public enum MailErrorCategory
{
    /// <summary>驗證：憑證被拒、授權失效、機密無法使用、用戶端登錄無效、伺服器的憑證不受信任。</summary>
    Authentication,

    /// <summary>網路：無法連線、連線中斷、逾時。退避後重試。</summary>
    Network,

    /// <summary>政策：供應者或組織不允許，例如未啟用 IMAP、存取被阻擋、需要應用程式密碼、未授予範圍。不自動重試。</summary>
    Policy,

    /// <summary>伺服器：暫時無法服務、連線數上限、伺服器內部錯誤。</summary>
    Server,

    /// <summary>協定：無法解讀的回應，或伺服器以語法錯誤拒絕命令。</summary>
    Protocol,

    /// <summary>資料：資料夾或郵件不存在、內容無法解析；只影響該資料夾或郵件。</summary>
    Data,
}

/// <summary>錯誤的原因。每個原因屬於一個類別（<see cref="MailError.Category"/>）。</summary>
public enum MailErrorReason
{
    /// <summary>伺服器拒絕了密碼或 access token。</summary>
    CredentialRejected,

    /// <summary>授權已失效：refresh token 被撤銷或過期、需要使用者重新同意。</summary>
    AuthorizationRevoked,

    /// <summary>機密存在但無法解密（換了 Windows 使用者或電腦、檔案損毀）。</summary>
    SecretUndecryptable,

    /// <summary>設定參照的機密不存在。</summary>
    SecretMissing,

    /// <summary>OAuth 用戶端無效：識別碼或密鑰錯誤、用戶端被停用。</summary>
    ClientRegistrationInvalid,

    /// <summary>伺服器的憑證不受信任，而且不是使用者放行的憑證。</summary>
    CertificateUntrusted,

    /// <summary>無法建立連線：名稱解析失敗、連線被拒、沒有網路。</summary>
    Unreachable,

    /// <summary>連線在命令進行中或閒置時中斷，包含伺服器以 BYE 結束連線。</summary>
    ConnectionLost,

    /// <summary>逾時，或連線停滯而被看門狗中斷。</summary>
    TimedOut,

    /// <summary>帳號沒有啟用這個協定，例如 Gmail 未啟用 IMAP、組織停用了 IMAP 或 SMTP 驗證。</summary>
    ProtocolDisabled,

    /// <summary>供應者或系統管理員阻擋存取，例如條件式存取。</summary>
    AccessBlocked,

    /// <summary>使用者在登入或同意畫面拒絕授權。</summary>
    AuthorizationDenied,

    /// <summary>供應者要求使用應用程式密碼。</summary>
    AppPasswordRequired,

    /// <summary>授權沒有包含郵件所需的範圍。</summary>
    ScopeNotGranted,

    /// <summary>伺服器暫時無法服務。</summary>
    ServerUnavailable,

    /// <summary>伺服器拒絕更多的連線。</summary>
    TooManyConnections,

    /// <summary>伺服器回報內部錯誤。</summary>
    ServerFailure,

    /// <summary>伺服器的回應無法解讀。</summary>
    UnexpectedResponse,

    /// <summary>伺服器以語法錯誤拒絕命令。</summary>
    CommandRejected,

    /// <summary>資料夾在伺服器上已不存在。</summary>
    FolderMissing,

    /// <summary>郵件在伺服器上已不存在。</summary>
    MessageMissing,

    /// <summary>郵件的內容無法解析。</summary>
    ContentInvalid,
}

/// <summary>伺服器憑證的資訊，供使用者檢視後決定是否放行。</summary>
/// <param name="Subject">主體。</param>
/// <param name="Issuer">簽發者。</param>
/// <param name="NotBefore">有效期間的開始。</param>
/// <param name="NotAfter">有效期間的結束。</param>
/// <param name="Sha256">憑證（leaf，DER 編碼）的 SHA-256，64 個小寫十六進位字元；放行時保存這個值。</param>
/// <param name="Problems">作業系統驗證時發現的問題。</param>
public sealed record ServerCertificateInfo(
    string Subject,
    string Issuer,
    DateTimeOffset NotBefore,
    DateTimeOffset NotAfter,
    string Sha256,
    CertificateProblems Problems);

/// <summary>憑證驗證發現的問題。</summary>
[Flags]
public enum CertificateProblems
{
    None = 0,

    /// <summary>憑證的名稱與連線的主機不符。</summary>
    NameMismatch = 1,

    /// <summary>無法建立到受信任根憑證的鏈，或鏈中有憑證過期、被撤銷、用途不符。</summary>
    ChainInvalid = 2,

    /// <summary>伺服器沒有提供憑證。</summary>
    Missing = 4,
}

/// <summary>一個分類過的錯誤。</summary>
/// <param name="Reason">原因；類別由原因決定。</param>
/// <param name="Diagnostic">
/// 供日誌與診斷使用的代碼，例如 IMAP 的回應碼、OAuth 的 <c>error</c> 或 Microsoft 的錯誤代碼；
/// 不得含有位址、郵件內容、權杖或其他機密。
/// </param>
public sealed record MailError(MailErrorReason Reason, string? Diagnostic = null)
{
    /// <summary>伺服器的憑證；只有 <see cref="MailErrorReason.CertificateUntrusted"/> 有。</summary>
    public ServerCertificateInfo? Certificate { get; init; }

    public MailErrorCategory Category => Reason switch
    {
        MailErrorReason.CredentialRejected
            or MailErrorReason.AuthorizationRevoked
            or MailErrorReason.SecretUndecryptable
            or MailErrorReason.SecretMissing
            or MailErrorReason.ClientRegistrationInvalid
            or MailErrorReason.CertificateUntrusted => MailErrorCategory.Authentication,
        MailErrorReason.Unreachable
            or MailErrorReason.ConnectionLost
            or MailErrorReason.TimedOut => MailErrorCategory.Network,
        MailErrorReason.ProtocolDisabled
            or MailErrorReason.AccessBlocked
            or MailErrorReason.AuthorizationDenied
            or MailErrorReason.AppPasswordRequired
            or MailErrorReason.ScopeNotGranted => MailErrorCategory.Policy,
        MailErrorReason.ServerUnavailable
            or MailErrorReason.TooManyConnections
            or MailErrorReason.ServerFailure => MailErrorCategory.Server,
        MailErrorReason.UnexpectedResponse
            or MailErrorReason.CommandRejected => MailErrorCategory.Protocol,
        MailErrorReason.FolderMissing
            or MailErrorReason.MessageMissing
            or MailErrorReason.ContentInvalid => MailErrorCategory.Data,
        _ => throw new InvalidOperationException("The error reason is not a defined value."),
    };

    public override string ToString() => Diagnostic is null ? $"{Category}/{Reason}" : $"{Category}/{Reason} ({Diagnostic})";
}

/// <summary>
/// 攜帶 <see cref="MailError"/> 的例外：連線、OAuth 與憑證的取得把協定與授權的失敗轉成它，
/// 同步執行者與帳號的用例依它決定重試與帳號狀態，不解析例外的訊息文字。
/// </summary>
public sealed class MailErrorException : Exception
{
    public MailErrorException(MailError error, Exception? innerException = null)
        : base((error ?? throw new ArgumentNullException(nameof(error))).ToString(), innerException)
    {
        Error = error;
    }

    public MailError Error { get; }
}
