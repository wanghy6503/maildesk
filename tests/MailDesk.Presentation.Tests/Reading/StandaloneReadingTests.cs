using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.Reading;

/// <summary>獨立閱讀視窗用的閱讀區：固定顯示一個討論串、討論串消失時的狀態，以及「顯示完整內容」。</summary>
public sealed class StandaloneReadingTests : IDisposable
{
    private static readonly EmailAddress Me = new("林雨晴", "me@example.com");
    private static readonly EmailAddress Alice = new("張郁庭", "yuting@example.com");

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;
    private readonly WorkspaceContext _workspace = new(Inbox);
    private readonly FakeThreadSource _source = new();
    private readonly FakeDirectory _directory = new();
    private readonly FakeThreadReader _reader = new();
    private readonly FakeBodySource _bodies = new();
    private readonly FakeRenderer _renderer = new();
    private readonly FakeWatcher _watcher = new();
    private readonly ManualTimeProvider _time = new(FixedTimeProvider.Thursday);

    public void Dispose() => _culture.Dispose();

    [Fact]
    public async Task A_reading_area_for_one_thread_shows_it_and_does_not_follow_the_selection()
    {
        Thread(1, [Message(11)], "第一個");
        Thread(2, [Message(21)], "第二個");
        using ThreadListViewModel list = await ListAsync();
        _workspace.Click(T(2));

        using ReadingViewModel reading = Reading(list, T(1));
        await reading.CurrentLoad;
        Assert.Equal(ReadingState.Thread, reading.State);
        Assert.Equal(T(1), reading.Thread);
        Assert.Equal("第一個", reading.Subject);

        _workspace.Click(T(3));
        _workspace.Toggle(T(2));
        _workspace.Remove(RemovalReason.OtherSource, 1);

        Assert.Equal(T(1), reading.Thread);
        Assert.Equal(ReadingState.Thread, reading.State);
        Assert.False(reading.IsRetained);
        Assert.Equal([11], Cards(reading).Select(card => card.Message.Value));
    }

    [Fact]
    public async Task When_every_message_of_the_thread_is_removed_it_says_the_thread_no_longer_exists()
    {
        Thread(1, [Message(11), Message(12)]);
        using ThreadListViewModel list = await ListAsync();
        using ReadingViewModel reading = Reading(list, T(1));
        await reading.CurrentLoad;
        Assert.False(reading.IsThreadGone);

        _reader.Threads.Remove(T(1));
        _watcher.Notify(T(1));
        _time.Advance(ReadingViewModel.RefreshDelay);
        await reading.CurrentLoad;

        Assert.True(reading.IsThreadGone);
        Assert.Equal("這個討論串已不存在", reading.ThreadGoneTitle);
        Assert.Empty(reading.Items);

        // 郵件回來時（例如復原刪除）恢復顯示
        Thread(1, [Message(12)]);
        _watcher.Notify(T(1));
        _time.Advance(ReadingViewModel.RefreshDelay);
        await reading.CurrentLoad;

        Assert.False(reading.IsThreadGone);
        Assert.Equal([12], Cards(reading).Select(card => card.Message.Value));
    }

    [Fact]
    public async Task A_thread_that_does_not_exist_when_the_window_opens_is_shown_as_gone()
    {
        using ThreadListViewModel list = await ListAsync();
        using ReadingViewModel reading = Reading(list, T(9));
        await reading.CurrentLoad;

        Assert.True(reading.IsThreadGone);
    }

    [Fact]
    public async Task In_the_reading_pane_showing_the_full_content_asks_for_a_standalone_window_instead_of_rendering_in_place()
    {
        Thread(1, [Message(11)]);
        Truncate();
        using ThreadListViewModel list = await ListAsync();
        using ReadingViewModel reading = Reading(list, thread: null);
        var opened = new List<(ThreadId Thread, MessageId Message)>();
        reading.OpenFullContent = (thread, message) => opened.Add((thread, message));
        _workspace.Click(T(1));
        await reading.CurrentLoad;
        int renders = _renderer.Requests.Count;

        ReadingNotice truncated = Card(reading, 11).Notices.Single(notice => notice.Kind == ReadingNoticeKind.Truncated);
        await reading.NoticeActionAsync(new MessageId(11), ReadingNoticeKind.Truncated, truncated.Actions[0].Id, _cancellationToken);

        Assert.Equal([(T(1), new MessageId(11))], opened);
        Assert.Equal(renders, _renderer.Requests.Count);
        Assert.Contains(Cards(reading).Single().Notices, notice => notice.Kind == ReadingNoticeKind.Truncated);
    }

