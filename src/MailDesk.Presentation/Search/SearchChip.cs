using MailDesk.Core.Search;

namespace MailDesk.Presentation.Search;

/// <summary>搜尋欄中 chip 的種類；移除時的效果依種類而定。</summary>
public enum SearchChipKind
{
    /// <summary>範圍的位置（例如「收件匣」「所有帳號的收件匣」）。移除時範圍擴大為同一帳號的所有郵件。</summary>
    Location,

    /// <summary>範圍的帳號。移除時範圍擴大為所有帳號的所有郵件。</summary>
    Account,

    /// <summary>範圍也包含垃圾桶與垃圾郵件。移除時不再包含。</summary>
    TrashAndSpam,

    /// <summary>清單的篩選（未讀、星號、有附件）。移除時篩選改為全部。</summary>
    Filter,

    /// <summary>查詢的條件詞項（欄位、位置、狀態、時間、大小、帳號、附件）。移除時從語法樹去掉這個條件後重新搜尋。</summary>
    Condition,
}

/// <summary>搜尋欄中的一個 chip：範圍、篩選或條件。內容在建立後不變，狀態改變時換成新的 chip。</summary>
public sealed class SearchChip
{
    internal SearchChip(SearchChipKind kind, string label, bool isRemovable = true, string? problem = null, SearchConditionToken? token = null)
    {
        Kind = kind;
        Label = label;
        IsRemovable = isRemovable;
        Problem = problem;
        Token = token;
    }

    public SearchChipKind Kind { get; }

    /// <summary>顯示的文字。</summary>
    public string Label { get; }

    /// <summary>可以移除；所有帳號的所有郵件已經是最大的範圍，不能再移除。</summary>
    public bool IsRemovable { get; }

    /// <summary>條件無效的原因（例如日期的寫法不對）；有效時為 <see langword="null"/>。</summary>
    public string? Problem { get; }

    /// <summary>移除按鈕的輔助名稱，例如「移除「收件匣」」。</summary>
    public string RemoveName => SearchStrings.Table.Format("Chip.Remove", Label);

    /// <summary>輔助技術讀出的名稱：文字，無效時再加上原因。</summary>
    public string AutomationName => Problem is null ? Label : SearchStrings.Table.Format("Chip.Problem", Label, Problem);

    /// <summary>條件 chip 對應的語法樹節點；其他種類為 <see langword="null"/>。</summary>
    internal SearchConditionToken? Token { get; }

    public override string ToString() => Label;
}
