using MailDesk.Core.Search;

namespace MailDesk.Core.Tests.Search;

/// <summary>
/// 以不含歧義的前序文字描述語法樹，斷言時直接看得出結構：詞項是 <c>欄位=值</c>（片語的值加上引號），
/// 運算子是 <c>not(…)</c>、<c>and(…, …)</c>、<c>or(…, …)</c>。
/// </summary>
internal static class SearchTreeText
{
    public static string Show(SearchNode? node) => node switch
    {
        null => "(empty)",
        SearchTerm term => $"{Field(term.Field)}={(term.IsPhrase ? "\"" + term.Value + "\"" : term.Value)}",
        SearchNot not => $"not({Show(not.Operand)})",
        SearchAnd and => $"and({string.Join(", ", and.Operands.Select(Show))})",
        SearchOr or => $"or({string.Join(", ", or.Operands.Select(Show))})",
        _ => throw new ArgumentOutOfRangeException(nameof(node)),
    };

    public static string Show(string query) => Show(SearchQueryParser.Parse(query).Query);

    private static string Field(SearchField field) => field == SearchField.Text ? "text" : SearchFieldNames.Canonical(field);
}
