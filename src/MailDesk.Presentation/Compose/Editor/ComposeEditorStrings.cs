using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Compose.Editor;

/// <summary>編輯器頁面的介面文字（引文的按鈕、範本變數與圖片的替代說明）。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
public sealed class ComposeEditorStrings
{
    private ComposeEditorStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<ComposeEditorStrings>();
}
