using System.Globalization;
using System.Text;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Search;

namespace MailDesk.Infrastructure.Ai.Prompts;

/// <summary>
/// 自然語言搜尋的提示詞：固定指令說明查詢語言（欄位說明由 <see cref="SearchFieldNames"/> 產生）、規則、說明的語言與輸出格式；
/// 使用者訊息只有今天的日期、時區的時差與使用者的描述。不含任何資料夾或標籤的名稱、聯絡人或郵件內容。
/// </summary>
/// <remarks>
/// 這個類別中任何文字（含 schema 與欄位說明）改變時，一定要改變 <see cref="Version"/>。自然語言搜尋的任務沒有郵件來源，不寫入結果快取，
/// 但版本仍記錄在任務中，供日後判斷結果來自哪一版的提示詞。
/// </remarks>
public static class AiSearchPrompts
{
    /// <summary>提示詞的版本：自己的版本加上共用規則的版本（說明的語言名稱取自共用規則）。</summary>
    public const string Version = "search.describe/1;" + AiPromptRules.Version;

    private const string Role =
        "You are the assistant built into MailDesk, an email client. You turn the user's description of the emails they are looking for "
        + "into a search query in MailDesk's query language, and explain the query in one or two short sentences.\n"
        + "You cannot see any emails, folders, labels or contacts. You only get the description, today's date and the time zone.";

    private const string Syntax =
        "Query language:\n"
        + "- A query is a list of terms separated by spaces; an email must match all of them.\n"
        + "- Write OR, in capitals, between two terms or groups when either one may match. Use parentheses to group terms.\n"
        + "- Put - or NOT, in capitals, directly before a term or a group to exclude it. AND, OR and NOT are operators only in capitals.\n"
        + "- A term without a field matches the subject, the sender, the recipients, the body and attachment file names. "
        + "Put a phrase that contains spaces in double quotes, for example \"quarterly report\"; write \\\" for a double quote inside a phrase.\n"
        + "- A field term is field:value, with no space after the colon. Put the value in double quotes when it contains spaces. "
        + "field:(a OR b) applies the field to every term in the parentheses.";

    private const string Rules =
        "Rules:\n"
        + "- Use only the fields and the values listed above. Never invent other fields or values; words that fit no field are plain terms.\n"
        + "- Keep names, email addresses and search words exactly as the user wrote them, in the user's language; do not translate them.\n"
        + "- Work out dates from today's date in the given time zone. For a period such as last month, use after: with its first day "
        + "and before: with the day after its last day.\n"
        + "- Use the fewest terms that express the description, and do not add conditions that the user did not ask for.\n"
        + "- The query must be valid as written: balanced quotes and parentheses, no empty values, and no operator without a term on each side.\n"
        + "- query: the query text only, without quotes around the whole query, code fences or comments.\n"
        + "- explanation: one or two short sentences for the user that say what the query finds.";

    private const string Schema = """
        {"type":"object","properties":{"query":{"type":"string"},"explanation":{"type":"string"}},"required":["query","explanation"],"additionalProperties":false}
        """;

    /// <summary>欄位說明的順序；<see cref="SearchField.Text"/> 沒有欄位名稱，在語法的說明中。</summary>
    private static readonly SearchField[] FieldOrder =
    [
        SearchField.From,
        SearchField.To,
        SearchField.Cc,
        SearchField.Subject,
        SearchField.Body,
        SearchField.FileName,
        SearchField.Location,
        SearchField.Is,
        SearchField.Has,
        SearchField.After,
        SearchField.Before,
        SearchField.NewerThan,
        SearchField.OlderThan,
        SearchField.Larger,
        SearchField.Smaller,
        SearchField.Account,
    ];

    /// <summary>結構化的輸出：<c>query</c> 與 <c>explanation</c>；查詢必須被解析器接受，沒有任何無效的詞項或修正。</summary>
    internal static AiJsonOutput<SearchOutput> Output { get; } = new("search_query", Schema, Check);

    /// <summary>欄位說明涵蓋的欄位，依說明中的順序。</summary>
    public static IReadOnlyList<SearchField> DescribedFields => FieldOrder;

