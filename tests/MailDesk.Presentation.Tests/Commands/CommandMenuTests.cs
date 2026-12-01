using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Tests.Commands;

public sealed class CommandMenuTests
{
    private static readonly CommandMenu MessageMenu = new([CommandIds.Reply, CommandIds.Forward, CommandMenu.Separator, CommandIds.Archive]);

    [Fact]
    public void A_menu_expands_in_order_with_titles_icons_and_shortcut_text_from_the_registry()
    {
        using UiCultureScope culture = new("zh-TW");
        CommandHarness harness = new();

        IReadOnlyList<CommandMenuItem> items = MessageMenu.Expand(harness.Commands, harness.Shortcuts.Keymap);

        Assert.Equal(4, items.Count);
        Assert.IsType<CommandMenuSeparator>(items[2]);
        CommandMenuCommand reply = Assert.IsType<CommandMenuCommand>(items[0]);
        Assert.Equal(CommandIds.Reply, reply.CommandId);
        Assert.Equal("回覆", reply.Title);
        Assert.Equal("ArrowReply24", reply.Icon);
        Assert.Equal("Ctrl+R", reply.ShortcutText);
        Assert.Equal(CommandIds.Forward, Assert.IsType<CommandMenuCommand>(items[1]).CommandId);
        Assert.Equal("Backspace", Assert.IsType<CommandMenuCommand>(items[3]).ShortcutText);
    }

    [Fact]
    public void Unavailable_commands_stay_in_the_menu_with_their_reason_and_are_not_executed()
    {
        using UiCultureScope culture = new("zh-TW");
        CommandHarness harness = new();
        harness.Context.AccountState = MailAccountState.SampleData;

        CommandMenuCommand archive = Assert.IsType<CommandMenuCommand>(MessageMenu.Expand(harness.Commands, harness.Shortcuts.Keymap)[3]);
        CommandAvailability result = archive.Execute();

        Assert.False(archive.IsAvailable);
        Assert.Equal("範例資料僅供瀏覽", archive.UnavailableReason);
        Assert.False(result.IsAvailable);
        Assert.Empty(harness.Executed);
    }

    [Fact]
    public void Available_menu_commands_execute_through_the_dispatcher()
    {
        CommandHarness harness = new();
        harness.Context.WithTarget(CommandTargetKind.SelectedConversations, "conversation-1");

        CommandMenuCommand archive = Assert.IsType<CommandMenuCommand>(MessageMenu.Expand(harness.Commands, harness.Shortcuts.Keymap)[3]);
        archive.Execute();

        Assert.True(archive.IsAvailable);
        Assert.Null(archive.UnavailableReason);
        Assert.Equal([CommandIds.Archive], harness.ExecutedIds);
    }

    [Fact]
    public void Shortcut_text_follows_custom_bindings_and_is_empty_without_one()
    {
        CommandHarness harness = new();
        harness.Shortcuts.SetCustomBindings(CommandIds.Reply, [Shortcut.Parse("Ctrl+Shift+Y")]);
        CommandMenu menu = new([CommandIds.Reply, CommandIds.ThemeDark]);

        IReadOnlyList<CommandMenuItem> items = menu.Expand(harness.Commands, harness.Shortcuts.Keymap);

        Assert.Equal("Ctrl+Shift+Y", Assert.IsType<CommandMenuCommand>(items[0]).ShortcutText);
        Assert.Equal(string.Empty, Assert.IsType<CommandMenuCommand>(items[1]).ShortcutText);
    }

    [Fact]
    public void A_menu_entry_for_an_unknown_command_is_a_programming_error()
    {
        CommandHarness harness = new();

        Assert.Throws<KeyNotFoundException>(() => new CommandMenu(["mail.unknown"]).Expand(harness.Commands, harness.Shortcuts.Keymap));
    }
}
