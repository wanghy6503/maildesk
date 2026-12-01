using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Tests.Commands;

public sealed class ShortcutTemplateTests
{
    [Theory]
    [InlineData(ShortcutTemplate.Outlook)]
    [InlineData(ShortcutTemplate.Gmail)]
    public void Every_template_binding_points_to_a_registered_command(ShortcutTemplate template)
    {
        CommandRegistry registry = new(WorkspaceCommands.Create());

        Assert.All(ShortcutTemplates.Bindings(template), binding => Assert.True(registry.Contains(binding.CommandId), binding.CommandId));
    }

    [Theory]
    [InlineData(ShortcutTemplate.Outlook)]
    [InlineData(ShortcutTemplate.Gmail)]
    public void Default_templates_have_no_error_level_conflicts(ShortcutTemplate template)
    {
        CommandHarness harness = new(new ShortcutSettings { Template = template });

        Assert.DoesNotContain(harness.Shortcuts.FindConflicts(), conflict => conflict.IsError);
    }

    [Fact]
    public void Gmail_contains_every_Outlook_binding_and_adds_only_single_key_bindings()
    {
        IReadOnlyList<CommandShortcut> outlook = ShortcutTemplates.Bindings(ShortcutTemplate.Outlook);
        IReadOnlyList<CommandShortcut> gmail = ShortcutTemplates.Bindings(ShortcutTemplate.Gmail);

        Assert.Subset(gmail.ToHashSet(), outlook.ToHashSet());
        CommandShortcut[] additions = [.. gmail.Except(outlook)];
        Assert.NotEmpty(additions);
        Assert.All(additions, binding => Assert.True(ShortcutService.IsSingleKey(binding.Shortcut), binding.ToString()));
        Assert.DoesNotContain(outlook, binding => ShortcutService.IsSingleKey(binding.Shortcut));
    }

    [Fact]
    public void Single_key_shortcuts_default_to_off_for_Outlook_and_on_for_Gmail()
    {
        Assert.False(new ShortcutSettings { Template = ShortcutTemplate.Outlook }.SingleKeyShortcutsEnabled);
        Assert.True(new ShortcutSettings { Template = ShortcutTemplate.Gmail }.SingleKeyShortcutsEnabled);
        Assert.False(new ShortcutSettings { Template = ShortcutTemplate.Gmail, SingleKeyShortcuts = false }.SingleKeyShortcutsEnabled);
        Assert.True(new ShortcutSettings { Template = ShortcutTemplate.Outlook, SingleKeyShortcuts = true }.SingleKeyShortcutsEnabled);
    }

    [Fact]
    public void Outlook_is_the_default_template()
    {
        Assert.Equal(ShortcutTemplate.Outlook, new ShortcutSettings().Template);
    }

    [Theory]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.CommandPalette, "Ctrl+Shift+P")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.ShowShortcuts, "Ctrl+/")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.ReadingNextConversation, "Ctrl+.")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.Sync, "F5")]
    [InlineData(ShortcutTemplate.Gmail, CommandIds.Delete, "Delete, Shift+3")]
    [InlineData(ShortcutTemplate.Gmail, CommandIds.GoToInbox, "Ctrl+Shift+I, G I")]
    [InlineData(ShortcutTemplate.Gmail, CommandIds.ShowShortcuts, "Ctrl+/, Shift+/")]
    [InlineData(ShortcutTemplate.Gmail, CommandIds.ListSelectNext, "Down, J")]
    public void Templates_bind_the_default_keys_in_order(ShortcutTemplate template, string commandId, string expected)
    {
        CommandHarness harness = new(new ShortcutSettings { Template = template });

        Assert.Equal(expected, string.Join(", ", harness.Shortcuts.Keymap.ShortcutsFor(commandId)));
    }
}