    [Fact]
    public async Task A_message_asked_to_be_shown_in_full_before_it_is_read_is_rendered_untruncated_and_the_others_are_not()
    {
        Thread(1, [Message(11, unread: true), Message(12)]);
        Truncate();
        _reader.HoldThreads = true;
        using ThreadListViewModel list = await ListAsync();
        using ReadingViewModel reading = Reading(list, T(1));

        await reading.ShowFullContentAsync(new MessageId(11), _cancellationToken);
        _reader.Release(T(1));
        await reading.CurrentLoad;

        Assert.True(_renderer.Requests.Single(request => request.Message == new MessageId(11)).Untruncated);
        Assert.False(_renderer.Requests.Single(request => request.Message == new MessageId(12)).Untruncated);
        Assert.DoesNotContain(Card(reading, 11).Notices, notice => notice.Kind == ReadingNoticeKind.Truncated);
        Assert.Contains(Card(reading, 12).Notices, notice => notice.Kind == ReadingNoticeKind.Truncated);
    }

    [Fact]
    public async Task Showing_a_rendered_message_in_full_renders_it_again_untruncated()
    {
        Thread(1, [Message(11)]);
        Truncate();
        using ThreadListViewModel list = await ListAsync();
        using ReadingViewModel reading = Reading(list, T(1));
        await reading.CurrentLoad;

        await reading.ShowFullContentAsync(new MessageId(11), _cancellationToken);

        Assert.True(_renderer.Requests[^1].Untruncated);
        Assert.DoesNotContain(Card(reading, 11).Notices, notice => notice.Kind == ReadingNoticeKind.Truncated);
    }

    private static IReadOnlyList<ReadingCard> Cards(ReadingViewModel reading) =>
        [.. reading.Items.OfType<ReadingCardItem>().Select(item => item.Card)];

    private static ReadingCard Card(ReadingViewModel reading, long message) =>
        Cards(reading).Single(card => card.Message.Value == message);

    private static ThreadMessage Message(long id, bool unread = false) => new(
        new MessageId(id),
        Alice,
        [Me],
        [],
        FixedTimeProvider.Thursday.AddMinutes(id - 100),
        unread,
        false,
        [],
        BodyAvailability.Available)
    {
        Snippet = "摘要",
    };

    private void Truncate() => _renderer.Render = request => new RenderedMessage(request.Message)
    {
        FrameContent = "<p>內容</p>",
        FrameCsp = "default-src 'none'",
        Truncated = !request.Untruncated,
    };

    private void Thread(long id, IReadOnlyList<ThreadMessage> messages, string subject = "合約草案")
    {
        _reader.Threads[T(id)] = new ThreadContent(T(id), Mail.Work, subject, messages);
        foreach (ThreadMessage message in messages)
        {
            _bodies.Available(message.Id.Value, $"內文 {message.Id.Value}");
        }
    }

    private async Task<ThreadListViewModel> ListAsync()
    {
        _source.Data = _ => Mail.Threads(3);
        var list = new ThreadListViewModel(_workspace, _source, _directory, Mail.NoSync(), _time, new InlineSynchronizationContext());
        await list.ActivateAsync(_cancellationToken);
        return list;
    }

    private ReadingViewModel Reading(ThreadListViewModel list, ThreadId? thread) => new(
        _workspace,
        list,
        _reader,
        _directory,
        _bodies,
        _renderer,
        _watcher,
        new FakeRemoteContent(),
        new ConfirmationService(new RecordingConfirmationPresenter()),
        new FakeAttachmentFiles(),
        _time,
        new InlineSynchronizationContext(),
        null,
        thread);
}
