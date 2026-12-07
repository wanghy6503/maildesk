using MailDesk.Core.Mailbox;
using MailDesk.Core.Settings;
using MailDesk.Presentation.Settings;
using MailDesk.Presentation.Settings.Pages;
using MailDesk.Presentation.Shell;
using MailDesk.Presentation.Startup;
using MailDesk.Presentation.Tests.Operations;
using MailDesk.Presentation.Tests.Shell;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Settings.Pages;

/// <summary>
/// 「外觀」頁：每個選擇立即經由擁有者（外觀、版面、快速動作）保存並通知；快速設定、命令與檢視選項選單經由同一組擁有者，
/// 它們的變更立即反映在頁面上，頁面的變更也立即反映在它們身上。
/// </summary>
public sealed class AppearancePageTests : IDisposable
{
    private readonly OperationHarness _operations = new();
    private readonly InMemorySettingsStore _store = new();
    private readonly AppearanceController _appearance;
    private readonly ShellViewModel _shell;

    public AppearancePageTests()
    {
        _appearance = new AppearanceController(_store);
        _shell = new ShellViewModel(new WorkspaceContext(new MailboxView(MailboxViewKind.UnifiedInbox)), _store, ShellTestValues.Limits, ShellTestValues.Breakpoints);
    }

    public void Dispose() => _operations.Dispose();

    [Fact]
    public void Choosing_each_appearance_option_saves_it_through_its_owner_and_the_owner_announces_the_change()
    {
        using var page = new AppearancePage(_appearance, _shell, _operations.QuickActions);
        int appearanceChanges = 0;
        _appearance.Changed += (_, _) => appearanceChanges++;

        page.SelectedTheme = page.Themes.Single(option => option.Value == ThemePreference.Dark);
        page.SelectedAccent = page.Accents.Single(option => option.Value == AccentColorSource.System);
        page.SelectedDensity = page.Densities.Single(option => option.Value == Density.Compact);
        page.SelectedTextSize = page.TextSizes.Single(option => option.Value == TextSize.Large);

        AppearancePreferences saved = _store.Read(AppearancePreferences.SectionName, new AppearancePreferences());
        Assert.Equal(new AppearancePreferences { Theme = ThemePreference.Dark, AccentColor = AccentColorSource.System, Density = Density.Compact, TextSize = TextSize.Large }, saved);
        Assert.Equal(4, appearanceChanges);
        Assert.Equal(ThemePreference.Dark, page.SelectedTheme.Value);
    }

    [Fact]
    public void The_reading_pane_and_folder_pane_are_saved_in_the_layout_and_follow_changes_made_elsewhere()
    {
        using var page = new AppearancePage(_appearance, _shell, _operations.QuickActions);
        List<string?> changes = [];
        page.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        page.SelectedReadingPane = page.ReadingPanes.Single(option => option.Value == ReadingPanePosition.Bottom);
        page.IsFolderPaneExpanded = false;

        Assert.Equal(ReadingPanePosition.Bottom, _shell.ReadingPanePosition);
        Assert.False(_shell.IsFolderPaneExpanded);
        LayoutPreferences layout = _store.Read(LayoutPreferences.SectionName, new LayoutPreferences());
        Assert.Equal(ReadingPanePosition.Bottom, layout.ReadingPane);
        Assert.False(layout.IsFolderPaneExpanded);

        // 檢視選項選單（或快速設定）改變閱讀窗格：頁面立即顯示新的值
        changes.Clear();
        _shell.ReadingPanePosition = ReadingPanePosition.Off;
        Assert.Equal(ReadingPanePosition.Off, page.SelectedReadingPane.Value);
        Assert.NotEmpty(changes);
    }

    [Fact]
    public void A_theme_chosen_in_the_quick_settings_or_by_a_command_shows_on_the_page_at_once()
    {
        using var page = new AppearancePage(_appearance, _shell, _operations.QuickActions);
        List<string?> changes = [];
        page.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        _appearance.SetTheme(ThemePreference.Light);
        _appearance.SetDensity(Density.Compact);

        Assert.Equal(ThemePreference.Light, page.SelectedTheme.Value);
        Assert.Equal(Density.Compact, page.SelectedDensity.Value);
        Assert.Contains(string.Empty, changes);
    }

    [Fact]
    public void A_theme_given_on_the_command_line_is_explained_until_the_user_chooses_a_theme()
    {
        var appearance = new AppearanceController(_store, AppThemeMode.Light);
        using var page = new AppearancePage(appearance, _shell, null);
        Assert.NotNull(page.ThemeOverrideNote);

        // 選擇與偏好相同的主題也要取消啟動參數的指定
        page.SelectedTheme = page.Themes.Single(option => option.Value == ThemePreference.System);

        Assert.Null(appearance.ThemeOverride);
        Assert.Null(page.ThemeOverrideNote);
    }

    [Fact]
    public void Quick_actions_are_chosen_per_slot_duplicates_keep_the_first_and_changes_elsewhere_show_on_the_page()
    {
        using var page = new AppearancePage(_appearance, _shell, _operations.QuickActions);
        Assert.True(page.QuickActionsAvailable);
        Assert.Null(page.QuickActionsNote);
        Assert.Equal(4, page.QuickActionSlots.Count);
        Assert.Equal("MailDesk.Settings.QuickAction1", page.QuickActionSlots[0].AutomationId);

        page.QuickActionSlots[0].Selected = page.QuickActionSlots[0].Options.Single(option => option.Value == QuickAction.MarkJunk);
        Assert.Equal(QuickAction.MarkJunk, _operations.QuickActions.Chosen[0]);

        // 第二個位置選了同一個動作：只留第一個，頁面顯示實際生效的選擇
        page.QuickActionSlots[1].Selected = page.QuickActionSlots[1].Options.Single(option => option.Value == QuickAction.MarkJunk);
        Assert.Equal(_operations.QuickActions.Chosen, page.QuickActionSlots.Select(slot => slot.Selected.Value).OfType<QuickAction>());

        _operations.QuickActions.Choose([QuickAction.Archive]);
        Assert.Equal(QuickAction.Archive, page.QuickActionSlots[0].Selected.Value);
        Assert.Null(page.QuickActionSlots[1].Selected.Value);
    }

    [Fact]
    public void With_sample_data_quick_actions_are_unavailable_and_say_so()
    {
        using var page = new AppearancePage(_appearance, _shell, null);

        Assert.False(page.QuickActionsAvailable);
        Assert.Equal(SettingsPage.SampleDataUnavailableText, page.QuickActionsNote);
        Assert.All(page.QuickActionSlots, slot => Assert.Null(slot.Selected.Value));
    }

    [Fact]
    public void A_released_page_stops_listening_to_its_owners()
    {
        var page = new AppearancePage(_appearance, _shell, _operations.QuickActions);
        int changes = 0;
        page.PropertyChanged += (_, _) => changes++;
        page.Dispose();

        _appearance.SetTheme(ThemePreference.Dark);
        _shell.ReadingPanePosition = ReadingPanePosition.Bottom;
        _operations.QuickActions.Choose([QuickAction.Delete]);

        Assert.Equal(0, changes);
    }
}
