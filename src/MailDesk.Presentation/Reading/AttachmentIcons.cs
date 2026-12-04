namespace MailDesk.Presentation.Reading;

/// <summary>
/// 附件的類型圖示：先看宣告的型別，再看副檔名。圖示的名稱是閱讀頁協定定義的 13 種之一。
/// 這個檔案只含這張表。
/// </summary>
internal static class AttachmentIcons
{
    public const string Fallback = "file";

    /// <summary>型別（小寫、不含參數）對應的圖示。</summary>
    public static readonly IReadOnlyDictionary<string, string> ByMediaType = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["application/pdf"] = "pdf",
        ["application/zip"] = "archive",
        ["application/gzip"] = "archive",
        ["application/x-7z-compressed"] = "archive",
        ["application/x-rar-compressed"] = "archive",
        ["application/vnd.rar"] = "archive",
        ["application/x-tar"] = "archive",
        ["application/msword"] = "document",
        ["application/rtf"] = "document",
        ["application/vnd.oasis.opendocument.text"] = "document",
        ["application/vnd.openxmlformats-officedocument.wordprocessingml.document"] = "document",
        ["application/vnd.ms-excel"] = "spreadsheet",
        ["application/vnd.oasis.opendocument.spreadsheet"] = "spreadsheet",
        ["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"] = "spreadsheet",
        ["application/vnd.ms-powerpoint"] = "presentation",
        ["application/vnd.oasis.opendocument.presentation"] = "presentation",
        ["application/vnd.openxmlformats-officedocument.presentationml.presentation"] = "presentation",
        ["text/calendar"] = "calendar",
        ["text/csv"] = "spreadsheet",
        ["message/rfc822"] = "message",
        ["message/global"] = "message",
    };

    /// <summary>型別的第一段（<c>image</c>、<c>audio</c>、<c>video</c>、<c>text</c>）對應的圖示。</summary>
    public static readonly IReadOnlyDictionary<string, string> ByTopLevelType = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["image"] = "image",
        ["audio"] = "audio",
        ["video"] = "video",
        ["text"] = "text",
    };

    /// <summary>副檔名（小寫、含點）對應的圖示；型別無法分辨（例如 <c>application/octet-stream</c>）時使用。</summary>
    public static readonly IReadOnlyDictionary<string, string> ByExtension = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [".pdf"] = "pdf",
        [".doc"] = "document",
        [".docx"] = "document",
        [".odt"] = "document",
        [".rtf"] = "document",
        [".xls"] = "spreadsheet",
        [".xlsx"] = "spreadsheet",
        [".ods"] = "spreadsheet",
        [".csv"] = "spreadsheet",
        [".ppt"] = "presentation",
        [".pptx"] = "presentation",
        [".odp"] = "presentation",
        [".zip"] = "archive",
        [".7z"] = "archive",
        [".rar"] = "archive",
        [".gz"] = "archive",
        [".tar"] = "archive",
        [".txt"] = "text",
        [".md"] = "text",
        [".log"] = "text",
        [".png"] = "image",
        [".jpg"] = "image",
        [".jpeg"] = "image",
        [".gif"] = "image",
        [".webp"] = "image",
        [".bmp"] = "image",
        [".heic"] = "image",
        [".mp3"] = "audio",
        [".wav"] = "audio",
        [".m4a"] = "audio",
        [".ogg"] = "audio",
        [".mp4"] = "video",
        [".mov"] = "video",
        [".avi"] = "video",
        [".webm"] = "video",
        [".ics"] = "calendar",
        [".eml"] = "message",
        [".msg"] = "message",
        [".exe"] = "executable",
        [".msi"] = "executable",
        [".msix"] = "executable",
        [".appx"] = "executable",
        [".bat"] = "executable",
        [".cmd"] = "executable",
        [".com"] = "executable",
        [".scr"] = "executable",
        [".ps1"] = "executable",
        [".vbs"] = "executable",
        [".js"] = "executable",
        [".jar"] = "executable",
        [".sh"] = "executable",
        [".apk"] = "executable",
        [".dmg"] = "executable",
        [".pkg"] = "executable",
        [".deb"] = "executable",
        [".rpm"] = "executable",
        [".lnk"] = "executable",
    };
}
