using System.Text.Json.Serialization;

namespace MailDesk.Core.Ai;

/// <summary>
/// AI 的動作。每種動作可以在設定中指定模型設定檔與推理強度（沒有指定時使用預設模型）；
/// 提示詞與它的版本由程式定義，使用者不能修改（自訂動作除外）。
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<AiAction>))]
public enum AiAction
{
    /// <summary>摘要：重點、對方的要求與是否需要處理。</summary>
    Summarize,

    /// <summary>翻譯成另外選的目標語言。</summary>
    Translate,

    /// <summary>擷取待辦。</summary>
    ExtractTodos,

    /// <summary>建議回覆。</summary>
    SuggestReplies,

    /// <summary>針對討論串提問。</summary>
    AskThread,

    /// <summary>依指示起草。</summary>
    Draft,

    /// <summary>改寫選取的文字（潤飾、精簡、擴寫、語氣、翻譯、文法）。</summary>
    Rewrite,

    /// <summary>主旨建議。</summary>
    SuggestSubject,

    /// <summary>「詢問信箱」助手的代理迴圈。</summary>
    AskMailbox,

    /// <summary>自然語言搜尋：把描述轉成查詢語言。</summary>
    NaturalLanguageSearch,

    /// <summary>智慧整理（背景）：一句話的重點與卡片。</summary>
    SmartTriage,

    /// <summary>每日簡報：以今天已有的重點彙整。</summary>
    DailyBriefing,

    /// <summary>使用者自訂的動作。</summary>
    CustomAction,
}

/// <summary>任務與呼叫的優先級。互動優先；背景的工作在同一個供應者有互動的工作等待時不開始。</summary>
public enum AiPriority
{
    /// <summary>使用者正在等待結果。</summary>
    Interactive,

    /// <summary>背景的工作（例如智慧整理）。</summary>
    Background,
}

/// <summary>動作的固定資訊。</summary>
public static class AiActions
{
    /// <summary>全部的動作，依列舉的順序。</summary>
    public static IReadOnlyList<AiAction> All { get; } = Enum.GetValues<AiAction>();

    /// <summary>
    /// 沒有在設定中指定時的推理強度：摘要、翻譯、擷取、主旨、自然語言搜尋與智慧整理是 <see cref="AiEffort.Low"/>，
    /// 其餘是 <see cref="AiEffort.Medium"/>。
    /// </summary>
    public static AiEffort DefaultEffort(AiAction action) => action switch
    {
        AiAction.Summarize or AiAction.Translate or AiAction.ExtractTodos or AiAction.SuggestSubject
            or AiAction.NaturalLanguageSearch or AiAction.SmartTriage => AiEffort.Low,
        _ => AiEffort.Medium,
    };
}
