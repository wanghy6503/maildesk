using MailDesk.Core.Mailbox;
using MailDesk.Core.Notifications;
using MailDesk.Core.Operations;
using MailDesk.Core.Restore;
using MailDesk.Presentation.Notifications;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Shell;

namespace MailDesk.Presentation.Tests.Notifications;

/// <summary>
/// 新郵件通知的協調者：等一秒讓規則先處理、把同一批合併、郵件不再符合時移除通知、按通知執行動作，
/// 以及結束時移除通知中心裡的所有通知。
/// </summary>
public sealed class NewMailNotifierTests : IDisposable
{
    private readonly FakeNewMailWatch _watch = new();
    private readonly FakeNotificationPresenter _presenter = new();
    private readonly FakeNotificationTextConversion _conversion = new();
    private readonly RecordingNotificationNavigation _navigation = new();
    private readonly RecordingMailOperations _operations = new();
    private readonly RecordingUndoHistory _undo = new();
    private readonly FakeRestoreHold _hold = new();
    private readonly FakeTime _time = new();
    private readonly InMemorySettingsStore _store = new();
    private readonly NotificationSettingsService _settings;
    private readonly List<Exception> _failures = [];
    private readonly NewMailNotifier _notifier;

    public NewMailNotifierTests()
    {
        _settings = new NotificationSettingsService(_store);
        _notifier = new NewMailNotifier(new NewMailNotifierServices(
            _watch,
            _presenter,
            _settings,
            _conversion,
            new NotificationActionRunner(_operations, _undo, _navigation),
            _hold,
            IsSuppressed: false,
            _time,
            new InlineSynchronizationContext(),
            _failures.Add));
    }

    public void Dispose() => _notifier.Dispose();

    [Fact]
    public void Nothing_is_shown_until_the_second_that_lets_the_rules_run_first_has_passed()
    {
        _notifier.Start();
        _watch.Arrive(NotificationFacts.New());

        Assert.Empty(_presenter.Shown);

        _time.Advance(NewMailNotificationPolicy.ArrivalDelay);

        Assert.Equal(["m1"], _presenter.Shown.Select(notification => notification.Tag));
        Assert.Empty(_failures);
    }

    [Fact]
    public void A_message_the_rules_moved_out_of_the_inbox_within_that_second_is_not_notified()
    {
        _notifier.Start();
        NewMailFacts arrived = NotificationFacts.New();
        _watch.Arrive(arrived);
        _watch.Update(arrived with { IsInInbox = false });

        _time.Advance(NewMailNotificationPolicy.ArrivalDelay);

        Assert.Empty(_presenter.Shown);
    }

    [Fact]
    public void A_message_the_rules_marked_as_read_within_that_second_is_not_notified()
    {
        _notifier.Start();
        NewMailFacts arrived = NotificationFacts.New();
        _watch.Arrive(arrived);
        _watch.Update(arrived with { IsUnread = false });

        _time.Advance(NewMailNotificationPolicy.ArrivalDelay);

        Assert.Empty(_presenter.Shown);
    }

    [Fact]
    public void Everything_that_arrives_within_that_second_is_decided_together()
    {
        _notifier.Start();
        _watch.Arrive(NotificationFacts.New(message: 1, thread: 101));
        _time.Advance(TimeSpan.FromMilliseconds(500));
        _watch.Arrive([.. Enumerable.Range(2, 4).Select(index => NotificationFacts.New(message: index, thread: 100 + index))]);

        _time.Advance(TimeSpan.FromMilliseconds(500));

        NewMailNotification merged = Assert.Single(_presenter.Shown);
        Assert.True(merged.IsMerged);
        Assert.Equal(5, merged.Messages.Count);
    }

    [Fact]
    public void A_message_that_arrives_after_that_second_starts_its_own_window()
    {
        _notifier.Start();
        _watch.Arrive(NotificationFacts.New(message: 1, thread: 101));
        _time.Advance(NewMailNotificationPolicy.ArrivalDelay);
        _watch.Arrive(NotificationFacts.New(message: 2, thread: 102));

        Assert.Equal(["m1"], _presenter.Shown.Select(notification => notification.Tag));

        _time.Advance(NewMailNotificationPolicy.ArrivalDelay);

        Assert.Equal(["m1", "m2"], _presenter.Shown.Select(notification => notification.Tag));
    }

    [Fact]
    public void Nothing_is_shown_during_the_hold_after_a_restore()
    {
        _hold.State = new RestoreHoldState(true, null, null, null);
        _notifier.Start();
        _watch.Arrive(NotificationFacts.New());

        _time.Advance(NewMailNotificationPolicy.ArrivalDelay);

        Assert.Empty(_presenter.Shown);
    }

    [Fact]
    public void Reading_the_message_removes_its_notification()
    {
        NewMailFacts arrived = Shown();

        _watch.Update(arrived with { IsUnread = false });
        _watch.Change();

        Assert.Equal(["m1"], _presenter.Removed);
        Assert.Empty(_notifier.Shown);
    }

    [Fact]
    public void Moving_the_message_out_of_the_inbox_removes_its_notification()
    {
        NewMailFacts arrived = Shown();

        _watch.Update(arrived with { IsInInbox = false });
        _watch.Change();

        Assert.Equal(["m1"], _presenter.Removed);
    }

    [Fact]
    public void Deleting_the_message_removes_its_notification()
    {
        NewMailFacts arrived = Shown();

        _watch.Forget(arrived);
        _watch.Change();

        Assert.Equal(["m1"], _presenter.Removed);
    }

