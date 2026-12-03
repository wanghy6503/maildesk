namespace MailDesk.Infrastructure.Reading;

/// <summary>
/// 依內容的開頭判斷圖片格式，不相信宣告的型別。只認得可以寫進郵件框架的四種點陣格式；
/// SVG 這類可以含有指令碼或外部參照的格式一律不認得。
/// </summary>
public static class ImageSignature
{
    /// <summary>判斷格式需要的最少位元組數。</summary>
    public const int Length = 12;

    /// <summary>
    /// 傳回 <c>image/png</c>、<c>image/jpeg</c>、<c>image/gif</c> 或 <c>image/webp</c>；
    /// 內容不是這四種之一（或太短無法判斷）時傳回 <see langword="null"/>。
    /// </summary>
    public static string? Detect(ReadOnlySpan<byte> content)
    {
        if (content.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return "image/png";
        }

        if (content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
        {
            return "image/jpeg";
        }

        if (content.StartsWith("GIF87a"u8) || content.StartsWith("GIF89a"u8))
        {
            return "image/gif";
        }

        // RIFF 容器：前 4 個位元組是 RIFF，接著 4 個位元組的長度，再來是格式代碼 WEBP
        if (content.Length >= Length && content.StartsWith("RIFF"u8) && content[8..12].SequenceEqual("WEBP"u8))
        {
            return "image/webp";
        }

        return null;
    }
}
