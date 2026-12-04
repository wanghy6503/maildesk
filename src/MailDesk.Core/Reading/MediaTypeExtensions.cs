namespace MailDesk.Core.Reading;

/// <summary>
/// 附件沒有檔名時，依宣告的型別決定要補上的副檔名。這個檔案只含這張表。
/// 表中沒有的型別以 <c>.bin</c> 收尾，讓系統不會依猜測的型別開啟它。
/// </summary>
internal static class MediaTypeExtensions
{
    /// <summary>沒有對應的型別時使用的副檔名。</summary>
    public const string Fallback = ".bin";

    /// <summary>型別（小寫、不含參數）對應的副檔名（含點）。</summary>
    public static readonly IReadOnlyDictionary<string, string> ByMediaType = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["text/plain"] = ".txt",
        ["text/html"] = ".html",
        ["text/csv"] = ".csv",
        ["text/calendar"] = ".ics",
        ["text/vcard"] = ".vcf",
        ["text/markdown"] = ".md",
        ["text/xml"] = ".xml",
        ["application/xml"] = ".xml",
        ["application/json"] = ".json",
        ["application/pdf"] = ".pdf",
        ["application/rtf"] = ".rtf",
        ["application/zip"] = ".zip",
        ["application/gzip"] = ".gz",
        ["application/x-7z-compressed"] = ".7z",
        ["application/x-rar-compressed"] = ".rar",
        ["application/vnd.rar"] = ".rar",
        ["application/x-tar"] = ".tar",
        ["application/msword"] = ".doc",
        ["application/vnd.ms-excel"] = ".xls",
        ["application/vnd.ms-powerpoint"] = ".ppt",
        ["application/vnd.openxmlformats-officedocument.wordprocessingml.document"] = ".docx",
        ["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"] = ".xlsx",
        ["application/vnd.openxmlformats-officedocument.presentationml.presentation"] = ".pptx",
        ["application/vnd.oasis.opendocument.text"] = ".odt",
        ["application/vnd.oasis.opendocument.spreadsheet"] = ".ods",
        ["application/vnd.oasis.opendocument.presentation"] = ".odp",
        ["image/png"] = ".png",
        ["image/jpeg"] = ".jpg",
        ["image/gif"] = ".gif",
        ["image/webp"] = ".webp",
        ["image/bmp"] = ".bmp",
        ["image/tiff"] = ".tiff",
        ["image/svg+xml"] = ".svg",
        ["image/heic"] = ".heic",
        ["audio/mpeg"] = ".mp3",
        ["audio/ogg"] = ".ogg",
        ["audio/wav"] = ".wav",
        ["audio/x-wav"] = ".wav",
        ["audio/mp4"] = ".m4a",
        ["video/mp4"] = ".mp4",
        ["video/quicktime"] = ".mov",
        ["video/x-msvideo"] = ".avi",
        ["video/webm"] = ".webm",
        ["message/rfc822"] = ".eml",
        ["message/global"] = ".eml",
    };
}