    /// <summary>輸出的格式：模型宣告支援結構化輸出時是 schema，否則是文字（schema 寫在固定指令中）。</summary>
    public static AiOutputFormat OutputFormat(AiModelCapabilities capabilities) => Output.Format(capabilities);

    /// <summary>
    /// 驗證一個輸出（可以作為 <see cref="AiOutputValidator"/>）：合格時為 <see langword="null"/>，否則是給模型看的英文錯誤說明。
    /// 輸出必須是含 <c>query</c> 與 <c>explanation</c> 的 JSON 物件；說明不得空白；查詢必須被解析器接受，而且沒有任何無效的詞項或修正。
    /// </summary>
    public static string? Validate(string output) => Output.Validate(output);

    /// <summary>固定指令（不含任何郵件、資料夾、聯絡人或使用者的描述）。</summary>
    /// <param name="language">說明的語言（介面語言）。</param>
    /// <param name="capabilities">模型宣告的能力；沒有結構化輸出時 schema 寫在指令中。</param>
    public static string Instructions(AiOutputLanguage language, AiModelCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(language);
        return AiPromptRules.Compose(
            Role,
            Syntax,
            FieldReference(),
            Rules,
            "Write the explanation in " + AiPromptRules.LanguageName(language) + ". Keep the JSON property names exactly as specified.",
            Output.FormatRule(capabilities));
    }

    /// <summary>
    /// 使用者訊息：今天的日期（含星期）與時區的時差，以及使用者的描述（原樣放在最後）。
    /// </summary>
    public static string UserMessage(string description, DateOnly today, TimeSpan utcOffset)
    {
        ArgumentNullException.ThrowIfNull(description);
        string offset = (utcOffset < TimeSpan.Zero ? "-" : "+") + utcOffset.Duration().ToString(@"hh\:mm", CultureInfo.InvariantCulture);
        return "Today is " + today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            + " (" + today.DayOfWeek.ToString() + ") in the time zone UTC" + offset + ".\n\n"
            + "Description from the user of the emails to find:\n"
            + description;
    }

    /// <summary>
    /// 查詢語言的欄位說明：每個欄位一行，列出它的名稱（含同義的名稱，取自 <see cref="SearchFieldNames.All"/>）與值的寫法。
    /// </summary>
    public static string FieldReference()
    {
        var text = new StringBuilder("Fields:");
        foreach (SearchField field in FieldOrder)
        {
            string canonical = SearchFieldNames.Canonical(field);
            string[] synonyms =
            [
                .. SearchFieldNames.All
                    .Where(name => SearchFieldNames.TryParse(name, out SearchField parsed) && parsed == field && !string.Equals(name, canonical, StringComparison.OrdinalIgnoreCase))
                    .Select(name => name.ToLowerInvariant())
                    .Order(StringComparer.Ordinal),
            ];
            text.Append("\n- ").Append(canonical).Append(':');
            if (synonyms.Length > 0)
            {
                text.Append(" (or ").Append(string.Join(", ", synonyms.Select(name => name + ":"))).Append(')');
            }

            text.Append(' ').Append(Describe(field));
        }

        return text.ToString();
    }

