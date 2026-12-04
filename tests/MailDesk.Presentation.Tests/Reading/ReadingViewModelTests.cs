using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.Reading;

public sealed class ReadingViewModelTests : IDisposable
{
    private static readonly EmailAddress Me = new("林雨晴", "me@example.com");
    private static readonly EmailAddress Alice = new("張郁庭", "yuting@example.com");

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;
    private readonly WorkspaceContext _workspace = new(Inbox);
    private readonly FakeThreadSource _source = new();
    private readonly FakeDirectory _directory = new();
    private readonly FakeThreadReader _reader = new();
    private readonly FixedTimeProvider _time = new(FixedTimeProvider.Thursday);

    public void Dispose() => _culture.Dispose();

    [Fact]
    public async Task Without_a_selection_the_reading_pane_is_empty()
    {
        (ThreadListViewModel list, ReadingViewModel reading) = await Create(Mail.Threads(3));
        using (list)
        using (reading)
        {
            Assert.Equal(ReadingState.Empty, reading.State);
            Assert.Equal("沒有選取討論串", reading.EmptyTitle);
            Assert.NotEmpty(reading.EmptyDescription);
        }
    }

    [Fact]
    public async Task Without_accounts_the_reading_pane_explains_that_no_account_was_added()
    {
        _directory.Value = Mail.Directory();
        (ThreadListViewModel list, ReadingViewModel reading) = await Create([]);
        using (list)
        using (reading)
        {
            Assert.Equal(ReadingState.Empty, reading.State);
            Assert.Equal("尚未新增帳號", reading.EmptyTitle);
        }
    }

    [Fact]
    public async Task One_selected_thread_shows_its_messages_and_expands_unread_the_last_and_the_last_draft()
    {
        _reader.Threads[T(1)] = new ThreadContent(T(1), Mail.Work, "合約草案",
        [
            Message(11, Alice, unread: false),
            Message(12, Alice, unread: true),
            Message(13, Me, draft: true),
            Message(14, Me),
            Message(15, Alice, body: BodyAvailability.HeadersOnly),
        ]);
        foreach (long id in new long[] { 11, 12, 13, 14 })
        {
            _reader.Bodies[new MessageId(id)] = new MessageBody(new MessageId(id), $"內文 {id}", MessageBodyFormat.PlainText);
        }

        (ThreadListViewModel list, ReadingViewModel reading) = await Create(Mail.Threads(3));
        using (list)
        using (reading)
        {
            _workspace.Click(T(1));
            await reading.CurrentLoad;

            Assert.Equal(ReadingState.Thread, reading.State);
            Assert.Equal("合約草案", reading.Subject);
            Assert.Equal([false, true, true, false, true], reading.Messages.Select(m => m.IsExpanded));
            Assert.Equal([null, "內文 12", "內文 13", null, null], reading.Messages.Select(m => m.Body));
            Assert.Equal("內文尚未下載", reading.Messages[4].BodyUnavailableText);
            Assert.Null(reading.Messages[1].BodyUnavailableText);
            Assert.Equal("收件者：林雨晴", reading.Messages[0].Recipients);
            Assert.False(reading.IsRetained);
        }
    }

    [Fact]
    public async Task Expanding_a_message_fetches_its_body()
    {
        _reader.Threads[T(1)] = new ThreadContent(T(1), Mail.Work, string.Empty, [Message(11, Alice), Message(12, Alice)]);
        _reader.Bodies[new MessageId(11)] = new MessageBody(new MessageId(11), "第一封", MessageBodyFormat.PlainText);
        (ThreadListViewModel list, ReadingViewModel reading) = await Create(Mail.Threads(3));
        using (list)
        using (reading)
        {
            _workspace.Click(T(1));
            await reading.CurrentLoad;
            Assert.Equal("（沒有主旨）", reading.Subject);
            Assert.False(reading.HasSubject);

            await reading.SetExpandedAsync(reading.Messages[0], expanded: true, _cancellationToken);

            Assert.True(reading.Messages[0].IsExpanded);
            Assert.Equal("第一封", reading.Messages[0].Body);
        }
    }

    [Fact]
    public async Task Two_or_more_selected_threads_show_the_batch_panel_with_count_and_accounts()
    {
        (ThreadListViewModel list, ReadingViewModel reading) = await Create(
            [Mail.Thread(1, account: Mail.Work), Mail.Thread(2, account: Mail.Personal), Mail.Thread(3, account: Mail.Work)]);
        using (list)
        using (reading)
        {
            _workspace.Click(T(1));
            _workspace.Toggle(T(3));
            Assert.Equal(ReadingState.Batch, reading.State);
            Assert.Equal(2, reading.BatchCount);
            Assert.Equal(1, reading.BatchAccountCount);
            Assert.Equal("已選取 2 個討論串", reading.BatchTitle);
            Assert.Equal("來自 1 個帳號", reading.BatchAccountsText);
            Assert.Null(reading.BatchScopeText);

            _workspace.Toggle(T(2));
            Assert.Equal(3, reading.BatchCount);
            Assert.Equal(2, reading.BatchAccountCount);
            Assert.Equal("來自 2 個帳號", reading.BatchAccountsText);
        }
    }

