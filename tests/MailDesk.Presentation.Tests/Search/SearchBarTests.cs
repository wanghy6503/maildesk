using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Presentation.Search;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Search.SearchData;

namespace MailDesk.Presentation.Tests.Search;

/// <summary>
/// 搜尋欄：範圍 chip 的內容與移除後的檢視描述、篩選 chip、條件 chip 的產生與移除、送出時合併 chip 與文字、
/// 組字期間不送出也不更新建議、解析器的修正與無效的條件。
/// </summary>
public sealed class SearchBarTests
{
    private static readonly MailboxView UnifiedInbox = new(MailboxViewKind.UnifiedInbox);

    [Fact]
    public async Task A_folder_scope_shows_the_folder_and_the_account_and_both_can_be_removed()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();

        Assert.Equal(["收件匣", "青嶼科技"], search.Bar.ScopeChips.Select(c => c.Label));
        Assert.Equal([SearchChipKind.Location, SearchChipKind.Account], search.Bar.ScopeChips.Select(c => c.Kind));
        Assert.All(search.Bar.ScopeChips, chip => Assert.True(chip.IsRemovable));
        Assert.Equal("移除「收件匣」", search.Bar.ScopeChips[0].RemoveName);
    }

    [Theory]
    [InlineData(MailboxViewKind.UnifiedInbox, "所有帳號的收件匣", true)]
    [InlineData(MailboxViewKind.Starred, "所有帳號的星號", true)]
    [InlineData(MailboxViewKind.AllMail, "所有郵件", false)]
    public async Task A_cross_account_scope_is_one_chip_and_all_mail_cannot_be_widened(MailboxViewKind kind, string label, bool removable)
    {
        using SearchHarness search = await new SearchHarness(new MailboxView(kind)).StartAsync();

        SearchChip chip = Assert.Single(search.Bar.ScopeChips);
        Assert.Equal((label, removable), (chip.Label, chip.IsRemovable));
    }

    [Fact]
    public async Task Removing_scope_chips_before_searching_widens_the_next_search_without_switching_the_list()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();

        search.Bar.Remove(search.Bar.ScopeChips[0]);

        Assert.Equal(WorkInboxView, search.Workspace.CurrentView);
        Assert.Equal(new MailboxView(MailboxViewKind.AllMail, Mail.Work), search.Bar.Scope);
        Assert.Equal(["所有郵件", "青嶼科技"], search.Bar.ScopeChips.Select(c => c.Label));

        search.Bar.Remove(search.Bar.ScopeChips[1]);
        Assert.Equal(new MailboxView(MailboxViewKind.AllMail), search.Bar.Scope);

        await search.SubmitAsync("季報");
        Assert.Equal(new MailboxView(MailboxViewKind.AllMail) { SearchText = "季報" }, search.Workspace.CurrentView);
        Assert.True(search.Workspace.GoBack());
        Assert.Equal(WorkInboxView, search.Workspace.CurrentView);
    }

    [Fact]
    public async Task Removing_scope_chips_in_search_results_searches_wider_without_another_back_record()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        await search.SubmitAsync("季報");

        search.Bar.Remove(search.Bar.ScopeChips.Single(c => c.Kind == SearchChipKind.Location));
        Assert.Equal(new MailboxView(MailboxViewKind.AllMail, Mail.Work) { SearchText = "季報" }, search.Workspace.CurrentView);

        search.Bar.Remove(search.Bar.ScopeChips.Single(c => c.Kind == SearchChipKind.Account));
        Assert.Equal(new MailboxView(MailboxViewKind.AllMail) { SearchText = "季報" }, search.Workspace.CurrentView);
        Assert.False(Assert.Single(search.Bar.ScopeChips).IsRemovable);

        Assert.Equal([BackEntryKind.SearchResults], search.Workspace.BackStack);
        Assert.True(search.Workspace.GoBack());
        Assert.Equal(WorkInboxView, search.Workspace.CurrentView);
    }

    [Fact]
    public async Task The_list_filter_is_a_removable_chip_that_the_search_keeps()
    {
        using SearchHarness search = await new SearchHarness(WorkInboxView with { Filter = ThreadFilter.Unread }).StartAsync();

        Assert.Equal(["未讀"], search.Bar.ConditionChips.Select(c => c.Label));
        await search.SubmitAsync("季報");
        Assert.Equal(ThreadFilter.Unread, search.Workspace.CurrentView.Filter);

        search.Bar.Remove(Assert.Single(search.Bar.ConditionChips));

        Assert.Equal(WorkInboxView with { SearchText = "季報" }, search.Workspace.CurrentView);
        Assert.Empty(search.Bar.ConditionChips);
    }

    [Fact]
    public async Task Conditions_at_the_top_level_become_chips_and_the_rest_stays_as_text()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();

        await search.SubmitAsync("from:ming@example.com 季報 -has:attachment after:2026-01-01");

        Assert.Equal("from:ming@example.com 季報 -has:attachment after:2026-01-01", search.Workspace.CurrentView.SearchText);
        Assert.Equal(["寄件者：ming@example.com", "排除：有附件", "2026-01-01 起"], search.Bar.ConditionChips.Select(c => c.Label));
        Assert.All(search.Bar.ConditionChips, chip => Assert.Equal(SearchChipKind.Condition, chip.Kind));
        Assert.Equal("季報", search.Bar.Text);
    }

    [Fact]
    public async Task Conditions_inside_an_or_group_stay_in_the_text_so_the_query_keeps_its_meaning()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();

        await search.SubmitAsync("(from:a@example.com OR from:b@example.com) is:unread");

        Assert.Equal(["未讀"], search.Bar.ConditionChips.Select(c => c.Label));
        Assert.Equal("(from:a@example.com OR from:b@example.com)", search.Bar.Text);

        await search.SubmitAsync(search.Bar.Text + " 合約");
        Assert.Equal("is:unread (from:a@example.com OR from:b@example.com) 合約", search.Workspace.CurrentView.SearchText);
    }

    [Fact]
    public async Task Removing_a_condition_searches_again_without_it_and_without_another_back_record()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        await search.SubmitAsync("from:ming@example.com 季報 has:attachment");

        search.Bar.Remove(search.Bar.ConditionChips.Single(c => c.Label == "有附件"));
        await search.List.CurrentLoad;

        Assert.Equal(WorkInboxView with { SearchText = "from:ming@example.com 季報" }, search.Workspace.CurrentView);
        Assert.Equal([BackEntryKind.SearchResults], search.Workspace.BackStack);
        Assert.Equal(["寄件者：ming@example.com"], search.Bar.ConditionChips.Select(c => c.Label));
    }

    [Fact]
    public async Task Removing_the_only_condition_left_leaves_the_search_results()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        await search.SubmitAsync("is:unread");

        search.Bar.Remove(Assert.Single(search.Bar.ConditionChips));

        Assert.Equal(WorkInboxView, search.Workspace.CurrentView);
        Assert.Empty(search.Workspace.BackStack);
    }

    [Fact]
    public async Task Submitting_again_searches_the_chips_and_the_new_text_in_the_same_scope()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        await search.SubmitAsync("from:ming@example.com 季報");

        await search.SubmitAsync("合約 OR 報價");

        Assert.Equal(WorkInboxView with { SearchText = "from:ming@example.com (合約 OR 報價)" }, search.Workspace.CurrentView);
        Assert.Equal([BackEntryKind.SearchResults], search.Workspace.BackStack);
    }

    [Fact]
    public async Task Submitting_an_empty_box_with_no_chips_leaves_the_search_results()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        await search.SubmitAsync("季報");

        await search.SubmitAsync("   ");

        Assert.Equal(WorkInboxView, search.Workspace.CurrentView);
    }

    [Fact]
    public async Task While_composing_enter_does_not_search_and_suggestions_wait_for_the_composition_to_end()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        search.Bar.IsComposing = true;

        search.Bar.Text = "王";
        search.Bar.Submit();
        await search.Bar.CurrentSuggestions;

        Assert.Equal(WorkInboxView, search.Workspace.CurrentView);
        Assert.Empty(search.Recipients.Calls);
        Assert.Empty(search.Bar.Suggestions);

        search.Bar.Text = "王小";
        search.Bar.IsComposing = false;
        await search.Bar.CurrentSuggestions;

        (IReadOnlyList<AccountId> accounts, string query) = Assert.Single(search.Recipients.Calls);
        Assert.Equal([Mail.Work], accounts);
        Assert.Equal("王小", query);
        Assert.Equal("王小明", Assert.Single(search.Bar.Suggestions, s => s.Kind == SearchSuggestionKind.Contact).Label);
    }

    [Fact]
    public async Task Corrections_made_to_the_typed_text_are_kept_for_that_search_only()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();

        await search.SubmitAsync("(季報 \"合約");

        Assert.Equal(
            [SearchCorrectionKind.UnclosedQuote, SearchCorrectionKind.UnclosedParenthesis],
            search.Bar.Corrections.Select(c => c.Kind).Order());
        Assert.Equal("季報 \"合約\"", search.Workspace.CurrentView.SearchText);

        search.Workspace.NavigateTo(UnifiedInbox);
        Assert.Empty(search.Bar.Corrections);
    }

    [Fact]
    public async Task An_invalid_condition_is_marked_with_its_reason_from_the_current_search()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        search.Source.Status = query => new SearchListStatus(
            query.Generation,
            SearchResultState.Invalid,
            SearchQueryParser.Parse(query.View.SearchText, new SearchLocationCatalog([])),
            null);

        await search.SubmitAsync("in:nowhere after:2026-13-40 季報");

        Assert.Equal(
            ["位置：nowhere：找不到這個資料夾、標籤或檢視", "2026-13-40 起：日期要寫成 YYYY-MM-DD、YYYY/MM/DD、today 或 yesterday"],
            search.Bar.ConditionChips.Select(c => c.AutomationName));
        Assert.All(search.Bar.ConditionChips, chip => Assert.NotNull(chip.Problem));
    }

    [Fact]
    public async Task Text_terms_that_are_not_negated_are_the_terms_to_highlight()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();

        await search.SubmitAsync("季報 subject:\"年度 計畫\" -草稿 body:合約 from:ming@example.com (報價 OR 季報)");

        Assert.Equal(["季報", "年度 計畫", "合約", "報價"], search.Bar.HighlightTerms);
        search.Workspace.Search(string.Empty);
        Assert.Empty(search.Bar.HighlightTerms);
    }
}
