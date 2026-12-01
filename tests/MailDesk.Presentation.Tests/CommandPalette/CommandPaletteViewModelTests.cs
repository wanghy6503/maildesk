using MailDesk.Presentation.CommandPalette;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Tests.Commands;

namespace MailDesk.Presentation.Tests.CommandPalette;

public sealed class CommandPaletteViewModelTests
{
    private readonly CommandHarness _harness = new();
    private readonly RecordingPresenter _presenter = new();
    private readonly CommandPaletteViewModel _palette;

    public CommandPaletteViewModelTests()
    {
        _palette = new CommandPaletteViewModel(_harness.Commands, _harness.Shortcuts, _presenter);
        _palette.BindCommand();
        _harness.Executed.Clear();
    }

    private CommandPaletteItem Item(string commandId) => _palette.Items.Single(item => item.CommandId == commandId);

    /// <summary>命令的標題在建立登錄表時取自當下的介面文化，比對文字的測試因此在指定的文化中建立自己的命令系統。</summary>
    private CommandPaletteViewModel NewPalette()
    {
        CommandHarness harness = new();
        return new CommandPaletteViewModel(harness.Commands, harness.Shortcuts, _presenter);
    }

    [Fact]
    public void The_palette_shortcut_opens_the_palette_through_the_presenter()
    {
        KeyResolution resolution = _harness.Press("Ctrl+Shift+P", CommandScope.List);

        Assert.Equal(KeyResolutionKind.Executed, resolution.Kind);
        Assert.True(_palette.IsOpen);
        Assert.Same(_palette, Assert.Single(_presenter.Shown));
    }

    [Fact]
    public void Opening_again_while_open_refreshes_without_showing_a_second_time()
    {
        _palette.Open();
        _palette.FilterText = "archive";

        _palette.Open();

        Assert.Single(_presenter.Shown);
        Assert.Equal(string.Empty, _palette.FilterText);
    }

    [Fact]
    public void Every_command_is_listed_with_title_category_shortcut_and_availability()
    {
        using UiCultureScope culture = new("zh-TW");
        CommandHarness harness = new();
        harness.Context.AccountState = MailAccountState.NoAccounts;
        CommandPaletteViewModel palette = new(harness.Commands, harness.Shortcuts, _presenter);

        palette.Open();

        Assert.Equal(harness.Registry.All.Select(definition => definition.Id).Order(StringComparer.Ordinal), palette.Items.Select(item => item.CommandId).Order(StringComparer.Ordinal));
        CommandPaletteItem archive = palette.Items.Single(item => item.CommandId == CommandIds.Archive);
        Assert.Equal(new CommandPaletteItem(CommandIds.Archive, "封存", "郵件", "Backspace", false, "尚未新增帳號"), archive);
        CommandPaletteItem shortcuts = palette.Items.Single(item => item.CommandId == CommandIds.ShowShortcuts);
        Assert.Equal(new CommandPaletteItem(CommandIds.ShowShortcuts, "快捷鍵速查", "一般", "Ctrl+/", true, null), shortcuts);
    }

    [Fact]
    public void Available_commands_come_first_and_keep_the_registry_order()
    {
        _harness.Context.AccountState = MailAccountState.NoAccounts;

        _palette.Open();

        int firstUnavailable = _palette.Items.ToList().FindIndex(item => !item.IsAvailable);
        Assert.True(firstUnavailable > 0);
        Assert.All(_palette.Items.Skip(firstUnavailable), item => Assert.False(item.IsAvailable));
        Assert.Equal(CommandIds.CommandPalette, _palette.Items[0].CommandId);
        string[] registryOrder = [.. _harness.Registry.All.Select(definition => definition.Id)];
        Assert.Equal(
            registryOrder.Where(id => _palette.Items.Take(firstUnavailable).Any(item => item.CommandId == id)),
            _palette.Items.Take(firstUnavailable).Select(item => item.CommandId));
    }

    [Fact]
    public void Typing_filters_by_title_or_category_without_regard_to_case()
    {
        using UiCultureScope culture = new("en-US");
        CommandPaletteViewModel palette = NewPalette();
        palette.Open();

        palette.FilterText = "READING PANE";
        Assert.Equal(
            [CommandIds.ReadingPaneRight, CommandIds.ReadingPaneBottom, CommandIds.ReadingPaneOff, CommandIds.FocusReading],
            palette.Items.Select(item => item.CommandId));

        palette.FilterText = "mail";
        Assert.All(palette.Items, item => Assert.True(
            item.Category == "Mail" || item.Title.Contains("mail", StringComparison.OrdinalIgnoreCase),
            item.Title));
        Assert.Contains(palette.Items, item => item.CommandId == CommandIds.Archive);
    }

    [Fact]
    public void Typing_matches_the_initials_of_the_title_words()
    {
        using UiCultureScope culture = new("en-US");
        CommandPaletteViewModel palette = NewPalette();
        palette.Open();

        palette.FilterText = "rpb";

        Assert.Equal([CommandIds.ReadingPaneBottom], palette.Items.Select(item => item.CommandId));
    }

