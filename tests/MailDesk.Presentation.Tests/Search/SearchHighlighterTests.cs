using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Search;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Reading;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.Search;

/// <summary>搜尋結果開啟的討論串以信內尋找的標示機制標示搜尋的文字詞項；離開搜尋結果後移除標示。</summary>
public sealed class SearchHighlighterTests : IDisposable
{
    private static readonly EmailAddress Alice = new("張郁庭", "yuting@example.com");

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly WorkspaceContext _workspace = new(Inbox);
    private readonly FakeThreadSource _source = new();
    private readonly FakeDirectory _directory = new();
    private readonly FakeThreadReader _reader = new();
    private readonly FakeBodySource _bodies = new();
    private readonly List<ReadingFindRequest> _requests = [];
    private ThreadListViewModel? _list;
    private ReadingViewModel? _reading;
    private ReadingFindViewModel? _find;
    private SearchHighlighter? _highlighter;

    public void Dispose()
    {
        _highlighter?.Dispose();
        _find?.Dispose();
        _reading?.Dispose();
        _list?.Dispose();
        _culture.Dispose();
    }

    [Fact]
    public async Task A_thread_opened_from_search_results_highlights_the_text_terms_and_leaving_search_clears_them()
    {
        await CreateAsync();
        _workspace.Search("合約 from:ming@example.com -草稿 subject:報價");
        await _list!.CurrentLoad;

        _workspace.Click(T(1));
        await _reading!.CurrentLoad;

        ReadingFindRequest find = Assert.Single(_requests, r => r.Kind == ReadingFindRequestKind.Find);
        Assert.Equal(["合約", "報價"], find.Values);
        Assert.False(find.ShowCurrent);

        _requests.Clear();
        _workspace.GoBack();
        await _list.CurrentLoad;
        Assert.Contains(_requests, r => r.Kind == ReadingFindRequestKind.Clear);
    }

    [Fact]
    public async Task Threads_opened_outside_search_results_are_not_highlighted()
    {
        await CreateAsync();

        _workspace.Click(T(1));
        await _reading!.CurrentLoad;

        Assert.DoesNotContain(_requests, r => r.Kind == ReadingFindRequestKind.Find);
    }

    [Fact]
    public async Task A_search_with_only_conditions_has_nothing_to_highlight()
    {
        await CreateAsync();
        _workspace.Search("is:unread has:attachment");
        await _list!.CurrentLoad;

        _workspace.Click(T(1));
        await _reading!.CurrentLoad;

        Assert.DoesNotContain(_requests, r => r.Kind == ReadingFindRequestKind.Find);
    }

    private async Task CreateAsync()
    {
        _source.Data = _ => Mail.Threads(3);
        foreach (long id in new long[] { 1, 2, 3 })
        {
            var message = new ThreadMessage(new MessageId(id * 10), Alice, [], [], FixedTimeProvider.Thursday, false, false, [], BodyAvailability.Available);
            _reader.Threads[T(id)] = new ThreadContent(T(id), Mail.Work, "合約草案", [message]);
            _bodies.Available(id * 10, "內文");
        }

        var time = new ManualTimeProvider(FixedTimeProvider.Thursday);
        _list = new ThreadListViewModel(_workspace, _source, _directory, Mail.NoSync(), time, new InlineSynchronizationContext());
        await _list.ActivateAsync(TestContext.Current.CancellationToken);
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
            time,
            new InlineSynchronizationContext());
        _find = new ReadingFindViewModel(_reading, new RecordingAnnouncer());
        _find.Requested += (_, request) => _requests.Add(request);
        _reading.FindInThread = _find;
        _highlighter = new SearchHighlighter(_workspace, _reading);
    }
}
