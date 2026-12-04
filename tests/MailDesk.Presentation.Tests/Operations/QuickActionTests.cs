using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Settings;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Operations;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Operations;

public sealed class QuickActionTests
{
    private static readonly StringTable Commands = Ops.CommandText;

    [Fact]
    public async Task By_default_a_row_offers_archive_delete_read_state_and_star_in_that_order()
    {
        using var culture = new UiCultureScope("zh-TW");
        using var harness = new OperationHarness(Ops.FolderView(Ops.Inbox));
        await harness.LoadAsync(Mail.Thread(1, unread: true));

        IReadOnlyList<QuickActionItem> items = harness.QuickActions.For(Ops.T(1));

        Assert.Equal(
            [QuickAction.Archive, QuickAction.Delete, QuickAction.ToggleRead, QuickAction.ToggleStar],
            items.Select(item => item.Action));
        Assert.Equal(
            [CommandIds.Archive, CommandIds.Delete, CommandIds.MarkRead, CommandIds.ToggleStar],
            items.Select(item => item.CommandId));
        Assert.Equal(["封存", "刪除", "標為已讀", "加上星號"], items.Select(item => item.Label));
        Assert.All(items, item => Assert.True(item.IsAvailable));
    }

    [Theory]
    [InlineData(true, false, MailActionKind.MarkRead)]
    [InlineData(false, false, MailActionKind.MarkUnread)]
    public async Task The_read_button_sends_the_explicit_value_for_the_state_of_its_row(bool unread, bool starred, MailActionKind expected)
    {
        using var harness = new OperationHarness(Ops.FolderView(Ops.Inbox));
        await harness.LoadAsync(Mail.Thread(1, unread: unread, starred: starred));

        harness.QuickActions.Invoke(Ops.T(1), QuickAction.ToggleRead);

        Assert.Equal(expected, harness.Operations.Last.Action.Kind);
        Assert.Equal(Ops.Ids(1), harness.Operations.Last.Threads);
        Assert.Equal(OperationSource.User, harness.Operations.Last.Source);
    }

    [Theory]
    [InlineData(false, MailActionKind.Star, "加上星號")]
    [InlineData(true, MailActionKind.Unstar, "移除星號")]
    public async Task The_star_button_names_and_sends_what_it_will_do_to_its_row(bool starred, MailActionKind expected, string label)
    {
        using var culture = new UiCultureScope("zh-TW");
        using var harness = new OperationHarness(Ops.FolderView(Ops.Inbox));
        await harness.LoadAsync(Mail.Thread(1, starred: starred));

        QuickActionItem star = harness.QuickActions.For(Ops.T(1)).Single(item => item.Action == QuickAction.ToggleStar);
        harness.QuickActions.Invoke(Ops.T(1), QuickAction.ToggleStar);

        Assert.Equal(label, star.Label);
        Assert.Equal(expected, harness.Operations.Last.Action.Kind);
    }

    [Fact]
    public async Task A_quick_action_acts_on_its_row_and_not_on_the_selection()
    {
        using var harness = new OperationHarness(Ops.FolderView(Ops.Inbox));
        await harness.LoadAsync(Mail.Thread(1), Mail.Thread(2), Mail.Thread(3));
        harness.Workspace.Click(Ops.T(1));
        harness.Workspace.Toggle(Ops.T(2));

        harness.QuickActions.Invoke(Ops.T(3), QuickAction.Archive);

        Assert.Equal(MailActionKind.Archive, harness.Operations.Last.Action.Kind);
        Assert.Equal(Ops.Ids(3), harness.Operations.Last.Threads);
        Assert.Equal(Ops.Ids(1, 2), harness.Workspace.SelectedThreads);
    }

    [Fact]
    public async Task The_user_can_choose_and_order_up_to_four_actions_and_the_choice_is_saved()
    {
        using var harness = new OperationHarness(Ops.FolderView(Ops.Inbox));
        await harness.LoadAsync(Mail.Thread(1));
        int changes = 0;
        harness.QuickActions.Changed += (_, _) => changes++;

        harness.QuickActions.Choose([QuickAction.Move, QuickAction.RemoveFromView, QuickAction.Move, QuickAction.MarkJunk, QuickAction.Archive, QuickAction.Delete]);

        QuickAction[] expected = [QuickAction.Move, QuickAction.RemoveFromView, QuickAction.MarkJunk, QuickAction.Archive];
        Assert.Equal(expected, harness.QuickActions.Chosen);
        Assert.Equal(expected, harness.QuickActions.For(Ops.T(1)).Select(item => item.Action));
        Assert.Equal(1, changes);

        // 重新啟動之後從設定檔讀回同一組選擇
        var reopened = new QuickActionsViewModel(harness.Settings, harness.Commands, harness.Bindings);
        Assert.Equal(expected, reopened.Chosen);
        Assert.Equal(1, harness.Settings.Writes[QuickActionPreferences.SectionName]);
    }

