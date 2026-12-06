using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Presentation.Search;
using MailDesk.Presentation.Tests.Mailbox;
using static MailDesk.Presentation.Tests.Search.SearchData;

namespace MailDesk.Presentation.Tests.Search;

/// <summary>
/// 建議：空白時的最近的搜尋（可清除）與運算子提示、欄位名稱的補全、聯絡人、資料夾與標籤、日期；
/// 最多 8 項；讀取可以取消，過期的結果不顯示。
/// </summary>
public sealed class SearchSuggestionTests
{
    [Fact]
    public async Task An_empty_box_offers_operator_hints_when_there_are_no_recent_searches()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();

        search.Bar.RequestSuggestions();
        await search.Bar.CurrentSuggestions;

        Assert.Equal(
            ["from:", "to:", "subject:", "in:", "after:", "before:", "has:attachment", "is:unread"],
            search.Bar.Suggestions.Select(s => s.Label));
        Assert.All(search.Bar.Suggestions, s => Assert.Equal(SearchSuggestionKind.Operator, s.Kind));
        Assert.Equal("from: (寄件者)", search.Bar.Suggestions[0].ToString());
    }

    [Fact]
    public async Task An_empty_box_lists_recent_searches_first_then_the_clear_item_and_stays_within_eight()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        for (int i = 1; i <= 7; i++)
        {
            await search.Recents!.RecordAsync($"查詢{i}", WorkInboxView, SearchHarness.Token);
        }

        search.Bar.RequestSuggestions();
        await search.Bar.CurrentSuggestions;

        IReadOnlyList<SearchSuggestion> suggestions = search.Bar.Suggestions;
        Assert.Equal(SearchSuggestionEngine.MaxSuggestions, suggestions.Count);
        Assert.Equal(["查詢7", "查詢6", "查詢5", "查詢4", "查詢3"], suggestions.Take(5).Select(s => s.Label));
        Assert.Equal("收件匣．青嶼科技", suggestions[0].Detail);
        Assert.Equal(SearchSuggestionKind.ClearRecentSearches, suggestions[5].Kind);
        Assert.Equal(["from:", "to:"], suggestions.Skip(6).Select(s => s.Label));
    }

    [Fact]
    public async Task Clearing_recent_searches_empties_them_and_refreshes_the_suggestions()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        await search.Recents!.RecordAsync("季報", WorkInboxView, SearchHarness.Token);
        search.Bar.RequestSuggestions();
        await search.Bar.CurrentSuggestions;

        search.Bar.Choose(search.Bar.Suggestions.Single(s => s.Kind == SearchSuggestionKind.ClearRecentSearches));
        await search.Bar.CurrentSuggestions;

        Assert.Empty(search.Recents.Items);
        Assert.DoesNotContain(search.Bar.Suggestions, s => s.Kind is SearchSuggestionKind.RecentSearch or SearchSuggestionKind.ClearRecentSearches);
    }

    [Fact]
    public async Task Submitting_records_the_query_and_its_scope_as_a_recent_search()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();

        await search.SubmitAsync("from:ming@example.com 季報");

        RecentSearch recent = Assert.Single(search.Recents!.Items);
        Assert.Equal(("from:ming@example.com 季報", WorkInboxView), (recent.QueryText, recent.Scope));
    }

    [Fact]
    public async Task Choosing_a_recent_search_runs_it_in_its_own_scope_or_here_when_that_scope_is_gone()
    {
        using SearchHarness search = await new SearchHarness(new MailboxView(MailboxViewKind.UnifiedInbox)).StartAsync();
        await search.Recents!.RecordAsync("季報", WorkInboxView, SearchHarness.Token);
        await search.Recents.RecordAsync("合約", new MailboxView(MailboxViewKind.Folder, new AccountId(99), new FolderId(999)), SearchHarness.Token);
        search.Bar.RequestSuggestions();
        await search.Bar.CurrentSuggestions;

        search.Bar.Choose(search.Bar.Suggestions.Single(s => s.Label == "季報"));
        Assert.Equal(WorkInboxView with { SearchText = "季報" }, search.Workspace.CurrentView);

        search.Workspace.GoBack();
        search.Bar.RequestSuggestions();
        await search.Bar.CurrentSuggestions;
        search.Bar.Choose(search.Bar.Suggestions.Single(s => s.Label == "合約"));
        Assert.Equal(new MailboxView(MailboxViewKind.UnifiedInbox) { SearchText = "合約" }, search.Workspace.CurrentView);
    }

    [Fact]
    public async Task A_partial_field_name_is_completed_without_searching()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();

        search.Bar.Text = "季報 -fr";
        await search.Bar.CurrentSuggestions;

        SearchSuggestion field = Assert.Single(search.Bar.Suggestions);
        Assert.Equal((SearchSuggestionKind.FieldName, "from:", "季報 -from:", false), (field.Kind, field.Label, field.Text, field.Executes));

        search.Bar.Choose(field);
        await search.Bar.CurrentSuggestions;
        Assert.Equal("季報 -from:", search.Bar.Text);
        Assert.Equal(WorkInboxView, search.Workspace.CurrentView);
    }

    [Fact]
    public async Task Sender_values_suggest_contacts_by_frequency_from_the_scope_account_and_choosing_one_searches()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();

        search.Bar.Text = "季報 from:m";
        await search.Bar.CurrentSuggestions;

        Assert.Equal(["王小明", "林美"], search.Bar.Suggestions.Select(s => s.Label));
        Assert.Equal("ming@example.com", search.Bar.Suggestions[0].Detail);
        Assert.Equal([Mail.Work], Assert.Single(search.Recipients.Calls).Accounts);

        search.Bar.Choose(search.Bar.Suggestions[0]);
        await search.List.CurrentLoad;

        Assert.Equal(WorkInboxView with { SearchText = "季報 from:ming@example.com" }, search.Workspace.CurrentView);
    }

    [Fact]
    public async Task Contacts_come_from_every_account_when_the_scope_is_all_accounts()
    {
        using SearchHarness search = await new SearchHarness(new MailboxView(MailboxViewKind.UnifiedInbox)).StartAsync();

        search.Bar.Text = "to:boss";
        await search.Bar.CurrentSuggestions;

        Assert.Equal([Mail.Work, Mail.Personal], Assert.Single(search.Recipients.Calls).Accounts);
        SearchSuggestion contact = Assert.Single(search.Bar.Suggestions);
        Assert.Equal(("boss@example.net", null, "to:boss@example.net "), (contact.Label, contact.Detail, contact.Text));
    }

    [Fact]
    public async Task Location_values_suggest_folders_and_labels_in_folder_pane_order()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();

        search.Bar.Text = "in:";
        await search.Bar.CurrentSuggestions;

        Assert.Equal(
            ["收件匣", "星號", "草稿", "寄件備份", "所有郵件", "專案 2026", "垃圾桶", "垃圾郵件"],
            search.Bar.Suggestions.Select(s => s.Label));
        Assert.Equal("in:\"專案 2026\" ", search.Bar.Suggestions[5].Text);
        Assert.Equal("青嶼科技", search.Bar.Suggestions[5].Detail);

        search.Bar.Text = "label:旅";
        await search.Bar.CurrentSuggestions;
        SearchSuggestion travel = Assert.Single(search.Bar.Suggestions);
        Assert.Equal(("旅行", "in:旅行 "), (travel.Label, travel.Text));
    }

    [Fact]
    public async Task Date_values_suggest_today_yesterday_and_dates_a_while_ago()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();

        search.Bar.Text = "after:";
        await search.Bar.CurrentSuggestions;

        Assert.Equal(["今天", "昨天", "7 天前", "30 天前", "一年前"], search.Bar.Suggestions.Select(s => s.Label));
        Assert.Equal(["after:today ", "after:yesterday ", "after:2026-12-17 ", "after:2026-11-24 ", "after:2025-12-24 "], search.Bar.Suggestions.Select(s => s.Text));

        search.Bar.Text = "before:y";
        await search.Bar.CurrentSuggestions;
        Assert.Equal("before:yesterday ", Assert.Single(search.Bar.Suggestions).Text);
    }

    [Fact]
    public async Task Free_text_of_two_characters_or_more_suggests_matching_contacts()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();

        search.Bar.Text = "王";
        await search.Bar.CurrentSuggestions;
        Assert.Empty(search.Bar.Suggestions);
        Assert.Empty(search.Recipients.Calls);

        search.Bar.Text = "王小";
        await search.Bar.CurrentSuggestions;
        SearchSuggestion contact = Assert.Single(search.Bar.Suggestions);
        Assert.Equal((SearchSuggestionKind.Contact, "ming@example.com ", true), (contact.Kind, contact.Text, contact.Executes));
    }

    [Fact]
    public async Task A_stale_answer_is_dropped_and_its_request_is_cancelled()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        search.Recipients.Held.Add("mi");

        search.Bar.Text = "mi";
        Task first = search.Bar.CurrentSuggestions;
        search.Bar.Text = "mei";
        await search.Bar.CurrentSuggestions;
        search.Recipients.Release("mi");
        await first;

        Assert.True(search.Recipients.Tokens[0].IsCancellationRequested);
        Assert.Equal(["林美"], search.Bar.Suggestions.Select(s => s.Label));
    }

    [Fact]
    public async Task Leaving_the_view_cancels_pending_suggestions_and_clears_them()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        search.Recipients.Held.Add("mi");
        search.Bar.Text = "mi";
        Task pending = search.Bar.CurrentSuggestions;

        search.Workspace.NavigateTo(new MailboxView(MailboxViewKind.Starred));
        search.Recipients.Release("mi");
        await pending;

        Assert.True(search.Recipients.Tokens[0].IsCancellationRequested);
        Assert.Empty(search.Bar.Suggestions);
    }

    [Fact]
    public async Task Suggestions_are_capped_at_eight()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        for (int i = 0; i < 12; i++)
        {
            search.Recipients.All.Add(new($"person{i}@example.com", $"Person {i}", 1, DateTimeOffset.UnixEpoch));
        }

        search.Bar.Text = "from:person";
        await search.Bar.CurrentSuggestions;

        Assert.Equal(SearchSuggestionEngine.MaxSuggestions, search.Bar.Suggestions.Count);
    }

    [Fact]
    public void The_word_being_typed_starts_after_the_last_space_or_parenthesis_outside_quotes()
    {
        Assert.Equal(0, SearchSuggestionEngine.CurrentWordStart("from:a"));
        Assert.Equal(3, SearchSuggestionEngine.CurrentWordStart("季報 in:"));
        Assert.Equal(1, SearchSuggestionEngine.CurrentWordStart("(from:"));
        Assert.Equal(3, SearchSuggestionEngine.CurrentWordStart("季報 in:\"My Fol"));
        Assert.Equal(3, SearchSuggestionEngine.CurrentWordStart("季報 subject:\"a \\\" b"));
    }

    [Fact]
    public async Task Without_contacts_or_recent_searches_the_suggestions_still_work()
    {
        var engine = new SearchSuggestionEngine(null, null, TimeProvider.System);

        IReadOnlyList<SearchSuggestion> empty = await engine.SuggestAsync(string.Empty, WorkInboxView, null, SearchHarness.Token);
        IReadOnlyList<SearchSuggestion> words = await engine.SuggestAsync("王小", WorkInboxView, null, SearchHarness.Token);
        IReadOnlyList<SearchSuggestion> folders = await engine.SuggestAsync("in:", WorkInboxView, null, SearchHarness.Token);

        Assert.Equal(8, empty.Count);
        Assert.Empty(words);
        Assert.Empty(folders);
    }
}
