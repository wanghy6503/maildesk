using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Tests.Commands;

public sealed class ShortcutServiceTests
{
    private static Shortcut[] Keys(params string[] shortcuts) => [.. shortcuts.Select(Shortcut.Parse)];

    private static Dictionary<string, IReadOnlyList<string>> Custom(string commandId, params string[] shortcuts) =>
        new Dictionary<string, IReadOnlyList<string>> { [commandId] = shortcuts };

    [Fact]
    public void Custom_bindings_replace_every_template_binding_of_that_command()
    {
        CommandHarness harness = new(new ShortcutSettings { Template = ShortcutTemplate.Gmail });

        IReadOnlyList<ShortcutConflict> errors = harness.Shortcuts.SetCustomBindings(CommandIds.Archive, Keys("Ctrl+Shift+E"));

        Assert.Empty(errors);
        Assert.Equal(Keys("Ctrl+Shift+E"), harness.Shortcuts.Keymap.ShortcutsFor(CommandIds.Archive));
        Assert.Equal(Keys("Delete", "Shift+3"), harness.Shortcuts.Keymap.ShortcutsFor(CommandIds.Delete));
    }

    [Fact]
    public void An_empty_custom_list_removes_every_binding_of_the_command()
    {
        CommandHarness harness = new();

        harness.Shortcuts.SetCustomBindings(CommandIds.Sync, []);

        Assert.Empty(harness.Shortcuts.Keymap.ShortcutsFor(CommandIds.Sync));
        Assert.Equal(KeyResolutionKind.Unhandled, harness.Press("F5").Kind);
    }

    [Fact]
    public void Restoring_a_command_brings_back_the_template_bindings()
    {
        CommandHarness harness = new();
        harness.Shortcuts.SetCustomBindings(CommandIds.Sync, Keys("Ctrl+F5"));

        IReadOnlyList<ShortcutConflict> errors = harness.Shortcuts.RestoreDefault(CommandIds.Sync);

        Assert.Empty(errors);
        Assert.Equal(Keys("F5"), harness.Shortcuts.Keymap.ShortcutsFor(CommandIds.Sync));
        Assert.False(harness.Shortcuts.Settings.CustomBindings.ContainsKey(CommandIds.Sync));
    }

    [Fact]
    public void Custom_bindings_survive_a_restart()
    {
        CommandHarness first = new();
        first.Shortcuts.SetTemplate(ShortcutTemplate.Gmail);
        first.Shortcuts.SetSingleKeyShortcuts(false);
        first.Shortcuts.SetCustomBindings(CommandIds.Sync, Keys("Ctrl+F5", "G Y"));

        // 以同一份保存的設定重新建立服務，相當於重新啟動
        ShortcutService restarted = new(first.Registry, first.Store);

        Assert.Equal(ShortcutTemplate.Gmail, restarted.Settings.Template);
        Assert.False(restarted.Settings.SingleKeyShortcutsEnabled);
        Assert.Equal(["Ctrl+F5", "G Y"], restarted.Settings.CustomBindings[CommandIds.Sync]);
        // 單鍵快捷鍵已關閉，自訂的序列保存著但不生效
        Assert.Equal(Keys("Ctrl+F5"), restarted.Keymap.ShortcutsFor(CommandIds.Sync));
        Assert.Empty(restarted.IgnoredBindings);
    }

    [Fact]
    public void Custom_bindings_for_unknown_commands_are_ignored_and_reported_when_loading()
    {
        ShortcutSettings saved = new() { CustomBindings = Custom("mail.removedLongAgo", "Ctrl+K") };

        CommandHarness harness = new(saved);

        IgnoredCustomBinding ignored = Assert.Single(harness.Shortcuts.IgnoredBindings);
        Assert.Equal(new IgnoredCustomBinding("mail.removedLongAgo", null, IgnoredBindingReason.UnknownCommand), ignored);
        Assert.DoesNotContain(harness.Shortcuts.Keymap.Bindings, binding => binding.CommandId == "mail.removedLongAgo");
        Assert.Equal(KeyResolutionKind.Unhandled, harness.Press("Ctrl+K").Kind);
    }

    [Fact]
    public void Unreadable_custom_keys_are_ignored_and_reported_while_the_rest_of_the_list_still_applies()
    {
        ShortcutSettings saved = new() { CustomBindings = Custom(CommandIds.Sync, "Ctrl+F5", "Hyper+F5") };

        CommandHarness harness = new(saved);

        Assert.Equal([new IgnoredCustomBinding(CommandIds.Sync, "Hyper+F5", IgnoredBindingReason.InvalidShortcut)], harness.Shortcuts.IgnoredBindings);
        Assert.Equal(Keys("Ctrl+F5"), harness.Shortcuts.Keymap.ShortcutsFor(CommandIds.Sync));
    }

    [Fact]
    public void A_custom_binding_that_duplicates_another_command_in_the_same_scope_is_not_saved()
    {
        CommandHarness harness = new();
        ShortcutSettings before = harness.Store.Load();

        IReadOnlyList<ShortcutConflict> errors = harness.Shortcuts.SetCustomBindings(CommandIds.Sync, Keys("Ctrl+N"));

        ShortcutConflict error = Assert.Single(errors);
        Assert.Equal(ShortcutConflictKind.SameScope, error.Kind);
        Assert.Equal([CommandIds.Compose, CommandIds.Sync], new[] { error.Binding.CommandId, error.Other.CommandId }.Order(StringComparer.Ordinal));
        Assert.Same(before, harness.Store.Load());
        Assert.Equal(Keys("F5"), harness.Shortcuts.Keymap.ShortcutsFor(CommandIds.Sync));
    }

