using MailDesk.Core.LocalArchive;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.LocalArchive;

/// <summary>本機封存、匯入、匯出與上傳的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
public sealed class LocalArchiveStrings
{
    private LocalArchiveStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<LocalArchiveStrings>();

    /// <summary>第一次匯入時建立的本機封存與它的第一個資料夾的名稱（介面語言）。</summary>
    public static LocalArchiveNames Names => new(Table["ArchiveName"], Table["DefaultFolderName"]);

    /// <summary>以索引鍵取得文字。</summary>
    public static string Get(string key) => Table[key];
}
