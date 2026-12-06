using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Ai.Reading;

/// <summary>確定性的後處理對一個項目留下的標示；介面以它說明項目的可信程度。</summary>
[Flags]
public enum AiItemMarks
{
    None = 0,

    /// <summary>模型引用了這次輸入中沒有的代號，那些代號已被移除（來源無效）。</summary>
    InvalidSourceRemoved = 1,

    /// <summary>項目沒有任何有效的來源（沒有來源）。</summary>
    NoSource = 2,

    /// <summary>引用的原文在所引用郵件的原文中找不到（原文中找不到）。</summary>
    QuoteNotFound = 4,

    /// <summary>模型給了期限，但它不在原文中或無法確定到日：期限是空值（未提供明確日期）。</summary>
    DueNotResolved = 8,

    /// <summary>模型給了負責人，但它不在原文中：負責人是空值。</summary>
    OwnerNotFound = 16,
}

/// <summary>對回郵件的一個來源代號。</summary>
/// <param name="Code">代號（分段的代號已正規化成郵件的代號，例如 <c>m1#2</c> 成為 <c>m1</c>）。</param>
/// <param name="Message">郵件。</param>
public sealed record AiCitation(string Code, MessageId Message);

/// <summary>帶來源的一段文字（摘要的重點與要求）。</summary>
/// <param name="Text">模型的文字（不可信的資料，以文字呈現）。</param>
/// <param name="Sources">有效的來源，依模型列出的順序、不重複。</param>
/// <param name="Marks">後處理的標示。</param>
public sealed record AiSourcedText(string Text, IReadOnlyList<AiCitation> Sources, AiItemMarks Marks);

/// <summary>是否需要使用者處理。</summary>
public enum AiNeedsAction
{
    Yes,
    No,
    Unclear,
}

/// <summary>摘要。</summary>
/// <param name="Points">重點。</param>
/// <param name="Asks">對方的要求。</param>
/// <param name="NeedsAction">是否需要處理。</param>
/// <param name="Reason">判斷的理由。</param>
public sealed record AiSummaryResult(IReadOnlyList<AiSourcedText> Points, IReadOnlyList<AiSourcedText> Asks, AiNeedsAction NeedsAction, string Reason);

/// <summary>
/// 擷取的一項待辦。未知的值是空值，不產生任何可以直接執行的項目：例如沒有 <see cref="Due"/> 時不能直接「稍後處理到期限」，
/// 從待辦建立的稍後處理一律是提案（時間可以先修改再確認）。
/// </summary>
/// <param name="Task">待辦。</param>
/// <param name="Owner">負責人（名稱或位址）；不在原文中或模型沒有給時為 <see langword="null"/>。</param>
/// <param name="DueText">期限的原文；不在原文中或模型沒有給時為 <see langword="null"/>。</param>
/// <param name="Due">以來源郵件的日期為基準解析、確定到日的期限；無法確定時為 <see langword="null"/>（未提供明確日期）。</param>
/// <param name="Quote">模型引用的原文；找不到時仍保留文字，並標示 <see cref="AiItemMarks.QuoteNotFound"/>。</param>
/// <param name="Sources">有效的來源。</param>
/// <param name="Marks">後處理的標示。</param>
public sealed record AiTodoItem(string Task, string? Owner, string? DueText, DateOnly? Due, string Quote, IReadOnlyList<AiCitation> Sources, AiItemMarks Marks);

/// <summary>擷取的待辦。</summary>
public sealed record AiTodoResult(IReadOnlyList<AiTodoItem> Items);

/// <summary>建議回覆的語氣。</summary>
public enum AiReplyTone
{
    Formal,
    Friendly,
    Direct,
}

/// <summary>一則建議回覆。</summary>
/// <param name="Tone">語氣。</param>
/// <param name="Body">內文（純文字）；放進回覆草稿等同使用者貼上。</param>
public sealed record AiReplySuggestion(AiReplyTone Tone, string Body);

/// <summary>建議回覆。</summary>
public sealed record AiReplySuggestionsResult(IReadOnlyList<AiReplySuggestion> Replies);

/// <summary>一封郵件的翻譯，逐段與原文對照。</summary>
/// <param name="Code">郵件的代號。</param>
/// <param name="Message">郵件。</param>
/// <param name="SourceParagraphs">送出的原文段落（以空行分段）。</param>
/// <param name="TranslatedParagraphs">翻譯的段落（以空行分段）。</param>
public sealed record AiTranslatedMessage(string Code, MessageId Message, IReadOnlyList<string> SourceParagraphs, IReadOnlyList<string> TranslatedParagraphs)
{
    /// <summary>段落數相同，可以逐段對照；否則介面把翻譯整段放在原文之後。</summary>
    public bool Aligned => SourceParagraphs.Count == TranslatedParagraphs.Count;
}

/// <summary>翻譯（純文字，不含 HTML）。</summary>
/// <param name="Messages">依送出的順序，每封郵件一項；模型沒有輸出某封郵件時沒有那一項。</param>
public sealed record AiTranslationResult(IReadOnlyList<AiTranslatedMessage> Messages);

/// <summary>針對討論串提問的回答。</summary>
/// <param name="Text">回答（受限的 Markdown，不可信的資料）；文字中以 <c>[m1]</c> 的形式引用來源。</param>
/// <param name="Citations">文字中有效的引用，依出現的順序、不重複。</param>
/// <param name="InvalidCitations">文字中出現、但不是這次輸入的代號（介面標示為無效，不連結到任何郵件）。</param>
public sealed record AiThreadAnswer(string Text, IReadOnlyList<AiCitation> Citations, IReadOnlyList<string> InvalidCitations);
