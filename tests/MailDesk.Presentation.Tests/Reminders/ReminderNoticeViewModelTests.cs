using MailDesk.Core.Mailbox;
using MailDesk.Core.Reminders;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Reminders;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Reading;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.Reminders;

/// <summary>
/// 閱讀區的提醒通知：等待中的提醒說明期限；已觸發的說明沒有回覆，「已看過」與「取消提醒」是兩個不同的動作；
/// 已觸發的討論串在閱讀區改為顯示別的討論串之後清除收件匣中的排序；背景的改變讓通知重新讀取。
/// </summary>
public sealed class ReminderNoticeViewModelTests : IDisposable
{
    private static readonly EmailAddress Me = new("我", "me@example.com");

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;
    private readonly WorkspaceContext _workspace = new(Inbox);
    private readonly FakeDirectory _directory = new() { Value = Mail.Directory(Mail.WorkAccount) };
    private readonly FakeThreadSource _source = new() { Data = _ => Mail.Threads(3) };
    private readonly FakeThreadReader _reader = new();
    private readonly FakeBodySource _bodies = new();
    private readonly FixedTimeProvider _time = new(FixedTimeProvider.Thursday);
    private readonly FakeReminderService _service;
    private readonly ToastService _toasts;
    private readonly ThreadListViewModel _list;
    private readonly ReadingViewModel _reading;
    private readonly ReminderBoard _board;
    private readonly ReminderCommands _commands;
    private readonly ReminderNoticeViewModel _notice;
    private readonly List<Exception> _failures = [];

    public ReminderNoticeViewModelTests()
    {
        Thread(1);
        Thread(2);
        _service = new FakeReminderService(_time);
        _toasts = FeedbackTest.Create(() => new ToastService(new FakeTime(), new RecordingAnnouncer()));
        _list = new ThreadListViewModel(_workspace, _source, _directory, Mail.NoSync(), _time, new InlineSynchronizationContext());
        _reading = new ReadingViewModel(
            _workspace,
            _list,
            _reader,
            _directory,
            _bodies,
            new FakeRenderer(),
            new FakeWatcher(),
            new FakeRemoteContent(),
            new ConfirmationService(new RecordingConfirmationPresenter()),
            new FakeAttachmentFiles(),
            _time,
            new InlineSynchronizationContext());
        _board = new ReminderBoard(_service, new InlineSynchronizationContext(), _failures.Add);
        _commands = new ReminderCommands(_service, _board, _toasts, new RecordingPresenter(), _time, _failures.Add);
        _notice = new ReminderNoticeViewModel(_reading, _service, _commands, _time, new InlineSynchronizationContext(), _failures.Add);
    }

    public void Dispose()
    {
        _notice.Dispose();
        _board.Dispose();
        _reading.Dispose();
        _list.Dispose();
        _culture.Dispose();
    }

    [Fact]
    public async Task A_pending_reminder_shows_its_due_time_and_can_only_be_cancelled()
    {
        _service.Reminders[T(1)] = _service.Pending(T(1), new DateTimeOffset(2026, 12, 26, 9, 0, 0, TimeSpan.FromHours(8)));
        await StartAsync();

        await ShowAsync(1);

        Assert.True(_notice.HasNotice);
        Assert.StartsWith("若到 ", _notice.Message, StringComparison.Ordinal);
        Assert.Contains("9:00", _notice.Message, StringComparison.Ordinal);
        Assert.True(_notice.CanCancel);
        Assert.False(_notice.CanMarkSeen);
        Assert.False(_notice.MarkSeenCommand.CanExecute(null));
        Assert.Contains("只存在這台電腦", _notice.HelpText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_fired_reminder_offers_mark_seen_and_cancel_as_separate_actions()
    {
        _service.Reminders[T(1)] = _service.Fired(T(1));
        await StartAsync();
        await ShowAsync(1);

        Assert.StartsWith("到 ", _notice.Message, StringComparison.Ordinal);
        Assert.EndsWith("還沒有收到回覆。", _notice.Message, StringComparison.Ordinal);
        Assert.True(_notice.IsDue);
        Assert.Equal(("已看過", "取消提醒"), (_notice.MarkSeenLabel, _notice.CancelLabel));

        await _notice.MarkSeenCommand.ExecuteAsync(null);
        await _notice.CurrentLoad;

        Assert.Equal([T(1)], Assert.Single(_service.Seen));
        Assert.Empty(_service.Cancelled);
        Assert.True(_notice.HasNotice);
        Assert.False(_notice.CanMarkSeen);
        Assert.True(_notice.CanCancel);

        await _notice.CancelCommand.ExecuteAsync(null);
        await _notice.CurrentLoad;

        Assert.Equal([T(1)], Assert.Single(_service.Cancelled));
        Assert.False(_notice.HasNotice);
        Assert.Equal("已取消 1 個討論串的提醒", _toasts.CurrentToast?.Message);
    }

    [Fact]
    public async Task Leaving_a_fired_conversation_clears_its_inbox_order_but_showing_it_does_not()
    {
        _service.Reminders[T(1)] = _service.Fired(T(1));
        await StartAsync();

        await ShowAsync(1);
        Assert.Empty(_service.Cleared);

        await ShowAsync(2);

        Assert.Equal([T(1)], _service.Cleared);
        Assert.Null(_service.Reminders[T(1)].OrderedAt);
        Assert.True(_service.Reminders[T(1)].NeedsAttention);
    }

    [Fact]
    public async Task A_change_made_elsewhere_reloads_the_notice_of_the_shown_thread()
    {
        await StartAsync();
        await ShowAsync(1);
        Assert.False(_notice.HasNotice);

        await _service.SetAsync(T(1), FixedTimeProvider.Thursday.AddDays(3), _cancellationToken);
        await _notice.CurrentLoad;

        Assert.True(_notice.HasNotice);
        Assert.True(_notice.CanCancel);
        Assert.Empty(_failures);
    }

    private async Task StartAsync()
    {
        await _list.ActivateAsync(_cancellationToken);
        _notice.Activate();
    }

    private async Task ShowAsync(long thread)
    {
        _workspace.Click(T(thread));
        await _reading.CurrentLoad;
        await _notice.CurrentLoad;
    }

    private void Thread(long id)
    {
        var message = new ThreadMessage(
            new MessageId(id * 10),
            Me,
            [],
            [],
            FixedTimeProvider.Thursday,
            false,
            false,
            [],
            BodyAvailability.Available);
        _reader.Threads[T(id)] = new ThreadContent(T(id), Mail.Work, "報價", [message]);
        _bodies.Available(id * 10);
    }
}
