using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Shell;
using MailDesk.Presentation.Tray;

namespace MailDesk.Presentation.Tests.Tray;

/// <summary>設定中心「系統匣與開機啟動」頁面：登錄的資料、三個偏好與開機啟動的狀態。</summary>
public sealed class TrayAndStartupPageTests : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly InMemorySettingsStore _store = new();
    private readonly FakeStartupOnLogin _startup = new();
    private readonly TraySettingsService _settings;

    public TrayAndStartupPageTests() => _settings = new TraySettingsService(_store);

    public void Dispose() => _culture.Dispose();

    [Fact]
    public void The_page_is_registered_in_the_general_category_with_four_searchable_items()
    {
        SettingsCenterPageDescriptor descriptor = TrayAndStartupPage.Descriptor;

        Assert.Equal("trayAndStartup", descriptor.Id);
        Assert.Equal(SettingsCategory.General, descriptor.Category);
        Assert.Equal(300, descriptor.Order);
        Assert.Equal("系統匣與開機啟動", descriptor.Title());

        IReadOnlyList<SettingsSearchEntry> entries = descriptor.SearchEntries();
        Assert.Equal(["icon", "closeMainWindow", "badge", "startup"], entries.Select(entry => entry.ItemId));
        Assert.All(entries, entry =>
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Title));
            Assert.False(string.IsNullOrWhiteSpace(entry.Description));
            Assert.NotEmpty(entry.Keywords);
        });

        // 徽章的設定只在這個頁面上，所以它的關鍵字也涵蓋「通知與提醒」的說法
        SettingsSearchEntry badge = entries.Single(entry => entry.ItemId == "badge");
        Assert.Contains("通知", badge.Keywords);
    }

    [Fact]
    public async Task The_page_shows_the_current_preferences_and_the_startup_state()
    {
        using TrayAndStartupPage page = Create();

        await page.LoadAsync();

        Assert.True(page.ShowIcon);
        Assert.True(page.IsCloseMinimiseToTray);
        Assert.False(page.IsCloseExit);
        Assert.True(page.IsBadgeInboxUnread);
        Assert.False(page.StartupOnLogin);
        Assert.Equal(StartupOnLoginState.Off, page.StartupState);
        Assert.Equal("登入時不會啟動 MailDesk。", page.StartupStateText);
        Assert.Null(page.Message);
        Assert.Null(page.CloseNeedsIconNote);
        Assert.True(await page.ConfirmLeaveAsync());
    }

    [Fact]
    public async Task Turning_the_icon_off_forces_closing_the_main_window_to_exit_and_explains_why()
    {
        using TrayAndStartupPage page = Create();
        await page.LoadAsync();

        page.ShowIcon = false;

        Assert.False(page.CanMinimiseToTray);
        Assert.False(page.IsCloseMinimiseToTray);
        Assert.True(page.IsCloseExit);
        Assert.NotNull(page.CloseNeedsIconNote);
        Assert.False(_settings.MinimisesToTrayOnClose);
    }

    [Fact]
    public async Task The_close_behaviour_and_the_badge_count_are_saved()
    {
        using TrayAndStartupPage page = Create();
        await page.LoadAsync();

        page.IsCloseExit = true;
        page.IsBadgeNone = true;

        Assert.Equal(CloseMainWindowBehaviour.Exit, _settings.Current.CloseMainWindow);
        Assert.Equal(UnreadBadgeSource.None, _settings.BadgeCount);
        Assert.False(page.IsBadgeInboxUnread);
    }

    [Fact]
    public async Task Start_on_login_is_turned_on_and_off_through_the_registration()
    {
        using TrayAndStartupPage page = Create();
        await page.LoadAsync();

        page.StartupOnLogin = true;

        Assert.Equal(StartupOnLoginState.On, page.StartupState);
        Assert.Equal("登入 Windows 之後會啟動 MailDesk。", page.StartupStateText);
        Assert.Null(page.Message);

        page.StartupOnLogin = false;

        Assert.Equal(StartupOnLoginState.Off, page.StartupState);
    }

    [Fact]
    public async Task An_item_disabled_in_Windows_stays_registered_and_is_explained()
    {
        _startup.State = StartupOnLoginState.DisabledInWindows;
        using TrayAndStartupPage page = Create();

        await page.LoadAsync();

        Assert.True(page.StartupOnLogin);
        Assert.Equal(StartupOnLoginState.DisabledInWindows, page.StartupState);
        Assert.Contains("已在 Windows 中停用", page.StartupStateText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_registry_that_cannot_be_written_leaves_the_setting_unchanged_and_says_so()
    {
        _startup.CanWrite = false;
        using TrayAndStartupPage page = Create();
        await page.LoadAsync();

        page.StartupOnLogin = true;

        Assert.False(page.StartupOnLogin);
        Assert.Equal(StartupOnLoginState.Off, page.StartupState);
        Assert.NotNull(page.Message);
    }

    private TrayAndStartupPage Create() => new(_settings, _startup);
}
