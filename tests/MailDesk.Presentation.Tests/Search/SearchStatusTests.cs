using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Search;
using MailDesk.Presentation.Tests.Mailbox;
using static MailDesk.Presentation.Tests.Search.SearchData;

namespace MailDesk.Presentation.Tests.Search;

/// <summary>
/// 說明列與空狀態的每個狀態與動作：搜尋中、涵蓋範圍、內文未下載、回補未完成、索引更新中、遠端搜尋的各種狀態、
/// 搜尋沒有完成與「繼續搜尋」、查詢無效、查詢已修正、「也搜尋垃圾桶與垃圾郵件」「清除條件」；舊世代的狀態不倒灌。
/// </summary>
public sealed class SearchStatusTests
{
    [Fact]
    public async Task While_the_first_page_loads_the_status_says_searching_and_cancel_leaves_the_search()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        search.Source.Gate = new TaskCompletionSource();

        search.Bar.Text = "季報";
        search.Bar.Submit();

        SearchStatusLine line = Assert.Single(search.Status.Lines);
        Assert.Equal((SearchStatusLineKind.Searching, "正在搜尋這台電腦上的郵件…", "取消"), (line.Kind, line.Text, line.Action?.Label));

        line.Action!.Execute();
        Assert.Equal(WorkInboxView, search.Workspace.CurrentView);
        Assert.Empty(search.Status.Lines);
        Assert.False(search.Status.IsVisible);
    }

    [Fact]
    public async Task A_completed_search_explains_what_it_looked_at_and_offers_trash_and_spam()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        search.Source.Data = _ => Mail.Threads(2);
        search.Source.Status = query => Completed(query, new SearchCoverage(1234, 1000, [], default));

        await search.SubmitAsync("季報");

        Assert.Equal(
            ["已搜尋這台電腦上 1,234 封郵件的標頭，其中 1,000 封有已下載的內文。", "不含只在垃圾桶或垃圾郵件中的郵件。"],
            search.Status.Lines.Select(l => l.Text));
        SearchStatusAction include = search.Status.Lines[1].Action!;
        Assert.Equal("也搜尋垃圾桶與垃圾郵件", include.Label);

        include.Execute();
        Assert.True(search.Workspace.CurrentView.SearchIncludesTrashAndSpam);
        Assert.Equal("季報", search.Workspace.CurrentView.SearchText);
        Assert.Contains(search.Bar.ScopeChips, chip => chip.Kind == SearchChipKind.TrashAndSpam);
        Assert.DoesNotContain(search.Status.Lines, l => l.Kind == SearchStatusLineKind.ExcludesTrash);
    }

    [Fact]
    public async Task Searching_inside_trash_does_not_offer_to_include_trash_and_spam()
    {
        using SearchHarness search = await new SearchHarness(new MailboxView(MailboxViewKind.Folder, Mail.Work, WorkTrash)).StartAsync();

        await search.SubmitAsync("季報");

        Assert.DoesNotContain(search.Status.Lines, l => l.Kind == SearchStatusLineKind.ExcludesTrash);
        Assert.DoesNotContain(search.Status.EmptyActions, a => a.Id == "search.includeTrashAndSpam");
    }

    [Fact]
    public async Task No_results_with_complete_coverage_offers_trash_and_spam_and_clearing_the_conditions()
    {
        using SearchHarness search = await new SearchHarness(WorkInboxView with { Filter = ThreadFilter.Unread }).StartAsync();

        await search.SubmitAsync("季報 has:attachment");

        Assert.Equal(ThreadListEmptyKind.NoSearchResults, search.List.EmptyKind);
        Assert.Equal("請改用其他關鍵字，或縮短搜尋文字。", search.List.EmptyDescription);
        Assert.Equal(["也搜尋垃圾桶與垃圾郵件", "清除條件"], search.Status.EmptyActions.Select(a => a.Label));

        search.Status.EmptyActions[1].Execute();
        Assert.Equal(WorkInboxView with { SearchText = "季報" }, search.Workspace.CurrentView);
        Assert.Equal(["也搜尋垃圾桶與垃圾郵件"], search.Status.EmptyActions.Select(a => a.Label));
    }

    [Fact]
    public async Task No_results_while_some_content_is_not_downloaded_says_so_and_that_the_server_is_being_searched()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        search.Source.Status = query => Completed(query, new SearchCoverage(50, 38, [], default)) with
        {
            Remote = [new RemoteSearchStatus(Mail.Work, RemoteSearchState.Searching, 0, false, RemoteSearchReason.None)],
        };

        await search.SubmitAsync("季報");

        Assert.Equal("已下載的內容中沒有符合的郵件；有 12 封郵件的內文尚未下載。正在搜尋伺服器。", search.List.EmptyDescription);
        Assert.Contains(search.Status.Lines, l => l.Text == "正在搜尋伺服器：青嶼科技" && l.Action is null);
    }

    [Fact]
    public async Task No_results_offline_explains_that_the_server_needs_a_connection()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        search.Source.Status = query => Completed(query, new SearchCoverage(50, 38, [], default)) with
        {
            Remote = [new RemoteSearchStatus(Mail.Work, RemoteSearchState.NotRun, 0, false, RemoteSearchReason.NeedsConnection)],
        };

        await search.SubmitAsync("季報");

        Assert.Equal(ThreadListEmptyKind.NoSearchResults, search.List.EmptyKind);
        Assert.EndsWith("需要連線才能搜尋伺服器。", search.List.EmptyDescription, StringComparison.Ordinal);
        Assert.Contains("青嶼科技：需要連線才能搜尋伺服器", search.Status.Lines.Select(l => l.Text));
    }

    [Fact]
    public async Task Unfinished_backfill_and_index_updates_are_explained_with_progress()
    {
        using SearchHarness search = await new SearchHarness(new MailboxView(MailboxViewKind.UnifiedInbox)).StartAsync();
        search.Source.Status = query => Completed(query, new SearchCoverage(10, 10, [Mail.Work, Mail.Personal], new SearchIndexProgress(25, 100, true)));

        await search.SubmitAsync("季報");

        Assert.Contains("較舊的郵件尚未同步：青嶼科技、個人信箱", search.Status.Lines.Select(l => l.Text));
        Assert.Contains("索引更新中，部分郵件可能還找不到（已完成 75%）。", search.Status.Lines.Select(l => l.Text));
        Assert.Equal("較舊的郵件尚未同步，同步之後可能找得到。", search.List.EmptyDescription);
    }

    [Fact]
    public async Task An_index_update_alone_explains_why_nothing_was_found()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        search.Source.Status = query => Completed(query, new SearchCoverage(10, 10, [], new SearchIndexProgress(5, 10, true)));

        await search.SubmitAsync("季報");

        Assert.Equal("索引更新中，部分郵件可能還找不到。", search.List.EmptyDescription);
    }

    [Fact]
    public async Task Remote_results_more_on_the_server_and_reasons_for_not_searching_are_listed_per_account()
    {
        using SearchHarness search = await new SearchHarness(new MailboxView(MailboxViewKind.UnifiedInbox)).StartAsync();
        search.Source.Data = _ => Mail.Threads(1);
        search.Source.Status = query => Completed(query, ScriptedSearchSource.Complete()) with
        {
            Remote =
            [
                new RemoteSearchStatus(Mail.Work, RemoteSearchState.Completed, 200, true, RemoteSearchReason.None),
                new RemoteSearchStatus(Mail.Personal, RemoteSearchState.NotRun, 0, false, RemoteSearchReason.NotSupported),
            ],
        };

        await search.SubmitAsync("季報");

        Assert.Equal(
            [
                "已搜尋這台電腦上 10 封郵件的標頭，其中 10 封有已下載的內文。",
                "不含只在垃圾桶或垃圾郵件中的郵件。",
                "青嶼科技：從伺服器帶回 200 封郵件",
                "青嶼科技：伺服器上還有更多符合的郵件",
                "個人信箱：伺服器不支援這個搜尋",
                "伺服器只比對送出的文字；所有結果都由這台電腦再比對一次。",
            ],
            search.Status.Lines.Select(l => l.Text));
        SearchStatusAction more = search.Status.Lines[3].Action!;
        Assert.Equal("再找 200 封", more.Label);

        more.Execute();
        Assert.Equal([Mail.Work], search.Source.LastSearch!.MoreRequests);
    }

    [Theory]
    [InlineData(RemoteSearchReason.LocalConditionsOnly, "查詢只有這台電腦就能判斷的條件，不搜尋伺服器。")]
    [InlineData(RemoteSearchReason.NotSyncing, "青嶼科技：帳號沒有在同步，不搜尋伺服器")]
    [InlineData(RemoteSearchReason.Failed, "青嶼科技：搜尋伺服器失敗，這台電腦上的結果不受影響")]
    public async Task Each_reason_for_not_searching_the_server_is_explained(RemoteSearchReason reason, string text)
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        search.Source.Status = query => Completed(query, ScriptedSearchSource.Complete()) with
        {
            Remote = [new RemoteSearchStatus(Mail.Work, RemoteSearchState.NotRun, 0, false, reason)],
        };

        await search.SubmitAsync("is:unread");

        Assert.Contains(text, search.Status.Lines.Select(l => l.Text));
        Assert.DoesNotContain(search.Status.Lines, l => l.Text.StartsWith("伺服器只比對", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Remote_progress_published_later_updates_the_lines_and_can_be_cancelled_when_supported()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        search.Source.CancellableServerSearch = true;
        await search.SubmitAsync("季報");
        var query = (CancellableSearchQuery)search.Source.LastSearch!;

        query.Publish(query.Status with { Remote = [new RemoteSearchStatus(Mail.Work, RemoteSearchState.Searching, 3, false, RemoteSearchReason.None)] });

        SearchStatusLine searching = Assert.Single(search.Status.Lines, l => l.Text == "正在搜尋伺服器：青嶼科技");
        Assert.Equal("取消", searching.Action?.Label);
        searching.Action!.Execute();
        Assert.Equal(1, query.CancelCalls);
    }

    [Fact]
    public async Task An_incomplete_search_offers_to_keep_searching_without_the_time_budget()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        search.Source.Status = query => query.TimeBudgetDisabled
            ? Completed(query, ScriptedSearchSource.Complete())
            : new SearchListStatus(query.Generation, SearchResultState.Incomplete, SearchQueryParser.Parse(query.View.SearchText), null);
        search.Source.Data = _ => Mail.Threads(3);

        await search.SubmitAsync("季報");

        Assert.Equal(ThreadListEmptyKind.IncompleteSearch, search.List.EmptyKind);
        SearchStatusAction keepSearching = Assert.Single(search.Status.EmptyActions);
        Assert.Equal("繼續搜尋", keepSearching.Label);

        keepSearching.Execute();
        await search.List.CurrentLoad;

        ScriptedSearchQuery last = search.Source.LastSearch!;
        Assert.True(last.TimeBudgetDisabled);
        Assert.Equal(2, last.Loads);
        Assert.Equal(3, search.List.Rows.Count);
        Assert.Null(search.List.EmptyKind);
        Assert.Empty(search.Status.EmptyActions);
    }

    [Fact]
    public async Task An_invalid_query_lists_each_invalid_term_with_its_reason()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        search.Source.Status = query => new SearchListStatus(query.Generation, SearchResultState.Invalid, SearchQueryParser.Parse(query.View.SearchText), null);

        await search.SubmitAsync("larger:huge is:maybe 季報");

        Assert.Equal(ThreadListEmptyKind.InvalidSearch, search.List.EmptyKind);
        Assert.Equal(
            ["「larger:huge」：要寫成數字，可以加 k 或 m", "「is:maybe」：不是可以使用的值"],
            search.Status.Lines.Select(l => l.Text));
    }

    [Fact]
    public async Task Corrections_to_the_typed_query_are_explained()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();

        await search.SubmitAsync("foo:bar 季報) OR");

        Assert.Equal(
            ["已修正查詢：「foo」不是欄位，當作文字搜尋", "已修正查詢：多餘的右括號已忽略", "已修正查詢：缺少條件的「OR」已忽略"],
            search.Status.Lines.Where(l => l.Kind == SearchStatusLineKind.Corrected).Select(l => l.Text));
    }

    [Fact]
    public async Task A_status_published_by_the_previous_search_does_not_reach_the_new_one()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        await search.SubmitAsync("季報");
        ScriptedSearchQuery first = search.Source.LastSearch!;
        await search.SubmitAsync("合約");
        IReadOnlyList<SearchStatusLine> before = search.Status.Lines;

        first.Publish(first.Status with { Remote = [new RemoteSearchStatus(Mail.Work, RemoteSearchState.Completed, 9, true, RemoteSearchReason.None)] });

        Assert.Same(before, search.Status.Lines);
        Assert.DoesNotContain(search.Status.Lines, l => l.Kind == SearchStatusLineKind.Remote);
        Assert.True(first.IsDisposed);
    }

    [Fact]
    public async Task The_status_line_is_empty_outside_search_results()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        await search.SubmitAsync("季報");
        Assert.True(search.Status.IsVisible);

        search.Workspace.GoBack();

        Assert.False(search.Status.IsVisible);
        Assert.Empty(search.Status.EmptyActions);
    }

    [Fact]
    public async Task Without_local_search_the_box_and_the_list_still_work_with_no_status_to_show()
    {
        using SearchHarness search = await new SearchHarness(withStores: false).StartAsync();
        search.Source.WithoutSearchStatus = true;
        search.Source.Data = view => view.IsSearch ? Mail.Threads(2) : [];

        await search.SubmitAsync("季報 is:unread");

        Assert.Null(search.List.SearchStatus);
        Assert.Equal(2, search.List.Rows.Count);
        Assert.Empty(search.Status.Lines);
        Assert.Equal(["未讀"], search.Bar.ConditionChips.Select(c => c.Label));
        Assert.Empty(search.Failures);
    }

    private static SearchListStatus Completed(ScriptedSearchQuery query, SearchCoverage coverage) =>
        new(query.Generation, SearchResultState.Completed, SearchQueryParser.Parse(query.View.SearchText), coverage);
}
