using MailDesk.Core.Search;
using MailDesk.Presentation.Mailbox;

namespace MailDesk.Presentation.Search;

/// <summary>查詢的條件、無效的原因與解析器的修正在介面上的文字。</summary>
public static class SearchLabels
{
    /// <summary>條件 token 的文字，例如「寄件者：ming@example.com」「未讀」「排除：有附件」。</summary>
    public static string ConditionLabel(SearchConditionToken token)
    {
        ArgumentNullException.ThrowIfNull(token);
        string label = TermLabel(token.Term);
        return token.IsNegated ? SearchStrings.Table.Format("Token.Negated", label) : label;
    }

    /// <summary>無效的原因。</summary>
    public static string Reason(SearchErrorReason reason) => SearchStrings.Table["Reason." + reason];

    /// <summary>一處修正的說明，例如「缺少右括號，已在結尾補上」。</summary>
    public static string Correction(SearchCorrection correction)
    {
        ArgumentNullException.ThrowIfNull(correction);
        string key = "Correction." + correction.Kind;
        return correction.Kind is SearchCorrectionKind.UnknownField or SearchCorrectionKind.MissingValue or SearchCorrectionKind.DanglingOperator
            ? SearchStrings.Table.Format(key, correction.Text)
            : SearchStrings.Table[key];
    }

    /// <summary>欄位在建議中的說明，例如 <c>from</c> 是「寄件者」。</summary>
    internal static string FieldName(SearchField field) => SearchStrings.Table["Field." + field];

    private static string TermLabel(SearchTerm term) => term.Field switch
    {
        SearchField.Is or SearchField.Has when TryState(term, out string state) => state,
        SearchField.Is or SearchField.Has => SearchFieldNames.Canonical(term.Field) + ":" + term.Value,
        SearchField.After => SearchStrings.Table.Format("Token.After", term.Value),
        SearchField.Before => SearchStrings.Table.Format("Token.Before", term.Value),
        SearchField.NewerThan => SearchStrings.Table.Format("Token.NewerThan", term.Value),
        SearchField.OlderThan => SearchStrings.Table.Format("Token.OlderThan", term.Value),
        SearchField.Larger => SearchStrings.Table.Format("Token.Larger", term.Value),
        SearchField.Smaller => SearchStrings.Table.Format("Token.Smaller", term.Value),
        SearchField.Location => SearchStrings.Table.Format("Token.Field", FieldName(term.Field), LocationValue(term.Value)),
        _ => SearchStrings.Table.Format("Token.Field", FieldName(term.Field), term.Value),
    };

    private static bool TryState(SearchTerm term, out string state)
    {
        bool known = term.Field == SearchField.Is
            ? term.Value is "unread" or "read" or "starred" or "unstarred" or "draft"
            : term.Value == "attachment";
        state = known ? SearchStrings.Table[(term.Field == SearchField.Is ? "Token.Is." : "Token.Has.") + term.Value] : string.Empty;
        return known;
    }

    /// <summary>英文的角色名稱以介面語言的名稱顯示（<c>inbox</c> 顯示為「收件匣」），其他的值照原樣顯示。</summary>
    private static string LocationValue(string value) => value.Trim().ToLowerInvariant() switch
    {
        "inbox" => MailboxStrings.Table["FolderInbox"],
        "sent" => MailboxStrings.Table["FolderSent"],
        "drafts" => MailboxStrings.Table["FolderDrafts"],
        "archive" => MailboxStrings.Table["FolderArchive"],
        "trash" => MailboxStrings.Table["FolderTrash"],
        "spam" => MailboxStrings.Table["FolderJunk"],
        "starred" => MailboxStrings.Table["NavStarred"],
        "all" => MailboxStrings.Table["NavAllMail"],
        _ => value,
    };
}
