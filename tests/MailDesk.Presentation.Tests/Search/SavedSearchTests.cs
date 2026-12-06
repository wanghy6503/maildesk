using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Search;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Search.SearchData;

namespace MailDesk.Presentation.Tests.Search;

/// <summary>已儲存的搜尋：儲存（預設名稱是查詢文字）、可用性、開啟（加入返回堆疊）、重新命名、刪除、調整順序與範圍失效。</summary>
public sealed class SavedSearchTests
{
    [Fact]
    public async Task Saving_keeps_the_query_and_scope_named_after_the_query_and_offers_to_rename()
    {
        using SearchHarness search = await new SearchHarness(WorkInboxView with { Filter = ThreadFilter.Unread }).StartAsync();
        await search.SubmitAsync("from:ming@example.com 季報");
        Assert.False(search.SavedSearches.HasItems);

        search.SavedSearches.SaveCurrent();
        await search.SavedSearches.CurrentWork;

        SavedSearch saved = Assert.Single(search.Saved!.Items);
        Assert.Equal(("from:ming@example.com 季報", "from:ming@example.com 季報", WorkInboxView with { Filter = ThreadFilter.Unread }), (saved.Name, saved.QueryText, saved.Scope));
        SavedSearchItemViewModel item = Assert.Single(search.SavedSearches.Items);
        Assert.True(search.SavedSearches.HasItems);
        Assert.True(item.IsCurrent);
        Assert.Equal("收件匣．青嶼科技．未讀", item.Detail);
        Assert.Equal("已儲存搜尋「from:ming@example.com 季報」。", search.Toasts.CurrentToast!.Message);
        Assert.Equal("重新命名", search.Toasts.CurrentToast.Action!.Label);
    }

    [Fact]
    public async Task Saving_is_available_only_for_search_results_with_somewhere_to_keep_them()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        Assert.Equal("先搜尋，才能儲存這個搜尋", search.SavedSearches.FindUnavailableReason(CommandIds.SaveSearch));

        await search.SubmitAsync("季報");
        Assert.Null(search.SavedSearches.FindUnavailableReason(CommandIds.SaveSearch));
        Assert.Null(search.SavedSearches.FindUnavailableReason(CommandIds.Archive));