    [Fact]
    public void A_custom_single_key_that_starts_another_commands_sequence_is_not_saved()
    {
        CommandHarness harness = new(new ShortcutSettings { Template = ShortcutTemplate.Gmail });

        IReadOnlyList<ShortcutConflict> errors = harness.Shortcuts.SetCustomBindings(CommandIds.Sync, Keys("G"));

        // G 是 G I、G S、G D、G T 四個序列的第一個按鍵
        Assert.Equal(4, errors.Count);
        Assert.All(errors, error =>
        {
            Assert.Equal(ShortcutConflictKind.SingleKeyStartsSequence, error.Kind);
            Assert.Equal(CommandIds.Sync, error.Binding.CommandId);
        });
        Assert.Empty(harness.Store.Load().CustomBindings);
    }

    [Fact]
    public void A_custom_binding_that_shadows_an_outer_command_is_saved_and_reported_as_shadowing()
    {
        CommandHarness harness = new();

        IReadOnlyList<ShortcutConflict> errors = harness.Shortcuts.SetCustomBindings(CommandIds.ListSelectAll, Keys("Ctrl+N"));

        Assert.Empty(errors);
        ShortcutConflict shadowing = Assert.Single(harness.Shortcuts.FindConflicts(), conflict => conflict.Binding.CommandId == CommandIds.ListSelectAll);
        Assert.Equal(ShortcutConflictKind.Shadowed, shadowing.Kind);
        Assert.Equal(CommandIds.ListSelectAll, shadowing.Binding.CommandId);
        Assert.Equal(CommandIds.Compose, shadowing.Other.CommandId);
    }

    [Fact]
    public void Switching_templates_is_refused_when_it_would_conflict_with_custom_bindings()
    {
        CommandHarness harness = new();
        harness.Shortcuts.SetCustomBindings(CommandIds.Sync, Keys("S"));

        IReadOnlyList<ShortcutConflict> errors = harness.Shortcuts.SetTemplate(ShortcutTemplate.Gmail);

        Assert.Contains(errors, error => error.Kind == ShortcutConflictKind.SameScope);
        Assert.Equal(ShortcutTemplate.Outlook, harness.Shortcuts.Settings.Template);
    }

    [Fact]
    public void Restoring_a_default_that_would_collide_with_another_custom_binding_is_refused()
    {
        CommandHarness harness = new();
        harness.Shortcuts.SetCustomBindings(CommandIds.Sync, Keys("Ctrl+F5"));
        harness.Shortcuts.SetCustomBindings(CommandIds.Compose, Keys("F5"));

        IReadOnlyList<ShortcutConflict> errors = harness.Shortcuts.RestoreDefault(CommandIds.Sync);

        Assert.NotEmpty(errors);
        Assert.Equal(Keys("Ctrl+F5"), harness.Shortcuts.Keymap.ShortcutsFor(CommandIds.Sync));
    }

    [Fact]
    public void Turning_single_key_shortcuts_off_removes_them_from_the_active_bindings()
    {
        CommandHarness harness = new(new ShortcutSettings { Template = ShortcutTemplate.Gmail });
        Assert.Equal(Keys("Down", "J"), harness.Shortcuts.Keymap.ShortcutsFor(CommandIds.ListSelectNext));

        harness.Shortcuts.SetSingleKeyShortcuts(false);

        Assert.Equal(Keys("Down"), harness.Shortcuts.Keymap.ShortcutsFor(CommandIds.ListSelectNext));
        Assert.Equal(Keys("Ctrl+Shift+I"), harness.Shortcuts.Keymap.ShortcutsFor(CommandIds.GoToInbox));
        Assert.Equal(Keys("Delete"), harness.Shortcuts.Keymap.ShortcutsFor(CommandIds.Delete));
        Assert.False(harness.Store.Load().SingleKeyShortcutsEnabled);
    }

    [Theory]
    [InlineData("J", true)]
    [InlineData("Shift+3", true)]
    [InlineData("/", true)]
    [InlineData("G I", true)]
    [InlineData("Space", true)]
    [InlineData("Ctrl+J", false)]
    [InlineData("Alt+1", false)]
    [InlineData("F5", false)]
    [InlineData("Shift+F6", false)]
    [InlineData("Down", false)]
    [InlineData("Shift+Down", false)]
    [InlineData("Enter", false)]
    [InlineData("Esc", false)]
    [InlineData("Tab", false)]
    [InlineData("Home", false)]
    [InlineData("End", false)]
    [InlineData("PageUp", false)]
    [InlineData("PageDown", false)]
    [InlineData("Delete", false)]
    [InlineData("Backspace", false)]
    [InlineData("Insert", false)]
    [InlineData("Ctrl+K X", false)]
    public void Single_key_bindings_are_those_without_Ctrl_or_Alt_other_than_the_navigation_and_function_keys(string shortcut, bool expected)
    {
        Assert.Equal(expected, ShortcutService.IsSingleKey(Shortcut.Parse(shortcut)));
    }
}
