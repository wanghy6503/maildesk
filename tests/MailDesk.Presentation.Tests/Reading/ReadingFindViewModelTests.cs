using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.Reading;

public sealed class ReadingFindViewModelTests : IDisposable
{
    private static readonly EmailAddress Me = new("林雨晴", "me@example.com");
    private static readonly EmailAddress Alice = new("張郁庭", "yuting@example.com");

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly WorkspaceContext _workspace = new(Inbox);
    private readonly FakeThreadSource _source = new();
    private readonly FakeDirectory _directory = new();
    private readonly FakeThreadReader _reader = new();
    private readonly FakeBodySource _bodies = new();
    private readonly RecordingAnnouncer _announcer = new();
    private readonly List<ReadingFindRequest> _requests = [];
    private ThreadListViewModel? _list;
    private ReadingViewModel? _reading;
    private ReadingFindViewModel? _find;

    public void Dispose()
    {
        _find?.Dispose();
        _reading?.Dispose();
        _list?.Dispose();
        _culture.Dispose();
    }

    [Fact]
    public async Task Opening_the_find_bar_expands_every_collapsed_message_and_gives_it_the_focus()
    {
        ReadingFindViewModel find = await OpenThreadAsync(1, [Message(11), Message(12), Message(13)]);
        Assert.Equal([false, false, true], Cards().Select(card => card.Expanded));
        int focusRequests = 0;
        find.FocusRequested += (_, _) => focusRequests++;

        await find.OpenAsync();

        Assert.True(find.IsOpen);
        Assert.Equal(1, focusRequests);
        Assert.All(Cards(), card => Assert.True(card.Expanded));
    }

    [Fact]
    public async Task Asking_to_find_again_while_the_bar_is_open_only_returns_the_focus_to_it()
    {
        ReadingFindViewModel find = await OpenThreadAsync(1, [Message(11)]);
        await find.OpenAsync();
        find.Text = "合約";
        int focusRequests = 0;
        find.FocusRequested += (_, _) => focusRequests++;
        _requests.Clear();

        await find.OpenAsync();

        Assert.Equal(1, focusRequests);
        Assert.Empty(_requests);
    }

    [Fact]
    public async Task Without_a_displayed_thread_the_find_bar_does_not_open()
    {
        ReadingFindViewModel find = await CreateAsync();

        await find.OpenAsync();

        Assert.False(find.IsOpen);
    }

    [Fact]
    public async Task Typing_searches_immediately_from_the_first_character_and_each_change_is_a_new_query()
    {
        ReadingFindViewModel find = await OpenBarAsync();

        find.Text = "合";
        find.Text = "合約";

        Assert.Equal(
            [
                new ReadingFindRequest(ReadingFindRequestKind.Find, 1, ["合"], ShowCurrent: true),
                new ReadingFindRequest(ReadingFindRequestKind.Find, 2, ["合約"], ShowCurrent: true),
            ],
            _requests,
            RequestComparer.Instance);
    }

    [Fact]
    public async Task Typing_while_the_bar_is_closed_does_not_search()
    {
        ReadingFindViewModel find = await OpenThreadAsync(1, [Message(11)]);

        find.Text = "合約";

        Assert.Empty(_requests);
    }

    [Fact]
    public async Task Nothing_is_searched_while_composing_and_the_final_text_is_searched_when_composition_ends()
    {
        ReadingFindViewModel find = await OpenBarAsync();

        find.IsComposing = true;
        find.Text = "h";
        find.Text = "he";
        find.Text = "合";
        Assert.Empty(_requests);

        find.IsComposing = false;

        ReadingFindRequest request = Assert.Single(_requests);
        Assert.Equal(["合"], request.Values);
    }

    [Fact]
    public async Task A_composition_that_did_not_change_the_text_does_not_search_again()
    {
        ReadingFindViewModel find = await OpenBarAsync();
        find.Text = "合約";
        _requests.Clear();

        find.IsComposing = true;
        find.IsComposing = false;

        Assert.Empty(_requests);
    }

    [Fact]
    public async Task Next_and_previous_move_the_current_match_once_there_are_matches()
    {
        ReadingFindViewModel find = await OpenBarAsync();
        find.Text = "合約";
        find.Next();
        Assert.DoesNotContain(_requests, request => request.Kind == ReadingFindRequestKind.Next);

        find.ApplyResult(new ReadingFindResult(1, 3, 1, LimitReached: false));
        Assert.True(find.CanMove);
        find.Next();
        find.Previous();

        Assert.Equal(
            [ReadingFindRequestKind.Find, ReadingFindRequestKind.Next, ReadingFindRequestKind.Previous],
            _requests.Select(request => request.Kind));
    }

