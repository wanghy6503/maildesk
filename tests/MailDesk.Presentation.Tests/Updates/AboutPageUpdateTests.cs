using MailDesk.Core.Updates;
using MailDesk.Presentation.Settings.Pages;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Shell;
using MailDesk.Presentation.Updates;

namespace MailDesk.Presentation.Tests.Updates;

/// <summary>
/// 設定中心「關於」頁上更新的部分：狀態、上次檢查的時間、自動檢查的開關與兩個命令。
/// 更新服務是假的，不會下載任何東西，也不會對外連線。
/// </summary>
public sealed class AboutPageUpdateTests
{
    private static readonly DateTimeOffset Checked = new(2026, 12, 8, 9, 30, 0, TimeSpan.FromHours(8));

    private readonly InMemorySettingsStore _settings = new();
    private readonly FakeUpdateService _updates = new();
    private int _restarts;

    [Fact]
    public void A_build_without_an_update_source_shows_one_explanation_and_no_controls()
    {
        using var culture = CultureScope.English();
        _updates.IsAvailable = false;
        using AboutPage page = Create();

        Assert.False(page.IsUpdateAvailable);
        Assert.Equal(
            "This build has no update source, so it never checks for updates and never connects to the internet for them.",
            page.UpdateStatusText);
        Assert.False(page.CheckForUpdatesCommand.CanExecute(null));
        Assert.False(page.DownloadUpdateCommand.CanExecute(null));
    }

    [Fact]
    public void The_version_and_the_profile_directory_are_shown()
    {
        using AboutPage page = Create();

        Assert.Equal("1.0.0", page.Version);
        Assert.Equal(@"C:\profile", page.ProfileDirectory);
    }

    [Fact]
    public void Before_the_first_check_the_page_says_so()
    {
        using var culture = CultureScope.English();
        using AboutPage page = Create();

        Assert.True(page.IsUpdateAvailable);
        Assert.Equal("Not checked yet.", page.UpdateStatusText);
        Assert.Equal("Last checked: never", page.LastCheckedText);
    }

    [Fact]
    public async Task Checking_runs_the_service_and_the_result_appears_on_the_page()
    {
        using var culture = CultureScope.English();
        using AboutPage page = Create();

        await page.CheckForUpdatesCommand.ExecuteAsync(null);

        Assert.Equal(1, _updates.Checks);
        Assert.Equal("Version 2.0.0 is available.", page.UpdateStatusText);
        Assert.StartsWith("Last checked: ", page.LastCheckedText, StringComparison.Ordinal);
        Assert.True(page.DownloadUpdateCommand.CanExecute(null));
    }

    [Fact]
    public void Being_up_to_date_is_stated_and_leaves_nothing_to_download()
    {
        using var culture = CultureScope.English();
        using AboutPage page = Create();
        _updates.Publish(UpdateState.UpToDate, null);

        Assert.Equal("MailDesk is up to date.", page.UpdateStatusText);
        Assert.False(page.DownloadUpdateCommand.CanExecute(null));
    }

    [Fact]
    public void A_failed_check_is_stated_without_an_address_or_an_exception()
    {
        using var culture = CultureScope.English();
        using AboutPage page = Create();
        _updates.Publish(UpdateState.Failed, null);

        Assert.Equal("This check did not finish; try again later. The reason is in the log.", page.UpdateStatusText);
        Assert.True(page.CheckForUpdatesCommand.CanExecute(null));
    }

    [Fact]
    public void A_download_in_progress_shows_the_percentage_and_blocks_another_check()
    {
        using var culture = CultureScope.English();
        using AboutPage page = Create();
        _updates.Publish(new UpdateStatus(UpdateState.Downloading, "2.0.0", 42, Checked));

        Assert.Equal("Downloading 2.0.0 (42%).", page.UpdateStatusText);
        Assert.False(page.CheckForUpdatesCommand.CanExecute(null));
    }

    [Fact]
    public async Task Downloading_from_the_page_restarts_through_the_shared_exit_path()
    {
        using AboutPage page = Create();
        _updates.Publish(UpdateState.UpdateAvailable, "2.0.0");

        await page.DownloadUpdateCommand.ExecuteAsync(null);

        Assert.Equal(1, _restarts);
    }

    [Fact]
    public void Automatic_checking_is_on_by_default_and_the_switch_is_saved()
    {
        using AboutPage page = Create();

        Assert.True(page.AutomaticCheck);

        page.AutomaticCheck = false;

        Assert.False(page.AutomaticCheck);
        Assert.False(_settings.Read(UpdateSettings.SectionName, UpdateSettings.Default).AutomaticCheck);
        Assert.Equal(1, _settings.Writes[UpdateSettings.SectionName]);

        // 設成同一個值不再保存一次
        page.AutomaticCheck = false;
        Assert.Equal(1, _settings.Writes[UpdateSettings.SectionName]);
    }

    private AboutPage Create() =>
        new(
            new AboutInfo("1.0.0", @"C:\profile", @"C:\app\LICENSE", @"C:\app\THIRD_PARTY_NOTICES.md", _ => true, _ => true),
            new AboutUpdates(
                _updates,
                new UpdatePreferences(_settings),
                () =>
                {
                    _restarts++;
                    return Task.CompletedTask;
                },
                new FixedTime(Checked)),
            new InlineSynchronizationContext());

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class FakeUpdateService : IUpdateService
    {
        private UpdateStatus _status = UpdateStatus.Initial;

        public event EventHandler? StatusChanged;

        public bool IsAvailable { get; set; } = true;

        public string CurrentVersion => "1.0.0";

        public UpdateStatus Status => _status;

        public int Checks { get; private set; }

        public void Publish(UpdateState state, string? version) => Publish(new UpdateStatus(state, version, 0, Checked));

        public void Publish(UpdateStatus status)
        {
            _status = status;
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }

        public Task CheckAsync(CancellationToken cancellationToken)
        {
            Checks++;
            Publish(UpdateState.UpdateAvailable, "2.0.0");
            return Task.CompletedTask;
        }

        public Task DownloadAsync(CancellationToken cancellationToken)
        {
            Publish(UpdateState.ReadyToApply, _status.AvailableVersion);
            return Task.CompletedTask;
        }

        public bool ApplyAndRestart() => _status.State == UpdateState.ReadyToApply;
    }
}
