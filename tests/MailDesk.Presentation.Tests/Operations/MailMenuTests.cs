using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Settings;
using MailDesk.Presentation.CommandPalette;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Operations;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Operations;

public sealed class MailMenuTests
{
    private static readonly StringTable Commands = Ops.CommandText;

    [Fact]
    public void The_list_menu_has_open_reply_and_forward_the_mail_actions_read_state_star_snooze_reminder_and_remove_from_view()
    {
        CommandMenu menu = MailMenus.ThreadList(MailActionKind.MarkRead, MailActionKind.Star, junkView: false);

        Assert.Equal(
        [
            CommandIds.ListOpen, CommandIds.ReadingOpenInNewWindow, CommandMenu.Separator,
            CommandIds.Reply, CommandIds.ReplyAll, CommandIds.Forward, CommandMenu.Separator,
            CommandIds.Archive, CommandIds.Delete, CommandIds.MarkJunk, CommandIds.Move, CommandIds.Label, CommandMenu.Separator,
            CommandIds.MarkRead, CommandIds.ToggleStar, CommandMenu.Separator,
            CommandIds.Snooze, CommandIds.SetReminder, CommandMenu.Separator,
            CommandIds.RemoveFromView,
        ], menu.Entries);
    }

    [Fact]
    public void When_the_selection_has_a_snoozed_conversation_the_menu_also_offers_unsnooze()
    {
        CommandMenu menu = MailMenus.ThreadList(MailActionKind.MarkRead, MailActionKind.Star, junkView: false, snoozed: true);

        int snooze = menu.Entries.ToList().IndexOf(CommandIds.Snooze);
        Assert.Equal(CommandIds.Unsnooze, menu.Entries[snooze + 1]);
    }

    [Fact]
    public void When_the_selection_has_a_reminder_the_menu_offers_cancelling_it_and_marking_a_due_one_seen_as_separate_items()
    {
        CommandMenu pending = MailMenus.ThreadList(MailActionKind.MarkRead, MailActionKind.Star, junkView: false, reminder: true);
        CommandMenu due = MailMenus.ThreadList(MailActionKind.MarkRead, MailActionKind.Star, junkView: false, reminder: true, reminderDue: true);

        int set = pending.Entries.ToList().IndexOf(CommandIds.SetReminder);
        Assert.Equal(CommandIds.CancelReminder, pending.Entries[set + 1]);
        Assert.DoesNotContain(CommandIds.MarkReminderSeen, pending.Entries);
        int cancel = due.Entries.ToList().IndexOf(CommandIds.CancelReminder);
        Assert.Equal(CommandIds.MarkReminderSeen, due.Entries[cancel + 1]);
    }

    [Fact]
    public void In_the_junk_view_the_menu_offers_not_junk_instead()
    {
        CommandMenu menu = MailMenus.ThreadList(MailActionKind.MarkRead, MailActionKind.Star, junkView: true);

        Assert.Contains(CommandIds.MarkNotJunk, menu.Entries);
        Assert.DoesNotContain(CommandIds.MarkJunk, menu.Entries);
    }

    [Theory]
    [InlineData(true, false, CommandIds.MarkRead, "加上星號")]
    [InlineData(false, true, CommandIds.MarkUnread, "移除星號")]
    public async Task The_read_and_star_items_say_what_they_will_do_to_the_selection(bool anyUnread, bool allStarred, string readCommand, string starTitle)
    {
        using var culture = new UiCultureScope("zh-TW");
        using var harness = new OperationHarness(Ops.FolderView(Ops.Inbox));
        await harness.LoadAsync(Mail.Thread(1, unread: anyUnread, starred: allStarred), Mail.Thread(2, starred: allStarred));
        harness.Context.Target = Selection(1, 2);

        CommandMenu menu = Menu(harness, Ops.Ids(1, 2));
        IReadOnlyList<CommandMenuCommand> items = Expand(harness, menu);

        Assert.Contains(readCommand, menu.Entries);
        Assert.Equal(starTitle, items.Single(item => item.CommandId == CommandIds.ToggleStar).Title);

        // 文字依狀態，執行的仍然是送出明確值的命令
        items.Single(item => item.CommandId == CommandIds.ToggleStar).Execute();
        Assert.Equal(allStarred ? MailActionKind.Unstar : MailActionKind.Star, harness.Operations.Last.Action.Kind);
    }

    [Fact]
    public async Task Unavailable_menu_items_carry_the_same_reason_as_the_command()
    {
        using var culture = new UiCultureScope("zh-TW");
        using var harness = new OperationHarness(Ops.FolderView(Ops.Archive));
        await harness.LoadAsync(Mail.Thread(1));
        harness.Context.Target = Selection(1);

        IReadOnlyList<CommandMenuCommand> items = Expand(harness, Menu(harness, Ops.Ids(1)));
        CommandMenuCommand archive = items.Single(item => item.CommandId == CommandIds.Archive);

        Assert.False(archive.IsAvailable);
        Assert.Equal(Commands["Unavailable.AlreadyInArchiveView"], archive.UnavailableReason);
        Assert.Equal(harness.Commands.GetAvailability(CommandIds.Archive).Reason, archive.UnavailableReason);
    }