    [Fact]
    public async Task Closing_the_find_bar_removes_every_highlight_and_keeps_the_text_for_the_next_time()
    {
        ReadingFindViewModel find = await OpenBarAsync();
        find.Text = "合約";
        find.ApplyResult(new ReadingFindResult(1, 3, 1, LimitReached: false));

        find.Close();

        Assert.False(find.IsOpen);
        Assert.Equal(ReadingFindRequestKind.Clear, _requests[^1].Kind);
        Assert.Equal(string.Empty, find.ResultText);
        Assert.False(find.CanMove);

        _requests.Clear();
        await find.OpenAsync();
        ReadingFindRequest again = Assert.Single(_requests);
        Assert.Equal(ReadingFindRequestKind.Find, again.Kind);
        Assert.Equal(["合約"], again.Values);
    }

    [Fact]
    public async Task Clearing_the_text_removes_the_highlights()
    {
        ReadingFindViewModel find = await OpenBarAsync();
        find.Text = "合約";
        find.ApplyResult(new ReadingFindResult(1, 3, 1, LimitReached: false));

        find.Text = "  ";

        Assert.Equal(ReadingFindRequestKind.Clear, _requests[^1].Kind);
        Assert.Equal(string.Empty, find.ResultText);
    }

    [Fact]
    public async Task Showing_another_thread_closes_the_find_bar_and_removes_the_highlights()
    {
        ReadingFindViewModel find = await OpenBarAsync();
        find.Text = "合約";
        Thread(2, [Message(21)]);
        _requests.Clear();

        _workspace.Click(T(2));
        await _reading!.CurrentLoad;

        Assert.False(find.IsOpen);
        Assert.Equal(ReadingFindRequestKind.Clear, Assert.Single(_requests).Kind);
    }

    [Fact]
    public async Task The_result_reads_as_position_and_total_and_is_announced_once_per_action()
    {
        ReadingFindViewModel find = await OpenBarAsync();
        find.Text = "合約";

        find.ApplyResult(new ReadingFindResult(1, 12, 2, LimitReached: false));
        Assert.Equal("第 2 個，共 12 個", find.ResultText);
        Assert.Equal((12, (int?)2), (find.Total, find.Current));

        // 之後載入的郵件讓總數改變：更新文字但不再朗讀
        find.ApplyResult(new ReadingFindResult(1, 13, 2, LimitReached: false));
        Assert.Equal("第 2 個，共 13 個", find.ResultText);

        find.Next();
        find.ApplyResult(new ReadingFindResult(1, 13, 3, LimitReached: false));

        Assert.Equal(["第 2 個，共 12 個", "第 3 個，共 13 個"], _announcer.Announcements);
    }

    [Fact]
    public async Task No_matches_and_more_matches_than_can_be_shown_are_described()
    {
        ReadingFindViewModel find = await OpenBarAsync();
        find.Text = "合約";

        find.ApplyResult(new ReadingFindResult(1, 0, null, LimitReached: false));
        Assert.Equal("沒有符合的結果", find.ResultText);
        Assert.False(find.CanMove);

        find.ApplyResult(new ReadingFindResult(1, 999, 1, LimitReached: true));
        Assert.Equal("第 1 個，共 999+ 個", find.ResultText);
    }

    [Fact]
    public async Task Results_of_an_older_query_are_ignored()
    {
        ReadingFindViewModel find = await OpenBarAsync();
        find.Text = "合";
        find.Text = "合約";

        find.ApplyResult(new ReadingFindResult(1, 40, 1, LimitReached: false));

        Assert.Equal(string.Empty, find.ResultText);
        Assert.Empty(_announcer.Announcements);
    }

    [Fact]
    public async Task Search_results_highlight_their_terms_in_the_thread_without_opening_the_find_bar()
    {
        ReadingFindViewModel find = await CreateAsync();
        Thread(1, [Message(11)]);
        find.HighlightTerms(T(1), ["合約", " ", "合約", "報價"]);
        Assert.Empty(_requests);

        _workspace.Click(T(1));
        await _reading!.CurrentLoad;

        ReadingFindRequest request = Assert.Single(_requests);
        Assert.Equal((ReadingFindRequestKind.Find, false), (request.Kind, request.ShowCurrent));
        Assert.Equal(["合約", "報價"], request.Values);
        Assert.False(find.IsOpen);

        // 尋找列開啟時改為尋找列的文字；尋找列沒有文字時移除標示
        await find.OpenAsync();
        Assert.Equal(ReadingFindRequestKind.Clear, _requests[^1].Kind);
    }

    [Fact]
    public async Task Search_highlights_are_removed_when_another_thread_is_shown()
    {
        ReadingFindViewModel find = await OpenThreadAsync(1, [Message(11)]);
        find.HighlightTerms(T(1), ["合約"]);
        Assert.Single(_requests);
        Thread(2, [Message(21)]);

        _workspace.Click(T(2));
        await _reading!.CurrentLoad;

        Assert.Equal([ReadingFindRequestKind.Find, ReadingFindRequestKind.Clear], _requests.Select(request => request.Kind));
    }

