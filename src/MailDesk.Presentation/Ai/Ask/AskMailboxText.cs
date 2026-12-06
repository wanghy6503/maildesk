using System.Globalization;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Agent;

namespace MailDesk.Presentation.Ai.Ask;

/// <summary>「詢問信箱」的狀態、原因與工具軌跡的文字。軌跡只有工具與項目數，不含任何郵件內容。</summary>
public static class AskMailboxText
{
    private static readonly HashSet<string> KnownTools =
    [
        MailboxToolNames.ListAccounts, MailboxToolNames.ListFolders, MailboxToolNames.SearchMail, MailboxToolNames.CountMail,
        MailboxToolNames.GetThread, MailboxToolNames.GetMessage, MailboxToolNames.ListAttachments, MailboxToolNames.GetAttachmentText,
        MailboxToolNames.GetIdentities, MailboxToolNames.SearchContacts, MailboxToolNames.GetProposalStatus,
        MailboxToolNames.ArchiveThreads, MailboxToolNames.MoveThreads, MailboxToolNames.LabelThreads, MailboxToolNames.MarkThreads,
        MailboxToolNames.SnoozeThreads, MailboxToolNames.CreateDraft, MailboxToolNames.CreateReplyDraft, MailboxToolNames.RequestSend,
    ];

    /// <summary>
    /// 一次工具呼叫的摘要，例如「搜尋：12 個討論串」「提出封存：已建立提案，等你確認」「讀取討論串：找不到或未授權」。
    /// 模型要求了不存在的工具時以「未知的工具」表示，不顯示它給的名稱。
    /// </summary>
    public static string Step(AskMailboxToolStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        bool known = KnownTools.Contains(step.Tool);
        string tool = AskMailboxStrings.Get(known ? "Tool." + step.Tool : "Tool.Unknown");
        string result = step.Outcome switch
        {
            MailboxToolOutcome.Allowed when known && step.Tool is not (MailboxToolNames.ArchiveThreads or MailboxToolNames.MoveThreads
                or MailboxToolNames.LabelThreads or MailboxToolNames.MarkThreads or MailboxToolNames.SnoozeThreads or MailboxToolNames.CreateDraft
                or MailboxToolNames.CreateReplyDraft or MailboxToolNames.RequestSend) =>
                AskMailboxStrings.Format("Count." + step.Tool, step.ItemCount),
            MailboxToolOutcome.ProposalCreated => AskMailboxStrings.Get("Outcome.Proposal"),
            MailboxToolOutcome.Denied => AskMailboxStrings.Get("Outcome.Denied"),
            MailboxToolOutcome.InvalidArguments => AskMailboxStrings.Get("Outcome.Invalid"),
            _ => AskMailboxStrings.Get("Outcome.Error"),
        };
        return AskMailboxStrings.Format("Trace.Step", tool, result);
    }

    /// <summary>狀態的文字：排隊中、執行中（第幾輪）、完成、未完整與原因、失敗與原因、已取消。</summary>
    /// <param name="state">狀態；排隊中涵蓋開啟工作階段（設定、同意的詢問）與第一輪送出之前，執行中以 <paramref name="round"/> 說明第幾輪。</param>
    /// <param name="round">目前的輪次。</param>
    /// <param name="answer">結束時的結果；進行中為 <see langword="null"/>。</param>
    /// <param name="limits">上限（說明未完整的原因）。</param>
    public static string State(AiTaskState state, int round, AskMailboxAnswer? answer, AskMailboxLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        return state switch
        {
            AiTaskState.Queued => AskMailboxStrings.Get("State.Queued"),
            AiTaskState.Running => AskMailboxStrings.Format("State.Running", round),
            AiTaskState.Completed => AskMailboxStrings.Get("State.Completed"),
            AiTaskState.Incomplete => AskMailboxStrings.Format("State.Incomplete", string.Join(CultureInfo.CurrentCulture.TextInfo.ListSeparator + " ", (answer?.Gaps ?? []).Select(gap => Gap(gap, limits)))),
            AiTaskState.Failed => AskMailboxStrings.Format("State.Failed", answer?.Failure is { } failure ? Failure(failure) : AskMailboxStrings.Get("Failure.Unexpected")),
            _ => AskMailboxStrings.Get("State.Cancelled"),
        };
    }

    /// <summary>未完整的原因。</summary>
    public static string Gap(AskMailboxGap gap, AskMailboxLimits limits)
    {
        ArgumentNullException.ThrowIfNull(gap);
        ArgumentNullException.ThrowIfNull(limits);
        return gap.Kind switch
        {
            AskMailboxGapKind.ToolRoundLimit => AskMailboxStrings.Format("Gap.ToolRoundLimit", limits.MaxToolRounds),
            AskMailboxGapKind.TokenLimit => AskMailboxStrings.Format("Gap.TokenLimit", limits.MaxInputTokens.ToString("N0", CultureInfo.CurrentCulture)),
            AskMailboxGapKind.OutputTruncated => AskMailboxStrings.Get("Gap.OutputTruncated"),
            AskMailboxGapKind.UnknownFinish => AskMailboxStrings.Get("Gap.UnknownFinish"),
            _ => gap.Failure is { } failure ? AskMailboxStrings.Format("Gap.InterruptedBecause", Failure(failure)) : AskMailboxStrings.Get("Gap.Interrupted"),
        };
    }

    /// <summary>失敗的原因。</summary>
    public static string Failure(AiFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return AskMailboxStrings.Get("Failure." + failure.Reason.ToString());
    }
}