    [Fact]
    public void A_merged_notification_is_removed_only_once_every_message_in_it_has_been_read()
    {
        _notifier.Start();
        NewMailFacts[] arrived = [.. Enumerable.Range(1, 5).Select(index => NotificationFacts.New(message: index, thread: 100 + index))];
        _watch.Arrive(arrived);
        _time.Advance(NewMailNotificationPolicy.ArrivalDelay);
        Assert.Single(_presenter.Shown);

        _watch.Update([.. arrived.Take(4).Select(facts => facts with { IsUnread = false })]);
        _watch.Change();
        Assert.Empty(_presenter.Removed);

        _watch.Update(arrived[4] with { IsUnread = false });
        _watch.Change();
        Assert.Equal(["g1"], _presenter.Removed);
    }

    [Fact]
    public void Marking_as_read_from_a_notification_runs_the_existing_command_and_can_be_undone()
    {
        Shown();

        _presenter.Activate("m1", NotificationActions.MarkRead);

        (MailAction action, MailboxView view, IReadOnlyList<ThreadId> threads, OperationSource source) =
            Assert.Single(_operations.Performed);
        Assert.Equal(MailActionKind.MarkRead, action.Kind);
        Assert.Equal(MailboxViewKind.UnifiedInbox, view.Kind);
        Assert.Equal([new ThreadId(100)], threads);
        Assert.Equal(OperationSource.Notification, source);

        (MailActionKind pushed, OperationOutcome outcome) = Assert.Single(_undo.Pushed);
        Assert.Equal(MailActionKind.MarkRead, pushed);
        Assert.True(outcome.CanUndo);

        // 使用者已經處理了這則通知，它立刻消失
        Assert.Equal(["m1"], _presenter.Removed);
    }

    [Fact]
    public void Archiving_from_a_notification_runs_the_existing_command_with_the_notification_as_its_source()
    {
        Shown();

        _presenter.Activate("m1", NotificationActions.Archive);

        (MailAction action, _, _, OperationSource source) = Assert.Single(_operations.Performed);
        Assert.Equal(MailActionKind.Archive, action.Kind);
        Assert.Equal(OperationSource.Notification, source);
    }

    [Fact]
    public void Pressing_a_notification_opens_the_thread_in_the_inbox_of_that_account()
    {
        Shown();

        _presenter.Activate("m1", NotificationActions.Open);

        (MailboxView inbox, ThreadId thread, bool inInbox) = Assert.Single(_navigation.Threads);
        Assert.Equal(MailboxViewKind.Folder, inbox.Kind);
        Assert.Equal(NotificationFacts.Inbox, inbox.Folder);
        Assert.Equal(new ThreadId(100), thread);
        Assert.True(inInbox);
        Assert.Empty(_operations.Performed);
    }

    [Fact]
    public void Pressing_a_notification_whose_thread_has_left_the_inbox_asks_for_a_standalone_reader()
    {
        NewMailFacts arrived = Shown();
        _watch.Update(arrived with { IsInInbox = false });

        _presenter.Activate("m1", NotificationActions.Open);

        Assert.False(Assert.Single(_navigation.Threads).InInbox);
    }

    [Fact]
    public void Pressing_a_merged_notification_goes_to_the_unified_inbox()
    {
        _notifier.Start();
        _watch.Arrive([.. Enumerable.Range(1, 5).Select(index => NotificationFacts.New(message: index, thread: 100 + index))]);
        _time.Advance(NewMailNotificationPolicy.ArrivalDelay);

        _presenter.Activate("g1", NotificationActions.Open);

        Assert.Equal(1, _navigation.UnifiedInboxes);
        Assert.Empty(_navigation.Threads);
    }

    [Fact]
    public void A_notification_that_is_no_longer_shown_does_nothing_when_it_is_pressed()
    {
        Shown();
        _presenter.Activate("m1", NotificationActions.MarkRead);

        _presenter.Activate("m1", NotificationActions.MarkRead);

        Assert.Single(_operations.Performed);
    }

    [Fact]
    public void Exiting_removes_everything_MailDesk_left_in_the_notification_centre()
    {
        Shown();

        _notifier.Dispose();

        Assert.Equal(1, _presenter.RemovedAll);
        Assert.Empty(_notifier.Shown);

        // 已經處置之後到達的郵件不再顯示通知
        _watch.Arrive(NotificationFacts.New(message: 2, thread: 102));
        _time.Advance(NewMailNotificationPolicy.ArrivalDelay);
        Assert.Single(_presenter.Shown);
    }

    [Fact]
    public void This_run_shows_no_notifications_when_it_is_unattended()
    {
        using var notifier = new NewMailNotifier(new NewMailNotifierServices(
            _watch,
            _presenter,
            _settings,
            _conversion,
            new NotificationActionRunner(_operations, _undo, _navigation),
            _hold,
            IsSuppressed: true,
            _time,
            new InlineSynchronizationContext(),
            _failures.Add));
        notifier.Start();

        _watch.Arrive(NotificationFacts.New());
        _time.Advance(NewMailNotificationPolicy.ArrivalDelay);

        Assert.Empty(_presenter.Shown);
    }

    /// <summary>讓一封郵件的通知顯示出來，並傳回它的事實。</summary>
    private NewMailFacts Shown()
    {
        _notifier.Start();
        NewMailFacts arrived = NotificationFacts.New();
        _watch.Arrive(arrived);
        _time.Advance(NewMailNotificationPolicy.ArrivalDelay);
        Assert.Single(_presenter.Shown);
        return arrived;
    }
}