    [Fact]
    public void Every_choice_has_a_name_in_both_languages()
    {
        foreach (string culture in new[] { "zh-TW", "en-US" })
        {
            using var scope = new UiCultureScope(culture);
            Assert.All(QuickActionsViewModel.Choices, choice => Assert.False(string.IsNullOrWhiteSpace(QuickActionsViewModel.ChoiceName(choice))));
            Assert.False(string.IsNullOrWhiteSpace(QuickActionsViewModel.NoChoiceName));
            Assert.Contains("2", QuickActionsViewModel.SlotName(2), StringComparison.Ordinal);
            Assert.All(AutoMarkRead.Choices, delay => Assert.False(string.IsNullOrWhiteSpace(AutoMarkRead.ChoiceName(delay))));
        }

        Assert.Equal(Enum.GetValues<QuickAction>(), QuickActionsViewModel.Choices);
    }

    [Fact]
    public async Task An_unavailable_button_stays_with_the_same_reason_as_its_command_and_does_nothing()
    {
        using var culture = new UiCultureScope("zh-TW");
        using var harness = new OperationHarness(Ops.FolderView(Ops.Archive));
        await harness.LoadAsync(Mail.Thread(1));
        harness.Context.Target = new CommandTarget(CommandTargetKind.SelectedConversations, [Ops.T(1)]);

        QuickActionItem archive = harness.QuickActions.For(Ops.T(1)).Single(item => item.Action == QuickAction.Archive);
        harness.QuickActions.Invoke(Ops.T(1), QuickAction.Archive);

        Assert.False(archive.IsAvailable);
        Assert.Equal(Commands["Unavailable.AlreadyInArchiveView"], archive.UnavailableReason);
        Assert.Equal(harness.Commands.GetAvailability(CommandIds.Archive).Reason, archive.UnavailableReason);
        Assert.Empty(harness.Operations.Calls);
    }

    [Fact]
    public async Task Without_an_operable_account_the_buttons_give_the_account_reason()
    {
        using var culture = new UiCultureScope("zh-TW");
        using var harness = new OperationHarness(Ops.FolderView(Ops.Inbox));
        await harness.LoadAsync(Mail.Thread(1));
        harness.Context.AccountState = MailAccountState.SampleData;

        Assert.All(harness.QuickActions.For(Ops.T(1)), item => Assert.Equal(Commands["Unavailable.SampleData"], item.UnavailableReason));
    }

    [Fact]
    public async Task The_move_button_opens_the_move_picker_for_its_row()
    {
        using var harness = new OperationHarness(Ops.FolderView(Ops.Inbox));
        await harness.LoadAsync(Mail.Thread(1), Mail.Thread(2));
        List<ThreadId> opened = [];
        harness.Bindings.OpenMovePicker = threads => opened.AddRange(threads);
        harness.QuickActions.Choose([QuickAction.Move]);

        harness.QuickActions.Invoke(Ops.T(2), QuickAction.Move);

        Assert.Equal(Ops.Ids(2), opened);
        Assert.Empty(harness.Operations.Calls);
    }

    [Fact]
    public async Task Remove_from_view_and_junk_buttons_send_their_actions()
    {
        using var harness = new OperationHarness(Ops.FolderView(Ops.Inbox));
        await harness.LoadAsync(Mail.Thread(1));

        harness.QuickActions.Invoke(Ops.T(1), QuickAction.RemoveFromView);
        harness.QuickActions.Invoke(Ops.T(1), QuickAction.MarkJunk);

        Assert.Equal([MailActionKind.RemoveFromView, MailActionKind.MarkJunk], harness.Operations.Calls.Select(call => call.Action.Kind));
    }

    [Fact]
    public async Task The_delete_button_in_the_bin_asks_before_deleting_permanently()
    {
        using var harness = new OperationHarness(Ops.FolderView(Ops.Trash));
        await harness.LoadAsync(Mail.Thread(1));

        harness.QuickActions.Invoke(Ops.T(1), QuickAction.Delete);

        Assert.Single(harness.Confirmation.Shown);
        Assert.Empty(harness.Operations.Calls);

        harness.Confirmation.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));

        Assert.Equal(MailActionKind.Delete, harness.Operations.Last.Action.Kind);
    }
}
