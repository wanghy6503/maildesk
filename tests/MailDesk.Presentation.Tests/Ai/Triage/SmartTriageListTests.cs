using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Ai.Triage;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Ai.Triage;

/// <summary>
/// 清單列的重點與提示：只查詢本機已有的結果（捲動與載入更多不執行任何 AI），沒有重點時顯示卡片的一行說明，
/// 有新結果與新郵件時更新，輔助名稱讀出重點與提示。
/// </summary>
public sealed class SmartTriageListTests : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly FakeTriageResults _results = new();
    private readonly FakeThreadSource _source = new();
    private readonly QueuedSynchronizationContext _ui = new();
    private readonly ThreadListViewModel _list;

    public SmartTriageListTests()
    {
        _list = new ThreadListViewModel(
            new WorkspaceContext(new MailboxView(MailboxViewKind.UnifiedInbox)),
            _source,
            new FakeDirectory(),
            Mail.NoSync(),
            new FixedTimeProvider(FixedTimeProvider.Thursday),
            new InlineSynchronizationContext(),
            pageSize: 2);
    }

    public void Dispose()
    {
        _list.Dispose();
        _culture.Dispose();
    }

    [Fact]
    public async Task Rows_show_the_cached_gist_and_the_hint_and_read_them_out()
    {
        _source.Data = _ => [Mail.Thread(1), Mail.Thread(2)];
        _results.Latest[new ThreadId(1)] = FakeTriageResults.Result(1, "王小明想確認週五的會議時間", AiNeedsAction.Yes);
        using SmartTriageListDecorator decorator = await AttachAsync();

        ThreadRowViewModel first = _list.Rows[0];
        Assert.Equal("王小明想確認週五的會議時間", first.Gist);
        Assert.Equal("可能需要處理", first.TriageHint);
        Assert.Contains("可能需要處理，AI 重點：王小明想確認週五的會議時間", first.AutomationName, StringComparison.Ordinal);
        Assert.Null(_list.Rows[1].Gist);
        Assert.Null(_list.Rows[1].TriageHint);
        Assert.Equal([[new ThreadId(1), new ThreadId(2)]], _results.LatestQueries);
    }

    [Fact]
    public async Task A_card_without_a_gist_is_shown_as_one_line_and_needs_no_hint()
    {
        _source.Data = _ => [Mail.Thread(1)];
        _results.Latest[new ThreadId(1)] = FakeTriageResults.Result(
            1,
            null,
            card: new SmartTriageCard(SmartTriageCardKind.Parcel) { Carrier = "Example Express", TrackingNumber = "EX123" },
            origin: SmartTriageOrigin.Markup);
        using SmartTriageListDecorator decorator = await AttachAsync();

        Assert.Equal("包裹：Example Express · EX123", _list.Rows[0].Gist);
        Assert.Null(_list.Rows[0].TriageHint);
    }

    [Fact]
    public async Task Loading_more_rows_only_reads_local_results_for_the_new_rows()
    {
        _source.Data = _ => [Mail.Thread(1), Mail.Thread(2), Mail.Thread(3)];
        using SmartTriageListDecorator decorator = await AttachAsync();

        await _list.LoadMoreAsync(TestContext.Current.CancellationToken);
        _ui.RunAll();
        await decorator.CurrentRefresh;

        Assert.Equal([[new ThreadId(1), new ThreadId(2)], [new ThreadId(3)]], _results.LatestQueries);
    }

    [Fact]
    public async Task A_new_result_from_the_background_updates_the_row()
    {
        _source.Data = _ => [Mail.Thread(1)];
        using SmartTriageListDecorator decorator = await AttachAsync();
        Assert.Null(_list.Rows[0].Gist);

        _results.Latest[new ThreadId(1)] = FakeTriageResults.Result(1, "新的重點");
        _results.Raise(new ThreadId(1), new ThreadId(99));
        _ui.RunAll();
        await decorator.CurrentRefresh;

        Assert.Equal("新的重點", _list.Rows[0].Gist);
        Assert.Equal([new ThreadId(1)], _results.LatestQueries[^1]);
    }

    [Fact]
    public async Task A_new_message_in_the_thread_reads_the_result_again_but_refreshing_the_times_does_not()
    {
        _source.Data = _ => [Mail.Thread(1)];
        _results.Latest[new ThreadId(1)] = FakeTriageResults.Result(1, "請回覆", AiNeedsAction.Yes);
        using SmartTriageListDecorator decorator = await AttachAsync();

        _list.RefreshTimes();
        _ui.RunAll();
        Assert.Single(_results.LatestQueries);

        _results.Latest[new ThreadId(1)] = FakeTriageResults.Result(1, "請回覆", AiNeedsAction.No);
        _source.Last.Emit([new ThreadId(1)], updated: [Mail.Thread(1, messageCount: 2, time: FixedTimeProvider.Thursday)]);
        _ui.RunAll();
        await decorator.CurrentRefresh;

        Assert.Equal(2, _results.LatestQueries.Count);
        Assert.Null(_list.Rows[0].TriageHint);
    }

    private async Task<SmartTriageListDecorator> AttachAsync()
    {
        var decorator = new SmartTriageListDecorator(_list, _results, _ui);
        await _list.ActivateAsync(TestContext.Current.CancellationToken);
        _ui.RunAll();
        await decorator.CurrentRefresh;
        return decorator;
    }
}