        using SearchHarness sample = await new SearchHarness(withStores: false).StartAsync();
        await sample.SubmitAsync("季報");
        Assert.Equal("範例資料不能儲存搜尋", sample.SavedSearches.FindUnavailableReason(CommandIds.SaveSearch));
        Assert.False(sample.SavedSearches.HasItems);
        sample.SavedSearches.SaveCurrent();
        Assert.Null(sample.Toasts.CurrentToast);
    }

    [Fact]
    public async Task The_save_command_is_bound_to_saving_the_current_search()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        var registry = new CommandRegistry(WorkspaceCommands.Create());
        search.SavedSearches.BindCommand(registry);
        await search.SubmitAsync("季報");

        Assert.DoesNotContain(registry.FindIncompleteCommands(), c => c.Id == CommandIds.SaveSearch);
        Assert.Equal("儲存這個搜尋", registry.Get(CommandIds.SaveSearch).Title);
        Assert.Equal(CommandScope.Window, registry.Get(CommandIds.SaveSearch).Scope);
    }

    [Fact]
    public async Task Opening_a_saved_search_runs_it_in_its_scope_as_a_new_search_that_back_undoes()
    {
        using SearchHarness search = await new SearchHarness(new MailboxView(MailboxViewKind.Starred)).StartAsync();
        await search.Saved!.CreateAsync("季報", "季報 has:attachment", WorkInboxView, SearchHarness.Token);
        await search.SavedSearches.CurrentWork;
        SavedSearchItemViewModel item = Assert.Single(search.SavedSearches.Items);

        search.SavedSearches.Open(item);
        await search.List.CurrentLoad;

        Assert.Equal(WorkInboxView with { SearchText = "季報 has:attachment" }, search.Workspace.CurrentView);
        Assert.Equal([BackEntryKind.SearchResults], search.Workspace.BackStack);
        Assert.True(item.IsCurrent);
        Assert.Equal(["有附件"], search.Bar.ConditionChips.Select(c => c.Label));
        Assert.True(search.Workspace.GoBack());
        Assert.Equal(new MailboxView(MailboxViewKind.Starred), search.Workspace.CurrentView);
        Assert.False(item.IsCurrent);
    }

    [Fact]
    public async Task Renaming_opens_a_name_box_that_rejects_an_empty_name()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        await search.Saved!.CreateAsync("季報", "季報", WorkInboxView, SearchHarness.Token);
        await search.SavedSearches.CurrentWork;

        search.SavedSearches.Rename(Assert.Single(search.SavedSearches.Items));
        var dialog = Assert.IsType<SavedSearchNameViewModel>(Assert.Single(search.Overlays.Shown));
        Assert.Equal(("季報", "查詢：季報"), (dialog.Name, dialog.Description));

        dialog.Name = "  ";
        dialog.Submit();
        Assert.True(dialog.IsOpen);
        Assert.Equal("名稱不能是空白", dialog.NameError);

        dialog.Name = " 每季報告 ";
        dialog.Submit();
        await dialog.CurrentWork;
        await search.SavedSearches.CurrentWork;

        Assert.False(dialog.IsOpen);
        Assert.Equal("每季報告", Assert.Single(search.Saved.Items).Name);
        Assert.Equal("每季報告", Assert.Single(search.SavedSearches.Items).Name);
    }

    [Fact]
    public async Task Deleting_removes_the_item_and_hides_the_section_when_it_was_the_last()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        await search.Saved!.CreateAsync("季報", "季報", WorkInboxView, SearchHarness.Token);
        await search.SavedSearches.CurrentWork;

        search.SavedSearches.Delete(Assert.Single(search.SavedSearches.Items));
        await search.SavedSearches.CurrentWork;

        Assert.Empty(search.Saved.Items);
        Assert.False(search.SavedSearches.HasItems);
        Assert.Equal("已刪除已儲存的搜尋「季報」。", search.Toasts.CurrentToast!.Message);
    }

    [Fact]
    public async Task Items_move_up_and_down_and_stop_at_the_ends()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        foreach (string name in new[] { "A", "B", "C" })
        {
            await search.Saved!.CreateAsync(name, name, WorkInboxView, SearchHarness.Token);
        }

        await search.SavedSearches.CurrentWork;
        SavedSearchItemViewModel c = search.SavedSearches.Items[2];
        Assert.False(search.SavedSearches.CanMoveDown(c));

        search.SavedSearches.MoveUp(c);
        await search.SavedSearches.CurrentWork;
        Assert.Equal(["A", "C", "B"], search.SavedSearches.Items.Select(i => i.Name));
        Assert.Same(c, search.SavedSearches.Items[1]);

        SavedSearchItemViewModel a = search.SavedSearches.Items[0];
        Assert.False(search.SavedSearches.CanMoveUp(a));
        search.SavedSearches.MoveUp(a);
        search.SavedSearches.MoveDown(a);
        await search.SavedSearches.CurrentWork;
        Assert.Equal(["C", "A", "B"], search.SavedSearches.Items.Select(i => i.Name));
    }

    [Fact]
    public async Task A_saved_search_whose_scope_is_gone_asks_and_can_search_all_mail_instead()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        MailboxView gone = new MailboxView(MailboxViewKind.Folder, Mail.Work, new FolderId(999)) { Filter = ThreadFilter.Starred };
        await search.Saved!.CreateAsync("專案", "專案", gone, SearchHarness.Token);
        await search.SavedSearches.CurrentWork;

        search.SavedSearches.Open(Assert.Single(search.SavedSearches.Items));
        (ConfirmationDialog dialog, TaskCompletionSource<ConfirmationResult> answer) = Assert.Single(search.ConfirmationPresenter.Shown);
        Assert.Equal(("這個搜尋的範圍已不存在", "改為所有郵件", "刪除這個搜尋"), (dialog.Title, dialog.PrimaryText, dialog.SecondaryText));
        Assert.Equal(WorkInboxView, search.Workspace.CurrentView);

        answer.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await search.SavedSearches.CurrentWork;

        MailboxView allMail = new MailboxView(MailboxViewKind.AllMail) { Filter = ThreadFilter.Starred };
        Assert.Equal(allMail with { SearchText = "專案" }, search.Workspace.CurrentView);
        Assert.Equal(allMail, Assert.Single(search.Saved.Items).Scope);
        Assert.Equal("所有郵件．已加星號", Assert.Single(search.SavedSearches.Items).Detail);
    }

    [Fact]
    public async Task A_saved_search_whose_scope_is_gone_can_be_deleted_or_left_alone()
    {
        using SearchHarness search = await new SearchHarness().StartAsync();
        await search.Saved!.CreateAsync("舊帳號", "季報", new MailboxView(MailboxViewKind.AllMail, new AccountId(99)), SearchHarness.Token);
        await search.SavedSearches.CurrentWork;
        Assert.Equal("所有郵件．已不存在的帳號", Assert.Single(search.SavedSearches.Items).Detail);

        search.SavedSearches.Open(search.SavedSearches.Items[0]);
        search.ConfirmationPresenter.Shown[0].Result.SetResult(ConfirmationResult.Cancelled);
        await search.SavedSearches.CurrentWork;
        Assert.Single(search.Saved.Items);
        Assert.Equal(WorkInboxView, search.Workspace.CurrentView);

        search.SavedSearches.Open(search.SavedSearches.Items[0]);
        search.ConfirmationPresenter.Shown[1].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Secondary, false));
        await search.SavedSearches.CurrentWork;
        Assert.Empty(search.Saved.Items);
        Assert.False(search.SavedSearches.HasItems);
    }
}
