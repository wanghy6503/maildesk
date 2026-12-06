using MailDesk.Core.Mailbox;
using MailDesk.Core.Snooze;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Snooze;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Reading;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.Snooze;

/// <summary>
/// 閱讀區的稍後處理通知：稍後處理中的討論串顯示喚回時間與「取消稍後處理」；延遲與提早的喚回另外說明；
/// 已喚回的討論串在閱讀區改為顯示別的討論串之後清除喚回的排序；背景的改變讓通知重新讀取。
/// </summary>
public sealed class SnoozeNoticeViewModelTests : IDisposable
{
    private static readonly EmailAddress Alice = new("張郁庭", "yuting@example.com");

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;
    private readonly WorkspaceContext _workspace = new(Inbox);
    private readonly FakeDirectory _directory = new() { Value = Mail.Directory(Mail.WorkAccount) };
    private readonly FakeThreadSource _source = new() { Data = _ => Mail.Threads(3) };
    private readonly FakeThreadReader _reader = new();
    private readonly FakeBodySource _bodies = new();
    private readonly FixedTimeProvider _time = new(FixedTimeProvider.Thursday);
    private readonly FakeSnoozeService _service;
    private readonly ToastService _toasts;
    private readonly ThreadListViewModel _list;
    private readonly ReadingViewModel _reading;
    private readonly SnoozeCommands _commands;
    private readonly SnoozeNoticeViewModel _notice;
    private readonly List<Exception> _failures = [];

    public SnoozeNoticeViewModelTests()
    {
        Thread(1);
        Thread(2);
        _service = new FakeSnoozeService(_time);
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
        _commands = new SnoozeCommands(_service, _list, _toasts, new RecordingPresenter(), _time, _failures.Add);
        _notice = new SnoozeNoticeViewModel(_reading, _service, _commands, _time, new InlineSynchronizationContext(), _failures.Add);
    }

    public void Dispose()
    {
        _notice.Dispose();
        _reading.Dispose();
        _list.Dispose();
        _culture.Dispose();
    }

    [Fact]
    public async Task A_snoozed_thread_shows_its_wake_up_time_and_can_be_unsnoozed_from_the_notice()
    {
        _service.States[T(1)] = _service.Snooze(T(1), new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.FromHours(8)));
        await StartAsync();

        await ShowAsync(1);

        Assert.True(_notice.HasNotice);
        Assert.StartsWith("稍後處理到 ", _notice.Message, StringComparison.Ordinal);
        Assert.Contains("8:00", _notice.Message, StringComparison.Ordinal);
        Assert.True(_notice.CanUnsnooze);
        Assert.Equal("取消稍後處理", _notice.UnsnoozeLabel);
        Assert.Contains("只存在這台電腦", _notice.HelpText, StringComparison.Ordinal);
        Assert.True(_commands.IsKnownSnoozed(T(1)));

        await _notice.UnsnoozeCommand.ExecuteAsync(null);
        await _notice.CurrentLoad;

        Assert.Equal([T(1)], Assert.Single(_service.Unsnoozed));
        Assert.False(_notice.HasNotice);
        Assert.False(_notice.UnsnoozeCommand.CanExecute(null));
        Assert.False(_commands.IsKnownSnoozed(T(1)));
        Assert.Equal("已取消稍後處理 1 個討論串", _toasts.CurrentToast?.Message);
    }

    [Theory]
    [InlineData(SnoozeWakeReason.Late, "延遲喚回：原定 ")]
    [InlineData(SnoozeWakeReason.Reply, "收到新的回覆，已提早喚回")]
    public async Task A_woken_thread_explains_a_late_or_early_wake_up_until_it_is_opened(SnoozeWakeReason reason, string message)
    {
        _service.States[T(1)] = _service.Woken(T(1), reason, FixedTimeProvider.Thursday.AddHours(-5));
        await StartAsync();

        await ShowAsync(1);

        Assert.StartsWith(message, _notice.Message, StringComparison.Ordinal);
        Assert.False(_notice.CanUnsnooze);
    }

    [Fact]
    public async Task A_thread_that_woke_up_on_time_or_was_never_snoozed_has_no_notice()
    {
        _service.States[T(1)] = _service.Woken(T(1), SnoozeWakeReason.Due, FixedTimeProvider.Thursday.AddHours(-5));
        await StartAsync();

        await ShowAsync(1);
        Assert.False(_notice.HasNotice);

        await ShowAsync(2);
        Assert.False(_notice.HasNotice);
        Assert.Null(_notice.Snooze);
    }

    [Fact]
    public async Task Leaving_a_woken_thread_clears_its_wake_up_order_but_showing_it_does_not()
    {
        _service.States[T(1)] = _service.Woken(T(1), SnoozeWakeReason.Due, FixedTimeProvider.Thursday.AddHours(-5));
        await StartAsync();

        await ShowAsync(1);
        Assert.Empty(_service.Cleared);

        await ShowAsync(2);

        Assert.Equal([T(1)], _service.Cleared);
        Assert.Null(_service.States[T(1)].OrderedAt);
    }

    [Fact]
    public async Task A_change_made_elsewhere_reloads_the_notice_of_the_shown_thread()
    {
        await StartAsync();
        await ShowAsync(1);
        Assert.False(_notice.HasNotice);

        await _service.SnoozeAsync([T(1)], FixedTimeProvider.Thursday.AddDays(3), _cancellationToken);
        await _notice.CurrentLoad;

        Assert.True(_notice.HasNotice);
        Assert.True(_notice.CanUnsnooze);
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
            Alice,
            [],
            [],
            FixedTimeProvider.Thursday,
            false,
            false,
            [],
            BodyAvailability.Available);
        _reader.Threads[T(id)] = new ThreadContent(T(id), Mail.Work, "合約草案", [message]);
        _bodies.Available(id * 10);
    }
}
