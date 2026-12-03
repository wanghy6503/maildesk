using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MailDesk.ProtocolTesting.Tls;

/// <summary>測試用的自簽伺服器憑證。作業系統不信任它們，所以用戶端的憑證驗證一定失敗，正好用來演練憑證的放行。</summary>
public static class TestCertificates
{
    /// <summary>
    /// 建立一張自簽的伺服器憑證，主體別名可以是 DNS 名稱或 IP 位址。私鑰經過 PFX 重新匯入，
    /// 因為 Windows 的 TLS 實作無法以只存在記憶體中的金鑰擔任伺服器；釋放憑證時一併刪除匯入的金鑰。
    /// </summary>
    /// <param name="commonName">主體的 CN。</param>
    /// <param name="subjectAlternativeNames">主體別名；IP 位址以文字表示，例如 <c>127.0.0.1</c>。</param>
    public static X509Certificate2 CreateSelfSigned(string commonName, params string[] subjectAlternativeNames)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commonName);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={commonName}", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        foreach (string name in subjectAlternativeNames)
        {
            if (IPAddress.TryParse(name, out IPAddress? address))
            {
                names.AddIpAddress(address);
            }
            else
            {
                names.AddDnsName(name);
            }
        }

        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using X509Certificate2 created = request.CreateSelfSigned(now.AddDays(-1), now.AddDays(30));
        return X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null);
    }

    /// <summary>憑證以 DER 編碼的 SHA-256，64 個小寫十六進位字元：放行憑證保存的形式。</summary>
    public static string Sha256(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return Convert.ToHexStringLower(SHA256.HashData(certificate.RawData));
    }
}
