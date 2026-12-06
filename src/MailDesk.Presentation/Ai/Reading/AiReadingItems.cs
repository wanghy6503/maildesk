using System.Globalization;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Ai.Reading;

/// <summary>一次閱讀動作的呼叫內容；重試與重新執行以它再準備一次。</summary>
/// <param name="Action">動作。</param>
/// <param name="Scope">範圍（建立時的討論串、郵件或選取的文字）。</param>
/// <param name="Options">輸出語言、模型與是否先查快取。</param>
/// <param name="Question">提問的問題；其他動作為 <see langword="null"/>。</param>
/// <param name="History">同一個討論串先前的問答（提問才使用）。</param>
public sealed record AiReadingInvocation(
    Core.Ai.AiAction Action,
    AiReadingScope Scope,
    AiReadingOptions Options,
    string? Question,
    IReadOnlyList<AiThreadExchange> History)
{
    /// <summary>
    /// 自訂動作（<see cref="Action"/> 是 <see cref="Core.Ai.AiAction.CustomAction"/> 時）：執行時的內容，重試與重新執行沿用它；
    /// 內建的動作為 <see langword="null"/>。
    /// </summary>
    public Core.Ai.AiCustomAction? Custom { get; init; }
}

/// <summary>呈現元件對一個來源引用的解析（介面層把它轉成呈現元件的標籤）。</summary>
/// <param name="Label">標籤的文字（來源代號）。</param>
/// <param name="IsValid">這次輸入中有這個代號。</param>
/// <param name="Message">有效的引用所指的郵件；無效時為 <see langword="null"/>。</param>
/// <param name="Description">寄件者與時間；無效時為 <see langword="null"/>。</param>
public sealed record AiCitationInfo(string Label, bool IsValid, MessageId? Message, string? Description);

/// <summary>來源代號的辨識與正規化，與後處理的規則相同：<c>[m2]</c>、<c>[m1, m3]</c>、<c>[m1#2]</c>，分段的後綴與前導的零去掉。</summary>
public static partial class AiReadingCitations
{
    /// <summary>自由文字中以方括號引用的代號；群組 <c>token</c> 的每一次擷取是一個代號。</summary>
    public static Regex Pattern => BracketedCodes();

    /// <summary>代號的正規形式（例如 <c>M01#2</c> 成為 <c>m1</c>）；不是代號時為 <see langword="null"/>。</summary>
    public static string? Normalize(string? token)
    {
        Match match = Code().Match((token ?? string.Empty).Trim());
        return match.Success
            ? "m" + int.Parse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)
            : null;
    }

    [GeneratedRegex(@"\[\s*(?<token>[mM]\d{1,6}(?:#\d{1,4})?)(?:\s*[,\uFF0C\u3001;]\s*(?<token>[mM]\d{1,6}(?:#\d{1,4})?))*\s*\]", RegexOptions.CultureInvariant)]
    private static partial Regex BracketedCodes();

    [GeneratedRegex(@"^[mM](\d{1,6})(?:#\d{1,4})?$", RegexOptions.CultureInvariant)]
    private static partial Regex Code();
}

/// <summary>來源清單的一列：代號、寄件者與時間；按下時在閱讀區選到那封郵件。</summary>
public sealed class AiSourceItemViewModel
{
    internal AiSourceItemViewModel(string code, MessageId message, string sender, string time, Action<MessageId> reveal)
    {
        Code = code;
        Message = message;
        Sender = sender;
        TimeText = time;
        Description = AiReadingStrings.Format("Source.Description", sender, time);
        RevealName = AiReadingStrings.Format("Source.RevealName", code, sender, time);
        RevealCommand = new RelayCommand(() => reveal(message));
    }

    public string Code { get; }

    public MessageId Message { get; }

    public string Sender { get; }

    public string TimeText { get; }

    /// <summary>「寄件者，時間」：來源標籤的工具提示。</summary>
    public string Description { get; }

    /// <summary>輔助技術的名稱：「前往 m1：寄件者，時間」。</summary>
    public string RevealName { get; }

    public IRelayCommand RevealCommand { get; }
}

/// <summary>結果項目上的來源標籤：按下時在閱讀區選到那封郵件。</summary>
/// <param name="Code">代號。</param>
/// <param name="Description">寄件者與時間。</param>
/// <param name="RevealCommand">選到那封郵件。</param>
public sealed record AiSourceTagViewModel(string Code, string Description, IRelayCommand RevealCommand);