    [Fact]
    public void Every_word_typed_must_match_somewhere()
    {
        using UiCultureScope culture = new("zh-TW");
        CommandPaletteViewModel palette = NewPalette();
        palette.Open();

        palette.FilterText = "閱讀窗格 下方";

        Assert.Equal([CommandIds.ReadingPaneBottom], palette.Items.Select(item => item.CommandId));
    }

    [Fact]
    public void The_first_match_is_selected_and_the_selection_moves_within_the_matches()
    {
        using UiCultureScope culture = new("en-US");
        CommandPaletteViewModel palette = NewPalette();
        palette.Open();
        palette.FilterText = "reading pane";

        Assert.Equal(CommandIds.ReadingPaneRight, palette.SelectedItem?.CommandId);
        palette.SelectNextCommand.Execute(null);
        Assert.Equal(CommandIds.ReadingPaneBottom, palette.SelectedItem?.CommandId);
        for (int press = 0; press < 5; press++)
        {
            palette.SelectNextCommand.Execute(null);
        }

        Assert.Equal(CommandIds.FocusReading, palette.SelectedItem?.CommandId);
        palette.SelectPreviousCommand.Execute(null);
        Assert.Equal(CommandIds.ReadingPaneOff, palette.SelectedItem?.CommandId);
        for (int press = 0; press < 5; press++)
        {
            palette.SelectPreviousCommand.Execute(null);
        }

        Assert.Equal(CommandIds.ReadingPaneRight, palette.SelectedItem?.CommandId);

        palette.FilterText = "no command is called this";
        Assert.Empty(palette.Items);
        Assert.Null(palette.SelectedItem);
    }

    [Fact]
    public void Executing_an_available_command_closes_the_palette_and_runs_it()
    {
        _palette.Open();
        _palette.SelectedItem = Item(CommandIds.ThemeDark);

        _palette.ExecuteSelectedCommand.Execute(null);

        Assert.False(_palette.IsOpen);
        Assert.Equal([CommandIds.ThemeDark], _harness.ExecutedIds);
    }

    [Fact]
    public void The_palette_is_closed_before_the_command_runs()
    {
        bool? openWhileRunning = null;
        _harness.Registry.Bind(CommandIds.FocusSearch, _ => openWhileRunning = _palette.IsOpen);
        _palette.Open();

        Assert.True(_palette.Execute(Item(CommandIds.FocusSearch)));

        Assert.False(openWhileRunning);
    }

    [Fact]
    public void An_unavailable_command_can_be_selected_to_read_its_reason_but_is_not_executed()
    {
        using UiCultureScope culture = new("zh-TW");
        _harness.Context.AccountState = MailAccountState.SampleData;
        _palette.Open();

        _palette.SelectedItem = Item(CommandIds.Archive);
        bool executed = _palette.ExecuteSelected();

        Assert.False(executed);
        Assert.Equal("範例資料僅供瀏覽", _palette.SelectedItem?.UnavailableReason);
        Assert.True(_palette.IsOpen);
        Assert.Empty(_harness.Executed);
    }

    [Fact]
    public void Availability_is_checked_again_when_executing()
    {
        _harness.Context.WithTarget(CommandTargetKind.SelectedConversations, "conversation-1");
        _palette.Open();
        CommandPaletteItem archive = Item(CommandIds.Archive);
        Assert.True(archive.IsAvailable);

        _harness.Context.WithoutTarget(CommandTargetKind.SelectedConversations);

        Assert.False(_palette.Execute(archive));
        Assert.Empty(_harness.Executed);
    }

    [Fact]
    public void Each_opening_starts_from_an_empty_filter_with_current_availability()
    {
        _palette.Open();
        Assert.False(Item(CommandIds.Archive).IsAvailable);
        _palette.FilterText = "archive";
        _palette.Close();

        _harness.Context.WithTarget(CommandTargetKind.SelectedConversations, "conversation-1");
        _palette.Open();

        Assert.Equal(string.Empty, _palette.FilterText);
        Assert.Equal(_harness.Registry.All.Count, _palette.Items.Count);
        Assert.True(Item(CommandIds.Archive).IsAvailable);
    }

    [Fact]
    public void Closing_is_observable_by_the_presenter()
    {
        List<string?> changes = [];
        _palette.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        _palette.Open();

        _palette.CloseCommand.Execute(null);

        Assert.False(_palette.IsOpen);
        Assert.Equal(2, changes.Count(name => name == nameof(CommandPaletteViewModel.IsOpen)));
    }

    [Fact]
    public void Interface_text_comes_from_the_resources()
    {
        using UiCultureScope culture = new("en-US");

        CommandPaletteViewModel palette = new(_harness.Commands, _harness.Shortcuts, _presenter);

        Assert.Equal("Command palette", palette.Title);
        Assert.Equal("Type a command name or category", palette.FilterPlaceholder);
        Assert.Equal("No matching commands", palette.NoResultsText);
    }
}
