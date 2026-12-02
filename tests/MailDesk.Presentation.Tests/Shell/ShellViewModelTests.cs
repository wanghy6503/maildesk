using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Settings;
using MailDesk.Presentation.Shell;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Shell;

public sealed class ShellViewModelTests
{
    private readonly InMemorySettingsStore _settings = new();
    private readonly WorkspaceContext _workspace = new(new MailboxView(MailboxViewKind.UnifiedInbox));

    private ShellViewModel NewShell() =>
        new(_workspace, _settings, ShellTestValues.Limits, ShellTestValues.Breakpoints);

    [Theory]
    [InlineData(1440, 1.0, LayoutMode.All)]
    [InlineData(1200, 1.0, LayoutMode.All)]
    [InlineData(1040, 1.0, LayoutMode.FolderPaneCollapsed)]
    [InlineData(900, 1.0, LayoutMode.FolderPaneCollapsed)]
    [InlineData(760, 1.0, LayoutMode.Narrow)]
    // 字級放大時同樣的寬度容納的內容變少，門檻跟著放大：1440 在 1.3 倍下已經不夠寬
    [InlineData(1440, 1.3, LayoutMode.FolderPaneCollapsed)]
    [InlineData(1040, 1.3, LayoutMode.Narrow)]
    [InlineData(1600, 1.3, LayoutMode.All)]
    public void Layout_follows_the_width_scaled_by_the_text_size(double width, double scale, LayoutMode expected)
    {
        LayoutMode mode = LayoutAdaptation.For(width, scale, ShellTestValues.Breakpoints);

        Assert.Equal(expected, mode);
    }

    [Fact]
    public void Text_size_preferences_map_to_the_five_scale_steps()
    {
        Assert.Equal(0.9, LayoutAdaptation.TextScale(TextSize.Small));
        Assert.Equal(1.0, LayoutAdaptation.TextScale(TextSize.Standard));
        Assert.Equal(1.15, LayoutAdaptation.TextScale(TextSize.Large));
        Assert.Equal(1.3, LayoutAdaptation.TextScale(TextSize.ExtraLarge));
        Assert.Equal(1.5, LayoutAdaptation.TextScale(TextSize.Largest));
    }

    [Fact]
    public void Narrowing_the_window_hides_the_folder_pane_without_changing_the_preference()
    {
        ShellViewModel shell = NewShell();
        shell.ContentWidth = 1440;
        Assert.True(shell.IsFolderPaneExpanded);
        Assert.True(shell.IsFolderPaneVisible);
        int writesBefore = _settings.Writes.GetValueOrDefault(LayoutPreferences.SectionName);

        shell.ContentWidth = 1040;

        Assert.False(shell.IsFolderPaneVisible);
        Assert.True(shell.IsFolderPaneExpanded);
        Assert.Equal(writesBefore, _settings.Writes.GetValueOrDefault(LayoutPreferences.SectionName));
        Assert.True(_settings.Read(LayoutPreferences.SectionName, new LayoutPreferences()).IsFolderPaneExpanded);
    }

    [Fact]
    public void Narrowing_the_window_switches_to_a_single_column_without_changing_the_reading_pane_preference()
    {
        ShellViewModel shell = NewShell();
        shell.ContentWidth = 1440;
        Assert.Equal(ReadingPanePosition.Right, shell.EffectiveReadingPane);

        shell.ContentWidth = 760;

        Assert.True(shell.IsSingleColumn);
        Assert.Equal(ReadingPanePosition.Off, shell.EffectiveReadingPane);
        Assert.Equal(ReadingPanePosition.Right, shell.ReadingPanePosition);
        Assert.True(_workspace.IsSingleColumnLayout);
        Assert.Equal(ReadingPanePosition.Right, _settings.Read(LayoutPreferences.SectionName, new LayoutPreferences()).ReadingPane);
    }

    [Fact]
    public void Widening_the_window_again_restores_the_saved_layout()
    {
        ShellViewModel shell = NewShell();
        shell.ContentWidth = 760;
        Assert.True(shell.IsSingleColumn);

        shell.ContentWidth = 1440;

        Assert.False(shell.IsSingleColumn);
        Assert.True(shell.IsFolderPaneVisible);
        Assert.Equal(ReadingPanePosition.Right, shell.EffectiveReadingPane);
        Assert.False(_workspace.IsSingleColumnLayout);
    }

    [Fact]
    public void Enlarging_the_text_narrows_the_layout_without_changing_the_preference()
    {
        ShellViewModel shell = NewShell();
        shell.ContentWidth = 1440;
        Assert.Equal(LayoutMode.All, shell.Mode);

        shell.TextScale = LayoutAdaptation.TextScale(TextSize.ExtraLarge);

        Assert.Equal(LayoutMode.FolderPaneCollapsed, shell.Mode);
        Assert.True(shell.IsFolderPaneExpanded);
        Assert.False(_settings.Writes.ContainsKey(LayoutPreferences.SectionName));
    }

    [Fact]
    public void Reading_in_a_single_column_only_applies_when_the_pane_is_on_the_right()
    {
        ShellViewModel shell = NewShell();
        shell.ReadingPanePosition = ReadingPanePosition.Bottom;

        shell.ContentWidth = 760;

        Assert.False(shell.IsSingleColumn);
        Assert.Equal(ReadingPanePosition.Bottom, shell.EffectiveReadingPane);
    }

    [Fact]
    public void Pane_sizes_are_kept_within_the_limits_and_saved()
    {
        ShellViewModel shell = NewShell();

        shell.FolderPaneWidth = 10_000;
        shell.ListPaneWidth = 0;

        Assert.Equal(ShellTestValues.Limits.FolderMaxWidth, shell.FolderPaneWidth);
        Assert.Equal(ShellTestValues.Limits.ListMinWidth, shell.ListPaneWidth);

        LayoutPreferences saved = _settings.Read(LayoutPreferences.SectionName, new LayoutPreferences());
        Assert.Equal(ShellTestValues.Limits.FolderMaxWidth, saved.FolderPaneWidth);
        Assert.Equal(ShellTestValues.Limits.ListMinWidth, saved.ListPaneWidth);
    }

    [Fact]
    public void Saved_preferences_are_restored_on_the_next_start()
    {
        ShellViewModel first = NewShell();
        first.ReadingPanePosition = ReadingPanePosition.Bottom;
        first.IsFolderPaneExpanded = false;
        first.FolderPaneWidth = 300;
        first.ListPaneWidth = 500;
        first.ContentHeight = 1000;
        first.ReadingPaneHeight = 400;

        ShellViewModel second = NewShell();
        second.ContentHeight = 1000;

        Assert.Equal(ReadingPanePosition.Bottom, second.ReadingPanePosition);
        Assert.False(second.IsFolderPaneExpanded);
        Assert.Equal(300, second.FolderPaneWidth);
        Assert.Equal(500, second.ListPaneWidth);
        Assert.Equal(400, second.ReadingPaneHeight);
    }

    [Fact]
    public void Reading_the_preferences_at_startup_does_not_write_them_back()
    {
        _ = NewShell();

        Assert.False(_settings.Writes.ContainsKey(LayoutPreferences.SectionName));
    }

    [Fact]
    public void The_reading_pane_at_the_bottom_defaults_to_half_the_content_and_leaves_room_for_the_list()
    {
        ShellViewModel shell = NewShell();
        shell.ContentHeight = 900;

        Assert.Equal(450, shell.ReadingPaneHeight);

        shell.ReadingPaneHeight = 880;

        Assert.Equal(900 - ShellTestValues.Limits.ListMinHeight, shell.ReadingPaneHeight);
    }
}
