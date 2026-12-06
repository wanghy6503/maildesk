using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Ai.Ask;

/// <summary>
/// 開啟引用的討論串：離開助手、回到郵件的工作區並選到它。先回到原本的檢視（不重新載入），討論串在那裡已載入時直接選取；
/// 否則切到所有帳號的「所有郵件」，等第一批載入之後選取；仍然找不到時（例如不在第一批，或只在垃圾桶或垃圾郵件中）
/// 以 <c>openElsewhere</c> 開啟（桌面程式在獨立的閱讀視窗中開啟）。只能在介面執行緒上呼叫。
/// </summary>
/// <param name="workspace">工作脈絡。</param>
/// <param name="showThreads">切到檢視、等第一批載入並選取其中找得到的討論串（活動明細的「顯示郵件」使用同一個做法）。</param>
/// <param name="openElsewhere">工作區中找不到時的開啟方式。</param>
public sealed class AskMailboxNavigation(
    WorkspaceContext workspace,
    Func<MailboxView, IReadOnlyList<ThreadId>, CancellationToken, Task> showThreads,
    Action<ThreadId> openElsewhere)
{
    public async Task OpenAsync(ThreadId thread, CancellationToken cancellationToken)
    {
        workspace.NavigateTo(workspace.CurrentView);
        if (workspace.Items.Contains(thread))
        {
            workspace.Click(thread);
            workspace.Focus.MoveTo(FocusRegion.List);
            return;
        }

        await showThreads(new MailboxView(MailboxViewKind.AllMail), [thread], cancellationToken).ConfigureAwait(true);
        if (!workspace.SelectedThreads.Contains(thread))
        {
            openElsewhere(thread);
        }
    }
}

/// <summary>「詢問信箱」的命令綁定。</summary>
public static class AskMailboxCommands
{
    /// <summary>
    /// 綁定 <c>ai.ask.open</c>：以助手取代清單與閱讀區。沒有助手（以範例資料啟動，沒有郵件資料庫）時以
    /// <paramref name="showUnavailableReason"/> 說明原因，命令仍有執行者。
    /// </summary>
    /// <param name="registry">命令登錄表。</param>
    /// <param name="assistant">助手；以範例資料啟動時為 <see langword="null"/>。</param>
    /// <param name="showUnavailableReason">說明命令不可用的原因（短暫通知）。</param>
    public static void Bind(CommandRegistry registry, AskMailboxViewModel? assistant, Action<string> showUnavailableReason)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(showUnavailableReason);
        registry.Bind(CommandIds.AiAskOpen, _ =>
        {
            if (assistant is null)
            {
                showUnavailableReason(AskMailboxStrings.Get("Unavailable"));
                return;
            }

            assistant.Open();
        });
    }
}