    [Fact]
    public async Task Select_all_explains_that_only_loaded_threads_are_included()
    {
        _source.Data = _ => Mail.Threads(30);
        var list = new ThreadListViewModel(_workspace, _source, _directory, Mail.NoSync(), _time, new InlineSynchronizationContext(), pageSize: 10);
        await list.ActivateAsync(_cancellationToken);
        using (list)
        using (var reading = new ReadingViewModel(_workspace, list, _reader, _time))
        {
            _workspace.SelectAll();

            Assert.Equal(ReadingState.Batch, reading.State);
            Assert.Equal("只包含已載入的 10 個討論串", reading.BatchScopeText);
        }
    }

    [Fact]
    public async Task A_thread_removed_by_another_source_stays_visible_with_a_notice_until_the_selection_changes()
    {
        _reader.Threads[T(2)] = new ThreadContent(T(2), Mail.Work, "週會議程", [Message(21, Alice)]);
        _reader.Threads[T(3)] = new ThreadContent(T(3), Mail.Work, "報價單", [Message(31, Alice)]);
        (ThreadListViewModel list, ReadingViewModel reading) = await Create(Mail.Threads(3));
        using (list)
        using (reading)
        {
            _workspace.Click(T(2));
            await reading.CurrentLoad;
            MessageViewModel shown = reading.Messages[0];

            _source.Last.Emit(Ids(1, 3), removed: [new ThreadRemoval(T(2), RemovalReason.OtherSource)]);

            Assert.Equal(ReadingState.Thread, reading.State);
            Assert.True(reading.IsRetained);
            Assert.Equal("這封郵件已不在目前的檢視", reading.RetainedNotice);
            Assert.Same(shown, Assert.Single(reading.Messages));
            Assert.Equal("週會議程", reading.Subject);

            _workspace.Click(T(3));
            await reading.CurrentLoad;
            Assert.False(reading.IsRetained);
            Assert.Null(reading.RetainedNotice);
            Assert.Equal("報價單", reading.Subject);
        }
    }

    [Fact]
    public async Task Content_of_a_thread_that_is_no_longer_selected_is_discarded()
    {
        _reader.Threads[T(1)] = new ThreadContent(T(1), Mail.Work, "舊的", [Message(11, Alice)]);
        _reader.Threads[T(2)] = new ThreadContent(T(2), Mail.Work, "新的", [Message(21, Alice)]);
        (ThreadListViewModel list, ReadingViewModel reading) = await Create(Mail.Threads(3));
        using (list)
        using (reading)
        {
            _reader.HoldThreads = true;
            _workspace.Click(T(1));
            Task first = reading.CurrentLoad;
            _workspace.Click(T(2));
            Task second = reading.CurrentLoad;

            _reader.Release(T(2));
            await second;
            _reader.Release(T(1));
            await first;

            Assert.Equal("新的", reading.Subject);
            Assert.Equal([new MessageId(21)], reading.Messages.Select(m => m.Id));
        }
    }

    [Fact]
    public async Task Clearing_the_selection_returns_to_the_empty_state()
    {
        _reader.Threads[T(1)] = new ThreadContent(T(1), Mail.Work, "主旨", [Message(11, Alice)]);
        (ThreadListViewModel list, ReadingViewModel reading) = await Create(Mail.Threads(3));
        using (list)
        using (reading)
        {
            _workspace.Click(T(1));
            await reading.CurrentLoad;

            _workspace.Toggle(T(1));

            Assert.Equal(ReadingState.Empty, reading.State);
            Assert.Empty(reading.Messages);
            Assert.Null(reading.Subject);
        }
    }

    private static ThreadMessage Message(
        long id,
        EmailAddress from,
        bool unread = false,
        bool draft = false,
        BodyAvailability body = BodyAvailability.Available) => new(
            new MessageId(id),
            from,
            [from == Me ? Alice : Me],
            [],
            FixedTimeProvider.Thursday.AddMinutes(id - 100),
            unread,
            draft,
            [],
            body);

    private async Task<(ThreadListViewModel List, ReadingViewModel Reading)> Create(IReadOnlyList<ThreadSummary> threads)
    {
        _source.Data = _ => threads;
        var list = new ThreadListViewModel(_workspace, _source, _directory, Mail.NoSync(), _time, new InlineSynchronizationContext());
        await list.ActivateAsync(_cancellationToken);
        return (list, new ReadingViewModel(_workspace, list, _reader, _time));
    }
}
