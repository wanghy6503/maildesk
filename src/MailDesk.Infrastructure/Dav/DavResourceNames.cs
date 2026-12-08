using System.Security.Cryptography;

namespace MailDesk.Infrastructure.Dav;

/// <summary>新資源的名稱：以密碼學等級的亂數產生的 UUID 加上服務的副檔名，不取自內容（例如 <c>UID</c>）。</summary>
public static class DavResourceNames
{
    /// <summary>例如 <c>0b5e3c1a-7f2d-4c8e-9a61-3d2f8b7e4c10.vcf</c>。</summary>
    public static string Create(DavServiceKind kind)
    {
        Span<byte> bytes = stackalloc byte[16];
        RandomNumberGenerator.Fill(bytes);

        // 第 4 版（亂數）UUID：版本與變體的位元依規定設定
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x40);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true).ToString("D") + DavServiceProfile.For(kind).Extension;
    }
}
