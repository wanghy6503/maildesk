using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Infrastructure.Ai.Prompts;

namespace MailDesk.Infrastructure.Ai.Triage;

/// <summary>
/// 智慧整理與每日簡報的提示詞。固定指令由 <see cref="AiPromptRules"/> 的共用規則、任務說明、輸出的語言與格式組成，不含任何郵件內容；
/// 郵件放在使用者訊息的圍欄中。
/// </summary>
/// <remarks>這個類別中任何文字（含 schema）改變時，一定要改變對應的版本：版本是快取鍵的一部分。</remarks>
public static class SmartTriagePrompts
{
    /// <summary>智慧整理的提示詞版本。</summary>
    public const string TriageVersion = "triage/1;" + AiPromptRules.Version;

    /// <summary>每日簡報的提示詞版本。</summary>
    public const string BriefingVersion = "briefing/1;" + AiPromptRules.Version;

    private const string TriageTask =
        "Task: triage one newly arrived email for the user's mail list.\n"
        + "- gist: one short sentence of at most 60 characters that tells the user what the email is about and what, if anything, it asks for. "
        + "No greeting and no sender name unless it matters.\n"
        + "- needsAction: \"yes\" when the user probably needs to reply or act; \"no\" for newsletters, marketing, receipts, shipping updates "
        + "and other automated notifications; \"unclear\" when the data does not tell.\n"
        + "- card: only for a parcel shipment, a receipt or order confirmation, or a reservation (restaurant, hotel, flight, train, event and the like); "
        + "null for any other email.\n"
        + "  - kind: parcel, receipt or reservation.\n"
        + "  - parcel uses carrier, trackingNumber and expectedDelivery; receipt uses merchant, amount (with its currency) and date; "
        + "reservation uses reservationType, date, time and location. Set the fields of the other kinds to null.\n"
        + "  - Copy every card value exactly as it is written in the email. Do not convert, calculate or reformat dates, times or amounts. "
        + "Use null for a value that the email does not state.";

    private const string BriefingTask =
        "Task: write the user's daily briefing from the highlights of the emails that arrived today. Each <data> block is one highlight: "
        + "a one-sentence gist written earlier from one email, and whether that email may need the user's action.\n"
        + "- Start with what may need the user's action, then group the rest by topic (for example orders and deliveries, newsletters, notifications).\n"
        + "- Keep it short: a few bullet points per group, in Markdown (headings, lists, bold).\n"
        + "- Use only the highlights. Do not mention the block numbers.";

    private const string JsonValues =
        "Keep the JSON property names and the fixed values (such as yes, no, unclear, parcel, receipt and reservation) exactly as specified.";

    private const string TriageSchema = """
        {"type":"object","properties":{"gist":{"type":"string"},"needsAction":{"type":"string","enum":["yes","no","unclear"]},"card":{"type":["object","null"],"properties":{"kind":{"type":"string","enum":["parcel","receipt","reservation"]},"carrier":{"type":["string","null"]},"trackingNumber":{"type":["string","null"]},"expectedDelivery":{"type":["string","null"]},"merchant":{"type":["string","null"]},"amount":{"type":["string","null"]},"date":{"type":["string","null"]},"reservationType":{"type":["string","null"]},"time":{"type":["string","null"]},"location":{"type":["string","null"]}},"required":["kind","carrier","trackingNumber","expectedDelivery","merchant","amount","date","reservationType","time","location"],"additionalProperties":false}},"required":["gist","needsAction","card"],"additionalProperties":false}
        """;

    /// <summary>智慧整理的結構化輸出。</summary>
    internal static AiJsonOutput<TriageOutput> Triage { get; } = new("email_triage", TriageSchema, CheckTriage);

    /// <summary>智慧整理的固定指令（不含任何郵件內容）。</summary>
    /// <param name="language">介面語言：重點以它撰寫。</param>
    /// <param name="capabilities">模型宣告的能力；沒有結構化輸出時 schema 寫在指令中。</param>
    public static string TriageInstructions(AiOutputLanguage language, AiModelCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(language);
        return AiPromptRules.Compose(
            AiPromptRules.DataRules,
            TriageTask,
            "Write gist in " + AiPromptRules.LanguageName(language) + ". Copy card values exactly as they appear in the data, in the language of the data. " + JsonValues,
            Triage.FormatRule(capabilities));
    }

    /// <summary>智慧整理要求的輸出格式。</summary>
    public static AiOutputFormat TriageFormat(AiModelCapabilities capabilities) => Triage.Format(capabilities);

    /// <summary>智慧整理的輸出驗證（閘道在不合格時附上錯誤再試一次）。</summary>
    public static string? ValidateTriage(string output) => Triage.Validate(output);

    /// <summary>智慧整理使用者訊息中，資料之前的一行說明。</summary>
    public const string TriagePreface = "A newly arrived email:";

    /// <summary>每日簡報的固定指令（不含任何重點）。</summary>
    public static string BriefingInstructions(AiOutputLanguage language)
    {
        ArgumentNullException.ThrowIfNull(language);
        return AiPromptRules.Compose(AiPromptRules.DataRules, BriefingTask, AiPromptRules.LanguageRule(language));
    }

    /// <summary>每日簡報使用者訊息中，重點之前的一行說明。</summary>
    public static string BriefingPreface(int count) => $"Highlights of the {count} emails that arrived today, newest first:";

    private static string? CheckTriage(TriageOutput output)
    {
        if (string.IsNullOrWhiteSpace(output.Gist))
        {
            return "gist must be a non-empty string.";
        }

        if (output.NeedsAction?.ToLowerInvariant() is not ("yes" or "no" or "unclear"))
        {
            return "needsAction must be one of yes, no or unclear.";
        }

        return output.Card is { } card && card.Kind?.ToLowerInvariant() is not ("parcel" or "receipt" or "reservation")
            ? "card.kind must be one of parcel, receipt or reservation, or card must be null."
            : null;
    }
}

/// <summary>智慧整理的輸出。</summary>
internal sealed class TriageOutput
{
    public string? Gist { get; set; }

    public string? NeedsAction { get; set; }

    public TriageCardOutput? Card { get; set; }
}

/// <summary>結構化卡片的輸出：每個值都是郵件中的原文（或 null）。</summary>
internal sealed class TriageCardOutput
{
    public string? Kind { get; set; }

    public string? Carrier { get; set; }

    public string? TrackingNumber { get; set; }

    public string? ExpectedDelivery { get; set; }

    public string? Merchant { get; set; }

    public string? Amount { get; set; }

    public string? Date { get; set; }

    public string? ReservationType { get; set; }

    public string? Time { get; set; }

    public string? Location { get; set; }
}