    [Fact]
    public async Task Right_clicking_a_selected_row_keeps_the_selection_as_the_target()
    {
        using var harness = new OperationHarness(Ops.FolderView(Ops.Inbox));
        await harness.LoadAsync(Mail.Thread(1), Mail.Thread(2), Mail.Thread(3));
        harness.Workspace.Focus.NotifyFocused(FocusRegion.List, null);
        harness.Workspace.Click(Ops.T(1));
        harness.Workspace.Toggle(Ops.T(2));

        harness.Workspace.ContextClick(Ops.T(2));

        Assert.Equal(Ops.Ids(1, 2), harness.Workspace.TargetThreads);
    }

    [Fact]
    public async Task Right_clicking_an_unselected_row_selects_only_that_row_and_makes_it_the_target()
    {
        using var harness = new OperationHarness(Ops.FolderView(Ops.Inbox));
        await harness.LoadAsync(Mail.Thread(1), Mail.Thread(2), Mail.Thread(3));
        harness.Workspace.Focus.NotifyFocused(FocusRegion.List, null);
        harness.Workspace.Click(Ops.T(1));
        harness.Workspace.Toggle(Ops.T(2));

        harness.Workspace.ContextClick(Ops.T(3));

        Assert.Equal(Ops.Ids(3), harness.Workspace.TargetThreads);
        Assert.Equal(Ops.T(3), harness.Workspace.Lead);
    }

    [Fact]
    public void The_message_menu_has_the_three_single_message_commands()
    {
        Assert.Equal([CommandIds.MessageMarkUnread, CommandIds.MessageToggleStar, CommandIds.MessageDelete], MailMenus.Message.Entries);
    }

    [Fact]
    public void The_batch_panel_lists_move_and_label_so_that_their_reason_can_be_read()
    {
        Assert.Contains(CommandIds.Move, MailMenus.Batch);
        Assert.Contains(CommandIds.Label, MailMenus.Batch);
        Assert.All(MailMenus.Batch, id => Assert.NotNull(MailCommandActions.Of(id)));
    }

    [Fact]
    public async Task Across_accounts_move_and_label_in_the_batch_panel_ask_for_one_account()
    {
        using var culture = new UiCultureScope("zh-TW");
        var facts = new FakeOperationFacts().With(Ops.FolderAccount(), 1).With(Ops.LabelAccount(), 2);
        using var harness = new OperationHarness(Ops.Unified, facts);
        await harness.LoadAsync(Mail.Thread(1), Mail.Thread(2, account: Mail.Personal));
        harness.Context.Target = Selection(1, 2);

        Assert.Equal(Commands["Unavailable.MultipleAccounts"], harness.Commands.GetAvailability(CommandIds.Move).Reason);
        Assert.Equal(Commands["Unavailable.MultipleAccounts"], harness.Commands.GetAvailability(CommandIds.Label).Reason);
        Assert.True(harness.Commands.GetAvailability(CommandIds.Archive).IsAvailable);
    }

    [Theory]
    [InlineData(13L, CommandIds.MarkJunk, "Unavailable.AlreadyInJunkView")]
    [InlineData(11L, CommandIds.Archive, "Unavailable.AlreadyInArchiveView")]
    [InlineData(10L, CommandIds.DeletePermanently, "Unavailable.OnlyInTrashOrJunkView")]
    public async Task The_palette_the_menu_and_the_quick_action_give_the_same_reason(long folder, string commandId, string reasonKey)
    {
        using var culture = new UiCultureScope("zh-TW");
        using var harness = new OperationHarness(Ops.FolderView(new FolderId(folder)));
        await harness.LoadAsync(Mail.Thread(1));
        harness.Context.Target = Selection(1);
        var shortcuts = new ShortcutService(harness.Registry, new InMemoryShortcutSettingsStore());
        var palette = new CommandPaletteViewModel(harness.Commands, shortcuts, harness.Overlays);
        string expected = Commands[reasonKey];

        palette.Open();
        CommandPaletteItem fromPalette = palette.Items.Single(item => item.CommandId == commandId);
        CommandMenuCommand fromMenu = Assert.IsType<CommandMenuCommand>(new CommandMenu([commandId]).Expand(harness.Commands, shortcuts.Keymap)[0]);
        string? fromBar = harness.Commands.GetAvailability(commandId).Reason;

        Assert.Equal(expected, fromPalette.UnavailableReason);
        Assert.Equal(expected, fromMenu.UnavailableReason);
        Assert.Equal(expected, fromBar);
        if (commandId != CommandIds.DeletePermanently)
        {
            harness.QuickActions.Choose([commandId == CommandIds.Archive ? QuickAction.Archive : QuickAction.MarkJunk]);
            Assert.Equal(expected, Assert.Single(harness.QuickActions.For(Ops.T(1))).UnavailableReason);
        }
    }

    private static CommandTarget Selection(params long[] ids) =>
        new(CommandTargetKind.SelectedConversations, [.. ids.Select(id => (object)Ops.T(id))]);

    private static CommandMenu Menu(OperationHarness harness, IReadOnlyList<ThreadId> threads) => MailMenus.ThreadList(
        harness.Bindings.ReadKind(threads),
        harness.Bindings.StarKind(threads),
        harness.Availability.CurrentPlacement() == MailViewPlacement.Junk);

    private static IReadOnlyList<CommandMenuCommand> Expand(OperationHarness harness, CommandMenu menu)
    {
        var shortcuts = new ShortcutService(harness.Registry, new InMemoryShortcutSettingsStore());
        return [.. menu.Expand(harness.Commands, shortcuts.Keymap).OfType<CommandMenuCommand>()];
    }
}
