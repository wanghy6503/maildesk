using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Search;

/// <summary>「以描述搜尋」的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
public sealed class SearchDescribeStrings
{
    private SearchDescribeStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<SearchDescribeStrings>();

    /// <summary>以目前的介面文化取得文字；找不到索引鍵時擲出例外。</summary>
    public static string Get(string key) => Table[key];
}
