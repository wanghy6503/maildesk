namespace MailDesk.Core.Search;

/// <summary>查詢文字中的欄位名稱與 <see cref="SearchField"/> 的對照。欄位名稱不分大小寫。</summary>
public static class SearchFieldNames
{
    private static readonly Dictionary<string, SearchField> ByName = new(StringComparer.OrdinalIgnoreCase)
    {
        ["from"] = SearchField.From,
        ["to"] = SearchField.To,
        ["cc"] = SearchField.Cc,
        ["subject"] = SearchField.Subject,
        ["body"] = SearchField.Body,
        ["filename"] = SearchField.FileName,
        ["in"] = SearchField.Location,
        ["label"] = SearchField.Location,
        ["is"] = SearchField.Is,
        ["has"] = SearchField.Has,
        ["after"] = SearchField.After,
        ["since"] = SearchField.After,
        ["before"] = SearchField.Before,
        ["newer_than"] = SearchField.NewerThan,
        ["older_than"] = SearchField.OlderThan,
        ["larger"] = SearchField.Larger,
        ["smaller"] = SearchField.Smaller,
        ["account"] = SearchField.Account,
    };

    /// <summary>所有可以寫在冒號之前的欄位名稱（含同義的 <c>label</c> 與 <c>since</c>），小寫。</summary>
    public static IReadOnlyCollection<string> All => ByName.Keys;

    /// <summary>欄位名稱對應的欄位；名稱不分大小寫。</summary>
    public static bool TryParse(string name, out SearchField field)
    {
        ArgumentNullException.ThrowIfNull(name);
        return ByName.TryGetValue(name, out field);
    }

    /// <summary>正規的欄位名稱（小寫，不含冒號）；同義的名稱寫成 <c>in</c> 與 <c>after</c>。文字詞項沒有欄位名稱。</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="field"/> 是 <see cref="SearchField.Text"/> 或不是定義的值。</exception>
    public static string Canonical(SearchField field) => field switch
    {
        SearchField.From => "from",
        SearchField.To => "to",
        SearchField.Cc => "cc",
        SearchField.Subject => "subject",
        SearchField.Body => "body",
        SearchField.FileName => "filename",
        SearchField.Location => "in",
        SearchField.Is => "is",
        SearchField.Has => "has",
        SearchField.After => "after",
        SearchField.Before => "before",
        SearchField.NewerThan => "newer_than",
        SearchField.OlderThan => "older_than",
        SearchField.Larger => "larger",
        SearchField.Smaller => "smaller",
        SearchField.Account => "account",
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
    };
}
