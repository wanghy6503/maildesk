using System.Globalization;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Ai.Reading;

/// <summary>閱讀助手的狀態、缺口、標示、語言與用量轉成介面文字。失敗的原因一律經由 <see cref="AiText.Failure"/>，與其他 AI 介面的說法相同。</summary>
public static class AiReadingText
{
    /// <summary>翻譯可以選的目標語言（BCP 47 標籤），依顯示的順序。</summary>
    public static IReadOnlyList<string> TargetLanguages { get; } = ["zh-TW", "en", "ja", "ko", "zh-CN", "fr", "de", "es"];

    /// <summary>介面語言：任何一種中文的介面都是台灣繁體中文，其餘是英文。提示詞要求模型以它回答。</summary>
    public static AiOutputLanguage InterfaceLanguage() =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? AiOutputLanguage.TraditionalChinese : AiOutputLanguage.English;

    /// <summary>
    /// 偵測到的語言就是介面語言：中文的介面包含簡體中文（簡體以本機的台灣繁體顯示處理，不需要送出翻譯），英文的介面只有英文。
    /// </summary>
    public static bool IsInterfaceLanguage(DetectedLanguage language, AiOutputLanguage interfaceLanguage)
    {
        ArgumentNullException.ThrowIfNull(interfaceLanguage);
        return interfaceLanguage.Tag.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
            ? language is DetectedLanguage.TraditionalChinese or DetectedLanguage.SimplifiedChinese
            : language == DetectedLanguage.English;
    }

    /// <summary>目標語言的名稱，例如「英文」。</summary>
    public static string LanguageName(string tag) => AiReadingStrings.Get("Language." + tag);

    /// <summary>偵測到的語言的名稱，例如「英文」。</summary>
    public static string DetectedName(DetectedLanguage language) => AiReadingStrings.Get("Detected." + language);

    /// <summary>動作的名稱，例如「摘要」。</summary>
    public static string Action(AiAction action) => AiReadingStrings.Get("Action." + action);

    /// <summary>範圍的名稱，例如「整串」。</summary>
    public static string Scope(AiReadingScopeKind scope) => AiReadingStrings.Get("Scope." + scope);

    /// <summary>狀態的名稱，例如「排隊中」。</summary>
    public static string Status(AiReadingStatus status) => AiReadingStrings.Get("Status." + status);

    /// <summary>未完整的一個缺口的說明。</summary>
    public static string Gap(AiTaskGap gap, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(gap);
        ArgumentNullException.ThrowIfNull(time);
        return gap.Kind switch
        {
            AiGapKind.OutputTruncated => AiReadingStrings.Get("Gap.OutputTruncated"),
            AiGapKind.UnknownFinish => AiReadingStrings.Get("Gap.UnknownFinish"),
            AiGapKind.Interrupted when gap.Failure is { } failure => AiReadingStrings.Format("Gap.InterruptedBecause", AiText.Failure(failure, time)),
            AiGapKind.Interrupted => AiReadingStrings.Get("Gap.Interrupted"),
            AiGapKind.SegmentFailed when gap.Failure is { } failure => AiReadingStrings.Format("Gap.SegmentFailed", AiText.Failure(failure, time)),
            AiGapKind.SegmentFailed => AiReadingStrings.Format("Gap.SegmentFailed", AiReadingStrings.Get("Problem.Unexpected")),
            AiGapKind.SourceGap when gap.Source is { Kind: AiSourceGapKind.MissingBody } source => AiReadingStrings.Format("Gap.MissingBody", source.Messages.Count),
            AiGapKind.SourceGap when gap.Source is { } source => AiReadingStrings.Format("Gap.InputTruncated", source.Messages.Count),
            _ => AiReadingStrings.Get("Gap.SourceChanged"),
        };
    }

    /// <summary>取消的原因。</summary>
    public static string Cancel(AiCancelReason? reason) =>
        AiReadingStrings.Get(reason == AiCancelReason.ApplicationExited ? "Cancel.ApplicationExited" : "Cancel.User");

    /// <summary>範圍無法建構的原因。</summary>
    public static string Problem(AiReadingProblem problem) => AiReadingStrings.Get("Problem." + problem);

    /// <summary>後處理的標示，依列舉的順序；沒有任何標示時是空的。</summary>
    public static IReadOnlyList<string> Marks(AiItemMarks marks) =>
    [
        .. Enum.GetValues<AiItemMarks>()
            .Where(mark => mark != AiItemMarks.None && marks.HasFlag(mark))
            .Select(mark => AiReadingStrings.Get("Mark." + mark)),
    ];

    /// <summary>建議回覆的語氣。</summary>
    public static string Tone(AiReplyTone tone) => AiReadingStrings.Get("Reply.Tone." + tone);

    /// <summary>是否需要處理。</summary>
    public static string NeedsAction(AiNeedsAction needsAction) => AiReadingStrings.Get("Summary.NeedsAction." + needsAction);

    /// <summary>寄件者的名稱；沒有名稱時是位址。</summary>
    public static string Sender(EmailAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return string.IsNullOrWhiteSpace(address.DisplayName) ? address.Address : address.DisplayName.Trim();
    }

    /// <summary>token 數：輸入與輸出都已知時列出，否則是「token 數未知」。</summary>
    public static string Tokens(AiUsageTotals usage)
    {
        ArgumentNullException.ThrowIfNull(usage);
        return usage is { InputTokens: { } input, OutputTokens: { } output }
            ? AiReadingStrings.Format("Footer.Tokens", AiText.Tokens(input), AiText.Tokens(output))
            : AiReadingStrings.Get("Footer.TokensUnknown");
    }

    /// <summary>費用：已知時以美元表示，未知時一律是「費用未知」，不是零。</summary>
    public static string Cost(AiUsageTotals usage)
    {
        ArgumentNullException.ThrowIfNull(usage);
        return usage.CostUsd is { } cost ? AiText.Cost(cost) : AiReadingStrings.Get("Footer.CostUnknown");
    }
}
