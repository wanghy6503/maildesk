using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MailDesk.Core.Accounts;

namespace MailDesk.Infrastructure.Protocols;

/// <summary>
/// 一次 TLS 交握的憑證驗證。作業系統驗證通過就接受；失敗時只有伺服器憑證（leaf，DER 編碼）的 SHA-256
/// 精確等於使用者放行的指紋才接受，否則記下憑證資訊，讓連線以「憑證不受信任」失敗並交給使用者檢視。
/// 沒有忽略驗證錯誤的選項。
/// </summary>
internal sealed class CertificateCheck(string? pinnedCertificate)
{
    /// <summary>被拒絕的憑證；交握失敗而這裡有值時，失敗的原因就是憑證不受信任。</summary>
    public ServerCertificateInfo? Rejected { get; private set; }

    public bool Validate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None)
        {
            return true;
        }

        if (certificate is null)
        {
            Rejected = new ServerCertificateInfo(string.Empty, string.Empty, default, default, string.Empty, CertificateProblems.Missing);
            return false;
        }

        string fingerprint = Fingerprint(certificate);
        if (pinnedCertificate is not null && string.Equals(fingerprint, pinnedCertificate, StringComparison.Ordinal))
        {
            return true;
        }

        Rejected = Describe(certificate, fingerprint, errors);
        return false;
    }

    /// <summary>憑證以 DER 編碼的 SHA-256，64 個小寫十六進位字元。</summary>
    public static string Fingerprint(X509Certificate certificate) =>
        Convert.ToHexStringLower(certificate.GetCertHash(HashAlgorithmName.SHA256));

    private static ServerCertificateInfo Describe(X509Certificate certificate, string fingerprint, SslPolicyErrors errors)
    {
        CertificateProblems problems = CertificateProblems.None;
        if ((errors & SslPolicyErrors.RemoteCertificateNameMismatch) != 0)
        {
            problems |= CertificateProblems.NameMismatch;
        }

        if ((errors & SslPolicyErrors.RemoteCertificateChainErrors) != 0)
        {
            problems |= CertificateProblems.ChainInvalid;
        }

        if ((errors & SslPolicyErrors.RemoteCertificateNotAvailable) != 0)
        {
            problems |= CertificateProblems.Missing;
        }

        // 交握回呼拿到的可能只是基底型別，有效期間要從完整的憑證物件讀取
        using X509Certificate2 full = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
        return new ServerCertificateInfo(
            full.Subject,
            full.Issuer,
            new DateTimeOffset(full.NotBefore.ToUniversalTime(), TimeSpan.Zero),
            new DateTimeOffset(full.NotAfter.ToUniversalTime(), TimeSpan.Zero),
            fingerprint,
            problems);
    }
}
