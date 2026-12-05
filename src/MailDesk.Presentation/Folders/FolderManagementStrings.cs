using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Folders;

/// <summary>資料夾與標籤管理的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
public sealed class FolderManagementStrings
{
    private FolderManagementStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<FolderManagementStrings>();
}
