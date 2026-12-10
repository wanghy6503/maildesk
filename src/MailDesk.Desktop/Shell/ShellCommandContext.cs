using MailDesk.Core.Mailbox;
using MailDesk.Desktop.Compose;
using MailDesk.Desktop.Reminders;
using MailDesk.Desktop.Search;
using MailDesk.Desktop.Snooze;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Calendar;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Contacts;
using MailDesk.Presentation.Folders;
using MailDesk.Presentation.LocalArchive;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Operations;
using MailDesk.Presentation.Startup;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Desktop.Shell;

/// <summary>
/// 命令的工作脈絡：帳號狀態由啟動選項與已載入的帳號決定，作用對象來自工作脈絡（資料夾的作用對象來自
/// <see cref="FolderCommandTargets"/>），郵件操作與復原的其他原因來自 <see cref="MailCommandAvailability"/>，
/// 資料夾與標籤管理的來自 <see cref="FolderCommandStatus"/>，撰寫的來自 <see cref="ComposeShell.Commands"/>，
/// 「儲存這個搜尋」的來自 <see cref="SearchShell.SavedSearches"/>，稍後處理的來自 <see cref="SnoozeShell"/>，提醒的來自 <see cref="ReminderShell"/>，
/// 需要 AI 的命令在 AI 尚未設定時的原因來自 <see cref="IAiAvailability"/>，聯絡人的命令的原因來自 <see cref="ContactsCommands"/>。
/// </summary>
internal sealed class ShellCommandContext(
    StartupOptions options,
    FolderTreeViewModel folders,
    WorkspaceContext workspace,
    MailCommandAvailability mail,
    FolderCommandTargets folderTargets,
    FolderCommandStatus folderStatus,
    ComposeShell compose,
    SearchShell search,
    SnoozeShell snooze,
    ReminderShell reminders,
    IAiAvailability ai,
    LocalArchiveCommands? localArchive = null,
    ContactsViewModel? contacts = null,
    CalendarViewModel? calendar = null) : ICommandContext
{
    public MailAccountState AccountState => options.SampleData
        ? MailAccountState.SampleData
        : folders.HasAccounts ? MailAccountState.Operable : MailAccountState.NoAccounts;

    public CommandTarget? GetTarget(CommandTargetKind kind) => kind switch
    {
        CommandTargetKind.SelectedConversations => Target(kind, workspace.TargetThreads),
        CommandTargetKind.SingleConversation => Target<ThreadId>(kind, workspace.TargetThread is { } thread ? [thread] : []),
        CommandTargetKind.SingleMessage => Target<MessageTarget>(kind, workspace.TargetMessage is { } message ? [message] : []),
        CommandTargetKind.Folder => folderTargets.CommandTarget,
        _ => null,
    };

    /// <remarks>
    /// 行事曆先決定：行事曆的編輯命令與重做，以及工作區是行事曆時的復原（郵件的「沒有可以復原的操作」不能擋住行事曆的復原）。
    /// </remarks>
    public string? FindUnavailableReason(string commandId, CommandTarget? target) =>
        CalendarCommands.TryFindUnavailableReason(calendar, commandId, out string? calendarReason) ? calendarReason
        : mail.FindUnavailableReason(commandId, target)
        ?? folderStatus.FindUnavailableReason(commandId, target)
        ?? compose.Commands.FindUnavailableReason(commandId, target)
        ?? search.SavedSearches.FindUnavailableReason(commandId)
        ?? snooze.FindUnavailableReason(commandId, target)
        ?? reminders.FindUnavailableReason(commandId, target)
        ?? ai.FindUnavailableReason(commandId)
        ?? localArchive?.FindUnavailableReason(commandId, target)
        ?? ContactsCommands.FindUnavailableReason(contacts, commandId);

    private static CommandTarget? Target<T>(CommandTargetKind kind, IReadOnlyList<T> items)
        where T : notnull =>
        items.Count == 0 ? null : new CommandTarget(kind, [.. items.Cast<object>()]);
}
