using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Settings;
using MailDesk.Presentation.Settings.Pages;

namespace MailDesk.Presentation.Tests.Settings.Pages;

/// <summary>
/// 「快捷鍵」頁：範本與單鍵快捷鍵、依作用域分組與搜尋、錄製加入按鍵、衝突時不保存並說明、清除、恢復預設與全部恢復預設、
/// 被內層作用域遮蔽的說明。
/// </summary>
public sealed class ShortcutsPageTests
{
    private readonly InMemoryShortcutSettingsStore _store = new();
    private readonly CommandRegistry _registry = new(WorkspaceCommands.Create());
    private readonly ShortcutService _shortcuts;

    public ShortcutsPageTests()
    {
        _shortcuts = new ShortcutService(_registry, _store);
    }

    [Fact]
    public void Commands_are_grouped_by_scope_with_their_current_keys()
    {
        using var page = new ShortcutsPage(_shortcuts, _registry);

        Assert.Equal(CommandScope.Application, page.Groups[0].Scope);
        Assert.All(page.Groups, group => Assert.All(group.Rows, row => Assert.Equal(group.Scope, row.Scope)));
        Assert.Equal(_registry.All.Count, page.Groups.Sum(group => group.Rows.Count));
        ShortcutsPage.ShortcutRow palette = Row(page, CommandIds.CommandPalette);
        Assert.Equal("Ctrl+Shift+P", palette.KeysText);
        Assert.False(palette.IsCustomized);
        Assert.Equal("MailDesk.Settings.Shortcuts.Command.app.commandPalette", palette.AutomationId);
    }

    [Fact]
    public void Searching_matches_command_titles_and_keys_ignoring_case_and_width()
    {
        using var page = new ShortcutsPage(_shortcuts, _registry);

        page.SearchText = "ctrl+shift+p";
        Assert.Contains(page.Groups.SelectMany(group => group.Rows), row => row.CommandId == CommandIds.CommandPalette);
        Assert.DoesNotContain(page.Groups.SelectMany(group => group.Rows), row => row.CommandId == CommandIds.Archive);

        page.SearchText = "Ｃｔｒｌ+Ｓｈｉｆｔ+Ｐ";
        Assert.Contains(page.Groups.SelectMany(group => group.Rows), row => row.CommandId == CommandIds.CommandPalette);

        string title = _registry.Get(CommandIds.Archive).Title;
        page.SearchText = title;
        Assert.Contains(page.Groups.SelectMany(group => group.Rows), row => row.CommandId == CommandIds.Archive);

        page.SearchText = "no command has this text";
        Assert.Empty(page.Groups);
        Assert.Equal(SettingsStrings.Get("Shortcuts.NoMatch"), page.NoMatchText);
    }

    [Fact]
    public void Recording_adds_the_pressed_key_to_the_command_and_it_takes_effect_at_once()
    {
        using var page = new ShortcutsPage(_shortcuts, _registry);
        ShortcutsPage.ShortcutRow archive = Row(page, CommandIds.Archive);

        archive.RecordCommand.Execute(null);
        Assert.Same(archive, page.RecordingRow);
        Assert.True(archive.IsRecording);

        Assert.True(page.CompleteRecording(Shortcut.Parse("Ctrl+Shift+K")));

        Assert.Null(page.RecordingRow);
        Assert.False(archive.IsRecording);
        Assert.Equal(["Backspace", "Ctrl+Shift+K"], _store.Load().CustomBindings[CommandIds.Archive]);
        Assert.Contains(Shortcut.Parse("Ctrl+Shift+K"), _shortcuts.Keymap.ShortcutsFor(CommandIds.Archive));
        Assert.True(Row(page, CommandIds.Archive).IsCustomized);
        Assert.NotNull(Row(page, CommandIds.Archive).CustomizedText);
        Assert.True(page.HasCustomBindings);
    }

    [Fact]
    public void Editing_a_command_keeps_the_same_groups_and_rows_so_keyboard_focus_stays_on_its_buttons()
    {
        using var page = new ShortcutsPage(_shortcuts, _registry);
        IReadOnlyList<ShortcutsPage.ShortcutGroup> groups = page.Groups;
        ShortcutsPage.ShortcutRow archive = Row(page, CommandIds.Archive);
        List<string?> changes = [];
        archive.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        archive.RecordCommand.Execute(null);
        page.CompleteRecording(Shortcut.Parse("Ctrl+Shift+K"));
        archive.ClearCommand.Execute(null);
        archive.RestoreDefaultCommand.Execute(null);

        Assert.Same(groups, page.Groups);
        Assert.Same(archive, Row(page, CommandIds.Archive));
        Assert.Contains(nameof(ShortcutsPage.ShortcutRow.KeysText), changes);

        // 搜尋改變列出的命令時才換掉清單
        page.SearchText = "ctrl+shift+p";
        Assert.NotSame(groups, page.Groups);
    }

