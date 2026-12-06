using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Mailbox;

/// <summary>搜尋結果的清單在查詢無效與沒有完成時的空狀態文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
public sealed class SearchListStrings
{
    private SearchListStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<SearchListStrings>();
}
