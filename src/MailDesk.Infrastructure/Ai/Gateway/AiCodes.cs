using MailDesk.Core.Ai;

namespace MailDesk.Infrastructure.Ai.Gateway;

/// <summary>資料庫中保存的代碼。代碼一經寫入就不再改變；列舉的成員改名時這裡保持原本的代碼。</summary>
internal static class AiCodes
{
    /// <summary>連線測試的用量紀錄使用的動作代碼；它不是使用者的動作。</summary>
    public const string ConnectionTest = "connection_test";

    public static string Action(AiAction action) => action switch
    {
        AiAction.Summarize => "summarize",
        AiAction.Translate => "translate",
        AiAction.ExtractTodos => "extract_todos",
        AiAction.SuggestReplies => "suggest_replies",
        AiAction.AskThread => "ask_thread",
        AiAction.Draft => "draft",
        AiAction.Rewrite => "rewrite",
        AiAction.SuggestSubject => "suggest_subject",
        AiAction.AskMailbox => "ask_mailbox",
        AiAction.NaturalLanguageSearch => "natural_language_search",
        AiAction.SmartTriage => "smart_triage",
        AiAction.DailyBriefing => "daily_briefing",
        AiAction.CustomAction => "custom_action",
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    public static string Priority(AiPriority priority) => priority == AiPriority.Background ? "background" : "interactive";

    public static string State(AiTaskState state) => state switch
    {
        AiTaskState.Queued => "queued",
        AiTaskState.Running => "running",
        AiTaskState.Completed => "completed",
        AiTaskState.Incomplete => "incomplete",
        AiTaskState.Failed => "failed",
        AiTaskState.Cancelled => "cancelled",
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };

    public static AiTaskState ParseState(string code) => code switch
    {
        "queued" => AiTaskState.Queued,
        "running" => AiTaskState.Running,
        "completed" => AiTaskState.Completed,
        "incomplete" => AiTaskState.Incomplete,
        "failed" => AiTaskState.Failed,
        "cancelled" => AiTaskState.Cancelled,
        _ => throw new ArgumentOutOfRangeException(nameof(code)),
    };

    public static string? Finish(AiFinishReason? reason) => reason switch
    {
        null => null,
        AiFinishReason.EndTurn => "end_turn",
        AiFinishReason.ToolUse => "tool_use",
        AiFinishReason.MaxTokens => "max_tokens",
        AiFinishReason.Refusal => "refusal",
        AiFinishReason.ContentFilter => "content_filter",
        _ => "other",
    };
}
