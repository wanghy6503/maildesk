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
    [InlineData(ShortcutTemplate.Outlook, CommandIds.ReadingFind, "Ctrl+F")]
    [InlineData(ShortcutTemplate.Gmail, CommandIds.ReadingFind, "Ctrl+F")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.Sync, "F5")]
    [InlineData(ShortcutTemplate.Gmail, CommandIds.Delete, "Delete, Shift+3")]
    [InlineData(ShortcutTemplate.Gmail, CommandIds.GoToInbox, "Ctrl+Shift+I, G I")]
    [InlineData(ShortcutTemplate.Gmail, CommandIds.ShowShortcuts, "Ctrl+/, Shift+/")]
    [InlineData(ShortcutTemplate.Gmail, CommandIds.ListSelectNext, "Down, J")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.FolderCreate, "Ctrl+Shift+E")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.FolderRename, "F2")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.FolderDelete, "Delete")]
    [InlineData(ShortcutTemplate.Gmail, CommandIds.FolderDelete, "Delete")]
    public void Templates_bind_the_default_keys_in_order(ShortcutTemplate template, string commandId, string expected)
    {
        CommandHarness harness = new(new ShortcutSettings { Template = template });

        Assert.Equal(expected, string.Join(", ", harness.Shortcuts.Keymap.ShortcutsFor(commandId)));
    }

    /// <summary>
    /// 範本中的遮蔽都是允許的那一種：上一個討論串的 Ctrl+, 在閱讀作用域中遮蔽開啟設定中心（閱讀區以外仍開啟設定中心），
    /// 刪除資料夾的 Delete 在導覽作用域中遮蔽刪除郵件（導覽擁有焦點時刪除郵件本來就沒有作用對象），底線的 Ctrl+U 在撰寫作用域中遮蔽標為未讀；
    /// 行事曆中新增事件的 Ctrl+N（Gmail 另有 C）遮蔽新增郵件，事件上的 Delete 遮蔽刪除郵件、Alt+Left（移到前一天）遮蔽返回
    /// （行事曆中沒有郵件的選取，也沒有可以返回的檢視）。
    /// </summary>
    [Theory]
    [InlineData(ShortcutTemplate.Outlook)]
    [InlineData(ShortcutTemplate.Gmail)]
    public void Only_the_intended_inner_bindings_shadow_outer_bindings(ShortcutTemplate template)
    {
        CommandHarness harness = new(new ShortcutSettings { Template = template });

        IReadOnlyList<ShortcutConflict> conflicts = harness.Shortcuts.FindConflicts();

        Assert.All(conflicts, conflict => Assert.Equal(ShortcutConflictKind.Shadowed, conflict.Kind));
        Assert.All(conflicts, conflict => Assert.False(conflict.IsError));
        (string, CommandScope, string, CommandScope)[] expected =
        [
            (CommandIds.ReadingPreviousConversation, CommandScope.Reading, CommandIds.Settings, CommandScope.Application),
            (CommandIds.FolderDelete, CommandScope.Navigation, CommandIds.Delete, CommandScope.Window),
            (CommandIds.FormatUnderline, CommandScope.Compose, CommandIds.MarkUnread, CommandScope.Window),
            (CommandIds.CalendarNewEvent, CommandScope.Calendar, CommandIds.Compose, CommandScope.Window),
            (CommandIds.CalendarDeleteEvent, CommandScope.CalendarEvents, CommandIds.Delete, CommandScope.Window),
            (CommandIds.CalendarMovePreviousDay, CommandScope.CalendarEvents, CommandIds.Back, CommandScope.Window),

            // Gmail 範本的 C 也遮蔽新增郵件的 C
            .. template == ShortcutTemplate.Gmail
                ? [(CommandIds.CalendarNewEvent, CommandScope.Calendar, CommandIds.Compose, CommandScope.Window)]
                : Array.Empty<(string, CommandScope, string, CommandScope)>(),
        ];
        Assert.Equal(
            expected.Order(),
            conflicts.Select(conflict => (conflict.Binding.CommandId, conflict.Binding.Scope, conflict.Other.CommandId, conflict.Other.Scope)).Order());
    }
}
