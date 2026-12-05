using MailDesk.Core.Mailbox;
using MailDesk.Presentation.ActivityDetails;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Reading;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.ActivityDetails.Activities;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.ActivityDetails;

/// <summary>閱讀區的行內通知與標頭的待同步圖示。</summary>
public sealed class ReadingActivityNoticeTests : IDisposable
{
    private static readonly EmailAddress Alice = new("張郁庭", "yuting@example.com");

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;
    private readonly ActivityHarness _activity = new();
    private readonly WorkspaceContext _workspace = new(Inbox);
    private readonly FakeThreadSource _source = new() { Data = _ => Mail.Threads(3) };
    private readonly FakeThreadReader _reader = new();
    private readonly FakeBodySource _bodies = new();
    private readonly ManualTimeProvider _time = new(FixedTimeProvider.Thursday);
    private readonly ThreadListViewModel _list;
    private readonly ReadingViewModel _reading;
    private readonly ReadingActivityNotice _notice;

    public ReadingActivityNoticeTests()
    {
        Thread(1);
        Thread(2);
        _list = new ThreadListViewModel(_workspace, _source, _activity.Directory, Mail.NoSync(), _time, new InlineSynchronizationContext());
        _reading = new ReadingViewModel(
            _workspace,
            _list,
            _reader,
            _activity.Directory,
            _bodies,
            new FakeRenderer(),
            new FakeWatcher(),
            new FakeRemoteContent(),
            new ConfirmationService(new RecordingConfirmationPresenter()),
            new FakeAttachmentFiles(),
            _time,
            new InlineSynchronizationContext());
        _notice = new ReadingActivityNotice(
            _reading, _activity.ViewModel, _activity.Log, _time, new InlineSynchronizationContext(), _activity.Failures.Add);
    }

    public void Dispose()
    {
        _notice.Dispose();
        _reading.Dispose();
        _list.Dispose();
        _activity.Dispose();
        _culture.Dispose();
    }

    [Fact]
    public async Task A_shown_thread_with_a_failed_change_gets_a_notice_with_the_action_and_the_reason()
    {
        _activity.Log.Batches.Add(Failed(4, Mail.Work, "FolderMissing", canRetry: true, threads: 1));
        await StartAsync();

        await ShowAsync(1);

        Assert.True(_notice.HasNotice);
        Assert.Equal(4, _notice.Batch!.Batch);
        Assert.Equal("有變更沒有送出", _notice.Title);
        Assert.Equal("移動：1 個討論串：資料夾在伺服器上已經不存在。", _notice.Message);
        Assert.Null(_notice.RetryUnavailableReason);
        Assert.Equal("重試", _notice.RetryLabel);
        Assert.Equal("放棄", _notice.AbandonLabel);
    }

    [Fact]
    public async Task Retry_and_abandon_act_on_the_batch_in_the_notice()
    {
        _activity.Log.Batches.Add(Failed(4, Mail.Work, "ServerFailure", canRetry: true, threads: 1));
        await StartAsync();
        await ShowAsync(1);

        await _notice.RetryCommand.ExecuteAsync(null);
        Assert.Equal([4L], _activity.Log.Retried);

        await _notice.AbandonCommand.ExecuteAsync(null);
        await _activity.ViewModel.CurrentLoad;
        await _notice.CurrentLoad;

        Assert.Equal([4L], _activity.Log.Abandoned);
        Assert.False(_notice.HasNotice);
        Assert.False(_notice.AbandonCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_failure_that_cannot_be_retried_says_why_in_the_notice()
    {
        _activity.Log.Batches.Add(Failed(4, Mail.Work, "NotSupported", canRetry: false, threads: 1));
        await StartAsync();
        await ShowAsync(1);

        Assert.Equal("這個變更不能重試；放棄它，或在伺服器上處理之後重做一次。", _notice.RetryUnavailableReason);

        await _notice.RetryCommand.ExecuteAsync(null);

        Assert.Empty(_activity.Log.Retried);
        Assert.Equal([ActivityText.RetryUnavailable], _activity.Reasons);
    }

    [Fact]
    public async Task The_notice_goes_away_when_another_thread_is_shown()
    {
        _activity.Log.Batches.Add(Failed(4, Mail.Work, "FolderMissing", canRetry: false, threads: 1));
        await StartAsync();
        await ShowAsync(1);
        Assert.True(_notice.HasNotice);

        await ShowAsync(2);

        Assert.False(_notice.HasNotice);
        Assert.Null(_notice.Message);
    }

    [Fact]
    public async Task The_notice_goes_away_when_the_failure_is_resolved_elsewhere()
    {
        _activity.Log.Batches.Add(Failed(4, Mail.Work, "OverQuota", canRetry: true, threads: 1));
        await StartAsync();
        await ShowAsync(1);
        Assert.True(_notice.HasNotice);

        await _activity.SetAsync(Pending(4, Mail.Work, 1));
        await _notice.CurrentLoad;

        Assert.False(_notice.HasNotice);
    }

    [Fact]
    public async Task The_header_shows_the_pending_icon_three_seconds_after_the_change_with_the_account_status()
    {
        await StartAsync();
        await ShowAsync(1);
        Assert.False(_notice.IsPendingSync);

        await _activity.SetAsync(Pending(5, Mail.Work, 1));
        await _notice.CurrentLoad;
        Assert.False(_notice.IsPendingSync);

        _time.Advance(TimeSpan.FromSeconds(2));
        Assert.False(_notice.IsPendingSync);
        _time.Advance(TimeSpan.FromSeconds(1));
        await _notice.CurrentLoad;

        Assert.True(_notice.IsPendingSync);
        Assert.StartsWith("這個變更還沒有送到伺服器。", _notice.PendingSyncText, StringComparison.Ordinal);

        await _activity.SetAsync();
        await _notice.CurrentLoad;
        Assert.False(_notice.IsPendingSync);
    }

    private async Task StartAsync()
    {
        await _list.ActivateAsync(_cancellationToken);
        await _activity.ActivateAsync();
        await _notice.ActivateAsync(_cancellationToken);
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