    [Fact]
    public async Task Reloading_the_page_closes_the_find_bar()
    {
        ReadingFindViewModel find = await OpenBarAsync();
        find.Text = "合約";
        find.ApplyResult(new ReadingFindResult(1, 3, 1, LimitReached: false));
        _requests.Clear();

        find.PageReloaded();

        Assert.False(find.IsOpen);
        Assert.Equal(string.Empty, find.ResultText);
        Assert.Empty(_requests);
    }

    [Fact]
    public async Task Reloading_the_page_applies_the_search_highlights_again()
    {
        ReadingFindViewModel find = await OpenThreadAsync(1, [Message(11)]);
        find.HighlightTerms(T(1), ["合約"]);

        find.PageReloaded();

        Assert.Equal([1L, 2L], _requests.Select(request => request.Generation));
        Assert.All(_requests, request => Assert.Equal(["合約"], request.Values));
    }

    [Fact]
    public async Task Query_values_come_from_the_given_expansion_trimmed_without_blanks_or_duplicates_and_limited()
    {
        await OpenThreadAsync(1, [Message(11)], text => [text, " 报价 ", "報價", text, "", "a", "b", "c"]);
        await _find!.OpenAsync();

        _find.Text = " 報價 ";

        Assert.Equal(["報價", "报价", "a", "b"], Assert.Single(_requests).Values);
    }

    [Fact]
    public async Task A_value_longer_than_the_limit_is_cut_to_the_limit()
    {
        ReadingFindViewModel find = await OpenBarAsync();

        find.Text = new string('合', ReadingFindViewModel.MaxValueLength + 10);

        Assert.Equal(ReadingFindViewModel.MaxValueLength, Assert.Single(Assert.Single(_requests).Values).Length);
    }

    [Fact]
    public async Task Simplified_input_also_searches_its_taiwan_form_so_the_converted_body_is_found()
    {
        var normalizer = new TaiwanNormalizer();
        await OpenThreadAsync(1, [Message(11)], text => normalizer.QueryValues(text));
        await _find!.OpenAsync();

        _find.Text = " 软件 ";
        _find.Text = "軟體";

        Assert.Equal([["软件", "軟體"], ["軟體"]], _requests.Select(request => request.Values));
    }

    private IEnumerable<ReadingCard> Cards() => _reading!.Items.OfType<ReadingCardItem>().Select(item => item.Card);

    private async Task<ReadingFindViewModel> OpenBarAsync()
    {
        ReadingFindViewModel find = await OpenThreadAsync(1, [Message(11)]);
        await find.OpenAsync();
        _requests.Clear();
        return find;
    }

    private async Task<ReadingFindViewModel> OpenThreadAsync(long thread, IReadOnlyList<ThreadMessage> messages, Func<string, IReadOnlyList<string>>? queryValues = null)
    {
        Thread(thread, messages);
        ReadingFindViewModel find = await CreateAsync(queryValues);
        _workspace.Click(T(thread));
        await _reading!.CurrentLoad;
        return find;
    }

    private async Task<ReadingFindViewModel> CreateAsync(Func<string, IReadOnlyList<string>>? queryValues = null)
    {
        _source.Data = _ => Mail.Threads(3);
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
        _find = new ReadingFindViewModel(_reading, _announcer, queryValues);
        _find.Requested += (_, request) => _requests.Add(request);
        return _find;
    }

    private void Thread(long id, IReadOnlyList<ThreadMessage> messages)
    {
        _reader.Threads[T(id)] = new ThreadContent(T(id), Mail.Work, "合約草案", messages);
        foreach (ThreadMessage message in messages)
        {
            _bodies.Available(message.Id.Value, $"內文 {message.Id.Value}");
        }
    }

    private static ThreadMessage Message(long id) => new(
        new MessageId(id),
        Alice,
        [Me],
        [],
        FixedTimeProvider.Thursday.AddMinutes(id - 100),
        false,
        false,
        [],
        BodyAvailability.Available)
    {
        Snippet = "摘要",
    };

    /// <summary>簡繁通用的替身：把「软件」正規化為「軟體」；與原文相同時傳回空。</summary>
    private sealed class TaiwanNormalizer : ISearchTextNormalizer
    {
        public string? VariantsVersion => "test-1";

        public event EventHandler? VersionChanged
        {
            add { }
            remove { }
        }

        public string? Normalize(string text)
        {
            string result = text.Replace("软件", "軟體", StringComparison.Ordinal);
            return result == text ? null : result;
        }
    }

    /// <summary>以值比較尋找的動作（查詢的值是清單，記錄本身的相等只比較參考）。</summary>
    private sealed class RequestComparer : IEqualityComparer<ReadingFindRequest>
    {
        public static readonly RequestComparer Instance = new();

        public bool Equals(ReadingFindRequest? x, ReadingFindRequest? y) =>
            x is not null && y is not null
            && (x.Kind, x.Generation, x.ShowCurrent) == (y.Kind, y.Generation, y.ShowCurrent)
            && x.Values.SequenceEqual(y.Values, StringComparer.Ordinal);

        public int GetHashCode(ReadingFindRequest obj) => HashCode.Combine(obj.Kind, obj.Generation);
    }
}
