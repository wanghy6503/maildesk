using MimeKit;
using MimeKit.IO;
using MimeKit.IO.Filters;
using MimeKit.Utils;

namespace MailDesk.Infrastructure.Mime;

/// <summary>解除 Content-Transfer-Encoding：把下載的部分原始位元組還原成內容檔案要保存的位元組。</summary>
public static class TransferDecoding
{
    /// <summary>
    /// 包裝 <paramref name="encoded"/>，讀取時傳回解碼後的位元組，邊讀邊解碼，不把整個部分放在記憶體中；
    /// 例如以 <c>ContentStore.WriteAsync</c> 直接讀取它寫入內容檔案區。
    /// </summary>
    /// <remarks>
    /// base64、quoted-printable 與 uuencode 會解碼；<c>7bit</c>、<c>8bit</c>、<c>binary</c>、沒有宣告與不認得的值原樣傳回
    /// （不認得時無從解碼，保留原始位元組比猜測更安全）。名稱不分大小寫、前後的空白不影響。
    /// base64 中的換行與不屬於 base64 的字元被略過，不擲出例外。
    /// </remarks>
    /// <param name="encoded">伺服器傳回的部分原始位元組，從開頭讀起。</param>
    /// <param name="contentTransferEncoding">部分的 Content-Transfer-Encoding（BODYSTRUCTURE 的值）。</param>
    /// <returns>只能讀取的串流；釋放它時一併釋放 <paramref name="encoded"/>。</returns>
    public static Stream Open(Stream encoded, string? contentTransferEncoding)
    {
        ArgumentNullException.ThrowIfNull(encoded);
        if (!IsKnown(contentTransferEncoding, out ContentEncoding encoding)
            || encoding is not (ContentEncoding.Base64 or ContentEncoding.QuotedPrintable or ContentEncoding.UUEncode))
        {
            return encoded;
        }

        var decoding = new OwningFilteredStream(encoded);
        decoding.Add(DecoderFilter.Create(encoding));
        return decoding;
    }

    /// <summary>
    /// 依傳輸編碼推算的解碼後大小：base64 約為原始大小的 3/4，其他照原值。
    /// </summary>
    internal static long? EstimateDecodedSize(long? octets, string? contentTransferEncoding) =>
        octets is { } value && IsKnown(contentTransferEncoding, out ContentEncoding encoding) && encoding == ContentEncoding.Base64
            ? value * 3 / 4
            : octets;

    /// <summary>沒有宣告，或是認得的傳輸編碼名稱。</summary>
    internal static bool IsKnown(string? contentTransferEncoding, out ContentEncoding encoding)
    {
        if (string.IsNullOrWhiteSpace(contentTransferEncoding))
        {
            encoding = ContentEncoding.Unspecified;
            return true;
        }

        return MimeUtils.TryParse(contentTransferEncoding, out encoding);
    }

    /// <summary>MimeKit 的過濾串流釋放時不釋放來源；這裡一併釋放，與原樣傳回來源時的擁有關係一致。</summary>
    private sealed class OwningFilteredStream(Stream source) : FilteredStream(source)
    {
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                Source.Dispose();
            }
        }
    }
}
