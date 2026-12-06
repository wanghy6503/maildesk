using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Access;

namespace MailDesk.Presentation.Ai.Ask;

/// <summary>助手能不能提問。</summary>
public enum AskMailboxReadinessState
{
    /// <summary>AI 尚未設定：沒有可用的模型設定檔，或它的供應者不存在、端點無法使用。</summary>
    NotConfigured,

    /// <summary>「詢問信箱」使用的模型設定檔沒有宣告工具呼叫。</summary>
    NoToolUse,

    /// <summary>助手的授權沒有開放任何帳號。</summary>
    NoAccess,

    /// <summary>可以提問。</summary>
    Ready,
}

/// <summary>
/// 助手的可用性判斷：只看設定與授權，不送出任何請求。依序檢查 AI 是否已設定、「詢問信箱」的模型是否宣告工具呼叫、
/// 授權是否開放了任何帳號。這是助手自己的最小判斷；AI 功能共用的可用性規則提供之後，以它取代前兩項。
/// </summary>
public static class AskMailboxReadiness
{
    public static AskMailboxReadinessState Evaluate(AiSettings settings, MailboxGrant grant)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(grant);
        if (!settings.IsConfigured
            || settings.ModelFor(AiAction.AskMailbox) is not { } model
            || settings.FindProvider(model.Provider)?.Endpoint is null)
        {
            return AskMailboxReadinessState.NotConfigured;
        }

        if (!model.Capabilities.HasFlag(AiModelCapabilities.ToolUse))
        {
            return AskMailboxReadinessState.NoToolUse;
        }

        return grant.Accounts.Count == 0 ? AskMailboxReadinessState.NoAccess : AskMailboxReadinessState.Ready;
    }
}
