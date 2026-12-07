using MailDesk.Core.Mailbox;
using MailDesk.Presentation.ActivityDetails;
using MailDesk.Presentation.Launch;
using MailDesk.Presentation.Reading;

namespace MailDesk.Presentation.Notifications;

/// <summary>
/// <see cref="INotificationNavigation"/> 的實作：先把主視窗帶到前面（它可能隱藏在系統匣），
/// 再切到收件匣並選取討論串；討論串已經不在收件匣時改為開啟獨立閱讀視窗。
/// </summary>
/// <remarks>只能在介面執行緒上使用。</remarks>
public sealed class NotificationNavigation : INotificationNavigation
{
    private readonly ILaunchShell _shell;
    private readonly ActivityNavigation _navigation;
    private readonly StandaloneReaderWindows _readers;

    /// <param name="shell">主視窗的操作；隱藏在系統匣時用它顯示並帶到前面。</param>
    /// <param name="navigation">切到檢視並選取討論串。</param>
    /// <param name="readers">獨立閱讀視窗。</param>
    public NotificationNavigation(ILaunchShell shell, ActivityNavigation navigation, StandaloneReaderWindows readers)
    {
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(navigation);
        ArgumentNullException.ThrowIfNull(readers);
        _shell = shell;
        _navigation = navigation;
        _readers = readers;
    }

    public Task OpenThreadAsync(MailboxView inbox, ThreadId thread, bool inInbox, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(inbox);
        _shell.BringMainWindowToFront();
        if (!inInbox)
        {
            _readers.Open(thread);
            return Task.CompletedTask;
        }

        return _navigation.ShowAsync(inbox, [thread], cancellationToken);
    }

    public Task OpenUnifiedInboxAsync(CancellationToken cancellationToken)
    {
        _shell.BringMainWindowToFront();
        return _navigation.ShowAsync(new MailboxView(MailboxViewKind.UnifiedInbox), [], cancellationToken);
    }
}
