using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;

namespace MailDesk.Presentation.Notifications;

/// <summary>
/// 通知上的動作：經既有的郵件命令執行，來源是通知，因此出現在活動明細，而且可以復原。
/// 「標為已讀」與「封存」的來源範圍是收件匣，和規則的動作一樣，所以封存處理的是收件匣中的副本。
/// </summary>
/// <remarks>只能在介面執行緒上呼叫。寫入失敗時例外傳給呼叫端。</remarks>
public sealed class NotificationActionRunner
{
    /// <summary>通知的動作的來源範圍是收件匣。</summary>
    private static readonly MailboxView InboxScope = new(MailboxViewKind.UnifiedInbox);

    private readonly IMailOperations _operations;
    private readonly IUndoHistory _undo;
    private readonly INotificationNavigation _navigation;

    /// <param name="operations">郵件操作的入口。</param>
    /// <param name="undo">復原堆疊；動作完成後加入一個項目，使用者因此可以復原。</param>
    /// <param name="navigation">按通知之後的導覽。</param>
    public NotificationActionRunner(IMailOperations operations, IUndoHistory undo, INotificationNavigation navigation)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(undo);
        ArgumentNullException.ThrowIfNull(navigation);
        _operations = operations;
        _undo = undo;
        _navigation = navigation;
    }

    /// <summary>
    /// 執行通知上的一個動作。
    /// </summary>
    /// <param name="notification">通知。</param>
    /// <param name="action">動作的識別字；不認得的識別字不做任何事。</param>
    /// <param name="threadIsInInbox">
    /// 討論串目前還在收件匣（開啟時決定切到收件匣還是開獨立閱讀視窗）；合併的通知不使用。
    /// </param>
    /// <param name="cancellationToken">取消。</param>
    public async Task RunAsync(NewMailNotification notification, string action, bool threadIsInInbox, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);
        ArgumentException.ThrowIfNullOrEmpty(action);
        if (notification.IsMerged)
        {
            if (action == NotificationActions.Open)
            {
                await _navigation.OpenUnifiedInboxAsync(cancellationToken);
            }

            return;
        }

        ThreadId thread = notification.Thread!.Value;
        if (action == NotificationActions.Open)
        {
            await _navigation.OpenThreadAsync(notification.Inbox!, thread, threadIsInInbox, cancellationToken);
            return;
        }

        MailActionKind? kind = action switch
        {
            NotificationActions.MarkRead => MailActionKind.MarkRead,
            NotificationActions.Archive => MailActionKind.Archive,
            _ => null,
        };
        if (kind is not MailActionKind value)
        {
            return;
        }

        OperationOutcome outcome = await _operations.PerformAsync(
            new MailAction(value),
            InboxScope,
            [thread],
            OperationSource.Notification,
            cancellationToken);
        _undo.Push(value, outcome);
    }
}
