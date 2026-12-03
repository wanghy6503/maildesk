namespace MailDesk.Infrastructure.Rendering;

/// <summary>
/// 寫進框架文件的圖片的上限。格式一律以內容的開頭判斷（只有 PNG、GIF、JPEG、WebP），宣告的型別不列入考慮：
/// 框架允許任何 <c>data:</c> 圖片，格式只能在產生網址之前由主機把關（例如不能讓 SVG 以圖片的名義進入框架）。
/// </summary>
public static class ImageFormats
{
    /// <summary>寫進框架文件的單張圖片最大位元組數（解碼後）。</summary>
    public const long MaxImageBytes = 5L * 1024 * 1024;

    /// <summary>一封郵件寫進框架文件的圖片合計最大位元組數（內嵌與已放行的遠端圖片合計，依出現順序計算）。</summary>
    public const long MaxMessageImageBytes = 25L * 1024 * 1024;
}