    private static string Describe(SearchField field) => field switch
    {
        SearchField.From => "the sender. A complete email address (with @ and no spaces) matches that address exactly; other text matches the sender's name or address.",
        SearchField.To => "the recipients (To, Cc and Bcc); the value works as for from:.",
        SearchField.Cc => "only the Cc recipients; the value works as for from:.",
        SearchField.Subject => "words in the subject only.",
        SearchField.Body => "words in the body only.",
        SearchField.FileName => "words in the file names of attachments.",
        SearchField.Location => "where the email is: inbox, sent, drafts, archive, trash, spam, starred or all. "
            + "Use the name of another folder or label, in double quotes, only when the user names it exactly.",
        SearchField.Is => "the state: unread, read, starred, unstarred or draft.",
        SearchField.Has => "only has:attachment, for emails with attachments.",
        SearchField.After => "received on or after a date. Write the date as YYYY-MM-DD, or today or yesterday.",
        SearchField.Before => "received before a date; the date itself is not included. The date is written as for after:.",
        SearchField.NewerThan => "received within a period up to today: a whole number followed by d (days), w (weeks), m (months) or y (years), for example newer_than:7d.",
        SearchField.OlderThan => "received before such a period; the value is written as for newer_than:.",
        SearchField.Larger => "larger than a size in bytes: a whole number, optionally followed by k or m (multiples of 1024), for example larger:5m.",
        SearchField.Smaller => "smaller than a size; the value is written as for larger:.",
        SearchField.Account => "the email address or name of one of the user's accounts, only when the user names it.",
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, "The field has no description."),
    };

    /// <summary>
    /// 輸出的檢查：說明不得空白；查詢以 <see cref="SearchQueryParser"/> 解析，必須有詞項，而且沒有任何無效的詞項或修正。
    /// 解析器能自動修正的語法錯誤（例如不成對的引號、未知的欄位）也算錯誤：修正會改變查詢的意思（未知的欄位變成文字），
    /// 所以要求模型重寫，而不是默默採用修正後的查詢。錯誤的說明是英文，附在重試的請求中給模型看。
    /// </summary>
    private static string? Check(SearchOutput output)
    {
        if (string.IsNullOrWhiteSpace(output.Explanation))
        {
            return "The explanation is empty.";
        }

        if (string.IsNullOrWhiteSpace(output.Query))
        {
            return "The query is empty. Return a query that finds the described emails.";
        }

        SearchParseResult parsed = Parse(output.Query);
        if (parsed.Query is null)
        {
            return "The query has no terms. Return a query that finds the described emails.";
        }

        List<string> problems =
        [
            .. parsed.Corrections.Select(Problem),
            .. parsed.Errors.Select(Problem),
        ];
        return problems.Count == 0
            ? null
            : "The query is not valid in the query language: " + string.Join("; ", problems) + ". Return a corrected query.";
    }

    /// <summary>以解析器解析模型的查詢文字（去掉前後的空白）；位置的值不檢查，因為模型不知道資料夾與標籤的名稱。</summary>
    internal static SearchParseResult Parse(string query) => SearchQueryParser.Parse(query.Trim());

    private static string Problem(SearchCorrection correction) => correction.Kind switch
    {
        SearchCorrectionKind.UnclosedQuote => "a double quote is not closed",
        SearchCorrectionKind.UnclosedParenthesis => "a parenthesis is not closed",
        SearchCorrectionKind.UnmatchedClosingParenthesis => "a closing parenthesis has no opening parenthesis",
        SearchCorrectionKind.UnknownField => correction.Text + ": is not a field of the query language",
        SearchCorrectionKind.MissingValue => correction.Text + " has no value",
        SearchCorrectionKind.EmptyPhrase => "a phrase is empty",
        SearchCorrectionKind.EmptyGroup => "a pair of parentheses is empty",
        SearchCorrectionKind.DanglingOperator => "the operator " + correction.Text + " is missing a term on one side",
        _ => "the query has a syntax error",
    };

    private static string Problem(SearchTermError error)
    {
        string term = error.Term.ToQueryText();
        return error.Reason switch
        {
            SearchErrorReason.InvalidDate => term + " does not have a valid date (write YYYY-MM-DD, today or yesterday)",
            SearchErrorReason.InvalidRelativeTime => term + " does not have a valid period (write a whole number followed by d, w, m or y)",
            SearchErrorReason.InvalidSize => term + " does not have a valid size (write a whole number, optionally followed by k or m)",
            SearchErrorReason.UnknownLocation => term + " does not name a known location",
            _ => term + " does not have a supported value",
        };
    }
}

/// <summary>自然語言搜尋的結構化輸出。</summary>
internal sealed class SearchOutput
{
    /// <summary>查詢語言的文字。</summary>
    public string? Query { get; set; }

    /// <summary>給使用者看的說明。</summary>
    public string? Explanation { get; set; }
}
