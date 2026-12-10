using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Preview;

/// <summary>附件預覽的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
public sealed class PreviewStrings
{
    private PreviewStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<PreviewStrings>();

    /// <summary>以資源鍵取得已在地化的文字（預覽視窗的固定文字）。</summary>
    /// <exception cref="System.Resources.MissingManifestResourceException">資源檔中沒有這個鍵。</exception>
    public static string Get(string key) => Table[key];
}

/// <summary>附件以哪一種方式預覽。</summary>
public enum AttachmentPreviewKind
{
    /// <summary>以應用程式內的解碼器顯示圖片。</summary>
    Image,

    /// <summary>以瀏覽器元件的 PDF 檢視器顯示。</summary>
    Pdf,

    /// <summary>以唯讀、等寬的文字方塊顯示。</summary>
    Text,

    /// <summary>HTML 附件：以純文字顯示原始碼，不轉譯。</summary>
    HtmlSource,

    /// <summary>不預覽（Office 文件與其他類型），只提供以預設程式開啟。</summary>
    External,
}

/// <summary>
/// 依宣告的型別與副檔名決定預覽的方式。這只決定「嘗試哪一種」：圖片仍由解碼器確認、PDF 仍依內容開頭的簽章確認，
/// 不符時不預覽並說明。
/// </summary>
public static class AttachmentPreviewKinds
{
    private static readonly string[] ImageTypes =
        ["image/png", "image/jpeg", "image/jpg", "image/pjpeg", "image/gif", "image/bmp", "image/x-bmp", "image/tiff", "image/webp", "image/heic", "image/heif"];

    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".jpe", ".gif", ".bmp", ".tif", ".tiff", ".webp", ".heic", ".heif"];

    private static readonly string[] TextTypes =
        ["text/plain", "text/csv", "text/markdown", "text/x-markdown", "text/xml", "application/xml", "application/json", "text/json", "text/x-log"];

    private static readonly string[] TextExtensions = [".txt", ".csv", ".log", ".json", ".xml", ".md"];

    /// <summary>預覽的方式。</summary>
    /// <param name="fileName">檔名（可能是空的）。</param>
    /// <param name="contentType">宣告的型別（不含參數）。</param>
    public static AttachmentPreviewKind Classify(string fileName, string contentType)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        ArgumentNullException.ThrowIfNull(contentType);
        string type = contentType.Split(';', 2)[0].Trim().ToLowerInvariant();
        string extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (type is "text/html" or "application/xhtml+xml" || extension is ".html" or ".htm" or ".xhtml")
        {
            return AttachmentPreviewKind.HtmlSource;
        }

        if (type == "application/pdf" || extension == ".pdf")
        {
            return AttachmentPreviewKind.Pdf;
        }

        if (ImageTypes.Contains(type) || ImageExtensions.Contains(extension))
        {
            return AttachmentPreviewKind.Image;
        }

        return TextTypes.Contains(type) || TextExtensions.Contains(extension) ? AttachmentPreviewKind.Text : AttachmentPreviewKind.External;
    }
}

/// <summary>可以在預覽中切換的一個附件。</summary>
/// <param name="Section">MIME 部分編號。</param>
/// <param name="FileName">顯示與寫到磁碟用的檔名（已淨化）。</param>
/// <param name="ContentType">宣告的型別。</param>
/// <param name="Size">大小；未知時為 0。</param>
public sealed record AttachmentPreviewItem(string Section, string FileName, string ContentType, long Size)
{
    /// <summary>
    /// 附件宣告的字元集（讀取來源提供時）；有值時文字預覽直接以它解碼，沒有時才向郵件儲存查詢。
    /// 開啟的郵件檔不在郵件儲存中，宣告只能由這裡帶進來。
    /// </summary>
    public string? Charset { get; init; }
}

/// <summary>開啟一個附件預覽的要求：同一封郵件的附件、目前的那一個，以及取得內容與外部開啟的方式。</summary>
/// <param name="Message">郵件；只用於字元集的查詢與日誌。</param>
/// <param name="Items">同一封郵件的附件，依附件列的順序；至少一個。</param>
/// <param name="Index">一開始顯示的附件。</param>
/// <param name="Download">
/// 以附件下載服務把一個部分寫進資料流（尚未下載時先下載；郵件檔的部分取自檔案）；傳回結果。
/// </param>
/// <param name="OpenExternally">以預設程式開啟一個部分：沿用閱讀區的「開啟」（危險副檔名先確認）。</param>
/// <param name="ShowsJunkMail">郵件在垃圾郵件中：PDF 中連結的確認不提供「這個網域不再詢問」。</param>
public sealed record AttachmentPreviewRequest(
    MessageId Message,
    IReadOnlyList<AttachmentPreviewItem> Items,
    int Index,
    Func<string, Stream, IProgress<ContentDownloadProgress>, CancellationToken, Task<ContentOutcome>> Download,
    Func<string, Task> OpenExternally,
    bool ShowsJunkMail);

/// <summary>開啟附件預覽視窗，由介面層實作。只能在介面執行緒上呼叫。</summary>
public interface IAttachmentPreviews
{
    /// <summary>以新的預覽視窗顯示要求中的附件。</summary>
    void Show(AttachmentPreviewRequest request);
}

/// <summary>
/// 預覽需要的暫存檔：設定檔目錄的 <c>temp/preview</c> 之下，每次預覽一個隨機名稱的資料夾；預覽結束後刪除，
/// 刪不掉的（例如檔案還開著）在下一次啟動時清除。不碰 <c>temp</c> 中其他功能的檔案。
/// </summary>
public interface IPreviewFiles
{
    /// <summary>建立一個新的暫存資料夾，傳回完整路徑。</summary>
    string CreateFolder();

    /// <summary>刪除一個暫存資料夾與其中的檔案；失敗時不擲出例外，留到下一次啟動清除。</summary>
    void Delete(string folder);
}

/// <summary>圖片解碼失敗的原因。</summary>
public enum PreviewImageFailure
{
    /// <summary>解碼後超過像素上限。</summary>
    TooLarge,

    /// <summary>不是系統解碼器認得的圖片，或內容損壞。</summary>
    Unreadable,
}

/// <summary>解碼的結果：成功時有圖片（介面層的影像物件，已凍結，可以跨執行緒使用）與尺寸，失敗時有原因。</summary>
public sealed record PreviewImage(object? Image, int Width, int Height, PreviewImageFailure? Failure);

/// <summary>以應用程式內的解碼器解碼圖片（不經過瀏覽器），由介面層實作。可以從任何執行緒呼叫。</summary>
public interface IPreviewImageDecoder
{
    /// <summary>
    /// 先讀取尺寸，寬乘高超過 <paramref name="maxPixels"/> 時不解碼像素、傳回 <see cref="PreviewImageFailure.TooLarge"/>；
    /// 否則解碼第一個畫格。不擲出例外。
    /// </summary>
    PreviewImage Decode(string path, long maxPixels);
}