/// <summary>帶來源的一段文字（摘要的重點與要求）。模型的文字以純文字呈現。</summary>
/// <param name="Text">文字。</param>
/// <param name="Sources">有效的來源。</param>
/// <param name="Marks">後處理的標示（來源無效、沒有來源）。</param>
public sealed record AiSourcedItemViewModel(string Text, IReadOnlyList<AiSourceTagViewModel> Sources, IReadOnlyList<string> Marks)
{
    public bool HasMarks => Marks.Count > 0;

    public string MarksText => string.Join(AiStrings.Get("ListSeparator"), Marks);
}

/// <summary>擷取的一項待辦。</summary>
public sealed class AiTodoItemViewModel
{
    internal AiTodoItemViewModel(AiTodoItem item, IReadOnlyList<AiSourceTagViewModel> sources, bool canSnooze, Action<DateOnly?> snooze)
    {
        Task = item.Task;
        OwnerText = item.Owner is { Length: > 0 } owner ? AiReadingStrings.Format("Todo.Owner", owner) : null;
        Due = item.Due;
        DueText = item.Due is { } due
            ? item.DueText is { Length: > 0 } original
                ? AiReadingStrings.Format("Todo.DueWithText", due.ToString("D", CultureInfo.CurrentCulture), original)
                : AiReadingStrings.Format("Todo.Due", due.ToString("D", CultureInfo.CurrentCulture))
            : AiReadingStrings.Get("Todo.NoDue");
        QuoteText = item.Quote is { Length: > 0 } quote ? AiReadingStrings.Format("Todo.Quote", quote) : null;
        Sources = sources;
        Marks = AiReadingText.Marks(item.Marks);
        CanSnooze = canSnooze;
        SnoozeText = AiReadingStrings.Get(item.Due is null ? "Todo.SnoozeChoose" : "Todo.Snooze");
        SnoozeCommand = new RelayCommand(() => snooze(item.Due), () => CanSnooze);
    }

    public string Task { get; }

    public string? OwnerText { get; }

    /// <summary>以郵件的日期為基準解析、確定到日的期限；沒有時是「未提供明確日期」。</summary>
    public DateOnly? Due { get; }

    public string DueText { get; }

    public string? QuoteText { get; }

    public IReadOnlyList<AiSourceTagViewModel> Sources { get; }

    public IReadOnlyList<string> Marks { get; }

    public bool HasMarks => Marks.Count > 0;

    public string MarksText => string.Join(AiStrings.Get("ListSeparator"), Marks);

    /// <summary>有稍後處理的服務。</summary>
    public bool CanSnooze { get; }

    /// <summary>有期限時是「稍後處理到期限」，沒有時是「稍後處理…」（由使用者選時間）。</summary>
    public string SnoozeText { get; }

    /// <summary>開啟稍後處理的時間選擇器並預先填入期限；確認之後才執行。</summary>
    public IRelayCommand SnoozeCommand { get; }
}

/// <summary>一則建議回覆。</summary>
public sealed class AiReplySuggestionViewModel
{
    internal AiReplySuggestionViewModel(AiReplySuggestion reply, bool canInsert, Func<string, Task> insert, Action<string> copy)
    {
        ToneText = AiReadingText.Tone(reply.Tone);
        Body = reply.Body;
        CanInsert = canInsert;
        InsertCommand = new AsyncRelayCommand(() => insert(reply.Body), () => CanInsert);
        CopyCommand = new RelayCommand(() => copy(reply.Body));
    }

    public string ToneText { get; }

    /// <summary>內文（純文字）。</summary>
    public string Body { get; }

    public bool CanInsert { get; }

    /// <summary>開啟回覆並放入內文，等同使用者貼上。</summary>
    public IAsyncRelayCommand InsertCommand { get; }

    public IRelayCommand CopyCommand { get; }
}

/// <summary>翻譯的一段：原文與翻譯並列。</summary>
/// <param name="Original">原文的段落。</param>
/// <param name="Translated">翻譯的段落。</param>
public sealed record AiTranslationPairViewModel(string Original, string Translated);

/// <summary>一封郵件的翻譯，逐段與原文對照；段落數不同時整段對照並說明。</summary>
/// <param name="Code">代號。</param>
/// <param name="Header">代號、寄件者與時間。</param>
/// <param name="Pairs">段落。</param>
/// <param name="Note">段落數不同時的說明；其他時候為 <see langword="null"/>。</param>
public sealed record AiTranslationViewModel(string Code, string Header, IReadOnlyList<AiTranslationPairViewModel> Pairs, string? Note);
