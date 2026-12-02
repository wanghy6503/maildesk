using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Startup;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Desktop.Shell;

/// <summary>
/// 命令的工作脈絡：帳號狀態由啟動選項與已載入的帳號決定，作用對象來自工作脈絡。
/// </summary>
internal sealed class ShellCommandContext(StartupOptions options, FolderTreeViewModel folders, WorkspaceContext workspace) : ICommandContext
{
    public MailAccountState AccountState => options.SampleData
        ? MailAccountState.SampleData
        : folders.HasAccounts ? MailAccountState.Operable : MailAccountState.NoAccounts;

    public CommandTarget? GetTarget(CommandTargetKind kind) => kind switch
    {
        CommandTargetKind.SelectedConversations => Target(kind, workspace.TargetThreads),
        CommandTargetKind.SingleConversation => Target<ThreadId>(kind, workspace.TargetThread is { } thread ? [thread] : []),
        CommandTargetKind.SingleMessage => Target<MessageTarget>(kind, workspace.TargetMessage is { } message ? [message] : []),
        CommandTargetKind.Folder => Target<FolderId>(kind, workspace.TargetFolder is { } folder ? [folder] : []),
        _ => null,
    };

    private static CommandTarget? Target<T>(CommandTargetKind kind, IReadOnlyList<T> items)
        where T : notnull =>
        items.Count == 0 ? null : new CommandTarget(kind, [.. items.Cast<object>()]);
}