    [Fact]
    public void A_recorded_key_already_used_in_the_same_scope_is_not_saved_and_the_row_says_which_command_has_it()
    {
        using var page = new ShortcutsPage(_shortcuts, _registry);
        ShortcutsPage.ShortcutRow archive = Row(page, CommandIds.Archive);

        archive.RecordCommand.Execute(null);
        Assert.False(page.CompleteRecording(Shortcut.Parse("Ctrl+N")));

        Assert.False(_store.Load().CustomBindings.ContainsKey(CommandIds.Archive));
        Assert.NotNull(archive.Error);
        Assert.Contains(_registry.Get(CommandIds.Compose).Title, archive.Error, StringComparison.Ordinal);
        Assert.Contains("Ctrl+N", archive.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Escape_cancels_recording_and_recording_the_same_key_again_changes_nothing()
    {
        using var page = new ShortcutsPage(_shortcuts, _registry);
        ShortcutsPage.ShortcutRow archive = Row(page, CommandIds.Archive);

        archive.RecordCommand.Execute(null);
        page.CancelRecording();
        Assert.Null(page.RecordingRow);
        Assert.False(page.CompleteRecording(Shortcut.Parse("Ctrl+Shift+K")));

        archive.RecordCommand.Execute(null);
        Assert.False(page.CompleteRecording(Shortcut.Parse("Backspace")));
        Assert.Empty(_store.Load().CustomBindings);
    }

    [Fact]
    public void Clearing_removes_every_key_and_restoring_brings_back_the_template_keys()
    {
        using var page = new ShortcutsPage(_shortcuts, _registry);

        Row(page, CommandIds.Archive).ClearCommand.Execute(null);
        Assert.Empty(_shortcuts.Keymap.ShortcutsFor(CommandIds.Archive));
        Assert.Equal(SettingsStrings.Get("Shortcuts.NoKeys"), Row(page, CommandIds.Archive).KeysText);
        Assert.True(Row(page, CommandIds.Archive).RestoreDefaultCommand.CanExecute(null));

        Row(page, CommandIds.Archive).RestoreDefaultCommand.Execute(null);
        Assert.Equal([Shortcut.Parse("Backspace")], _shortcuts.Keymap.ShortcutsFor(CommandIds.Archive));
        Assert.False(Row(page, CommandIds.Archive).IsCustomized);
    }

    [Fact]
    public void Restoring_all_defaults_removes_every_custom_binding()
    {
        using var page = new ShortcutsPage(_shortcuts, _registry);
        Row(page, CommandIds.Archive).ClearCommand.Execute(null);
        Row(page, CommandIds.Delete).ClearCommand.Execute(null);
        Assert.True(page.RestoreAllCommand.CanExecute(null));

        page.RestoreAllCommand.Execute(null);

        Assert.Empty(_store.Load().CustomBindings);
        Assert.False(page.HasCustomBindings);
        Assert.Equal([Shortcut.Parse("Delete")], _shortcuts.Keymap.ShortcutsFor(CommandIds.Delete));
    }

    [Fact]
    public void The_template_and_single_key_shortcuts_are_saved_through_the_shortcut_service()
    {
        using var page = new ShortcutsPage(_shortcuts, _registry);
        Assert.False(page.SingleKeyShortcuts);

        page.SelectedTemplate = page.Templates.Single(option => option.Value == ShortcutTemplate.Gmail);
        Assert.Equal(ShortcutTemplate.Gmail, _store.Load().Template);
        Assert.True(page.SingleKeyShortcuts);
        Assert.Contains("E", Row(page, CommandIds.Archive).KeysText, StringComparison.Ordinal);

        page.SingleKeyShortcuts = false;
        Assert.False(_store.Load().SingleKeyShortcuts);
    }

    [Fact]
    public void A_template_that_conflicts_with_a_custom_binding_is_not_chosen_and_the_page_explains_why()
    {
        // Gmail 風格的 E 是封存；把 E 自訂給同在視窗作用域的刪除，切換範本就會衝突
        _shortcuts.SetCustomBindings(CommandIds.Delete, [Shortcut.Parse("E")]);
        using var page = new ShortcutsPage(_shortcuts, _registry);

        page.SelectedTemplate = page.Templates.Single(option => option.Value == ShortcutTemplate.Gmail);

        Assert.Equal(ShortcutTemplate.Outlook, _store.Load().Template);
        Assert.Equal(ShortcutTemplate.Outlook, page.SelectedTemplate.Value);
        Assert.Equal(SettingsStrings.Get("Shortcuts.Template.Conflict"), page.Message);
    }

    [Fact]
    public void A_command_whose_key_is_taken_over_in_an_inner_region_says_where()
    {
        using var page = new ShortcutsPage(_shortcuts, _registry);

        ShortcutsPage.ShortcutRow settings = Row(page, CommandIds.Settings);

        Assert.NotNull(settings.ShadowNote);
        Assert.Contains("Ctrl+,", settings.ShadowNote, StringComparison.Ordinal);
        Assert.Contains(_registry.Get(CommandIds.ReadingPreviousConversation).Title, settings.ShadowNote, StringComparison.Ordinal);
        Assert.Null(Row(page, CommandIds.ReadingPreviousConversation).ShadowNote);
    }

    private static ShortcutsPage.ShortcutRow Row(ShortcutsPage page, string commandId) =>
        page.Groups.SelectMany(group => group.Rows).Single(row => row.CommandId == commandId);
}
