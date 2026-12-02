using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Shell;

/// <summary>把焦點、導覽、清單與閱讀的命令綁定到工作脈絡。</summary>
public static class WorkspaceCommandBindings
{
    /// <param name="registry">命令登錄表。</param>
    /// <param name="workspace">工作脈絡。</param>
    /// <param name="shell">外殼的版面狀態；上下頁的命令需要清單一頁的列數。</param>
    public static void Bind(CommandRegistry registry, WorkspaceContext workspace, ShellViewModel shell)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(shell);

        FocusRegions focus = workspace.Focus;
        registry.Bind(CommandIds.FocusSearch, _ => focus.MoveTo(FocusRegion.TitleSearch));
        registry.Bind(CommandIds.FocusNextRegion, _ => focus.MoveNext());
        registry.Bind(CommandIds.FocusPreviousRegion, _ => focus.MovePrevious());
        registry.Bind(CommandIds.FocusNavigation, _ => focus.MoveTo(FocusRegion.Navigation));
        registry.Bind(CommandIds.FocusList, _ => focus.MoveTo(FocusRegion.List));
        registry.Bind(CommandIds.FocusReading, _ => focus.MoveTo(FocusRegion.Reading));

        registry.Bind(CommandIds.GoToInbox, _ => workspace.NavigateTo(new MailboxView(MailboxViewKind.UnifiedInbox)));
        registry.Bind(CommandIds.GoToStarred, _ => workspace.NavigateTo(new MailboxView(MailboxViewKind.Starred)));
        registry.Bind(CommandIds.GoToDrafts, _ => workspace.NavigateTo(new MailboxView(MailboxViewKind.Drafts)));
        registry.Bind(CommandIds.GoToSent, _ => workspace.NavigateTo(new MailboxView(MailboxViewKind.Sent)));

        registry.Bind(CommandIds.ListSelectNext, _ => workspace.SelectNext());
        registry.Bind(CommandIds.ListSelectPrevious, _ => workspace.SelectPrevious());
        registry.Bind(CommandIds.ListExtendNext, _ => workspace.ExtendNext());
        registry.Bind(CommandIds.ListExtendPrevious, _ => workspace.ExtendPrevious());
        registry.Bind(CommandIds.ListMoveLeadNext, _ => workspace.MoveLeadNext());
        registry.Bind(CommandIds.ListMoveLeadPrevious, _ => workspace.MoveLeadPrevious());
        registry.Bind(CommandIds.ListToggleLead, _ => workspace.ToggleLead());
        registry.Bind(CommandIds.ListSelectFirst, _ => workspace.SelectFirst());
        registry.Bind(CommandIds.ListSelectLast, _ => workspace.SelectLast());
        registry.Bind(CommandIds.ListPageUp, _ => workspace.PageUp(shell.RowsPerPage));
        registry.Bind(CommandIds.ListPageDown, _ => workspace.PageDown(shell.RowsPerPage));
        registry.Bind(CommandIds.ListExtendToFirst, _ => workspace.SelectFirst(extend: true));
        registry.Bind(CommandIds.ListExtendToLast, _ => workspace.SelectLast(extend: true));
        registry.Bind(CommandIds.ListSelectAll, _ => workspace.SelectAll());
        registry.Bind(CommandIds.ListOpen, _ => workspace.Open());
        registry.Bind(CommandIds.ListFilterAll, _ => workspace.ApplyFilter(ThreadFilter.All));
        registry.Bind(CommandIds.ListFilterUnread, _ => workspace.ApplyFilter(ThreadFilter.Unread));
        registry.Bind(CommandIds.ListFilterStarred, _ => workspace.ApplyFilter(ThreadFilter.Starred));
        registry.Bind(CommandIds.ListFilterAttachments, _ => workspace.ApplyFilter(ThreadFilter.HasAttachments));

        registry.Bind(CommandIds.ReadingNextConversation, _ => workspace.NextConversation());
        registry.Bind(CommandIds.ReadingPreviousConversation, _ => workspace.PreviousConversation());
    }
}
