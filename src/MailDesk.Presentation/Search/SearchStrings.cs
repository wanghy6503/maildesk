using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Search;

/// <summary>搜尋欄、說明列、建議與已儲存的搜尋的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
public sealed class SearchStrings
{
    private SearchStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<SearchStrings>();

    /// <summary>以目前的介面文化取得文字；找不到索引鍵時擲出例外。</summary>
    public static string Get(string key) => Table[key];
}
