using MailDesk.Core.Updates;
using MailDesk.Presentation.Attention;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Attention;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Shell;
using MailDesk.Presentation.Tests.Tray;
using MailDesk.Presentation.Updates;

namespace MailDesk.Presentation.Tests.Updates;

/// <summary>
/// 有新版本時的通知與自動檢查的時機。更新服務是假的，不會下載任何東西，也不會對外連線。
/// </summary>
public sealed class UpdateNoticeTests : IDisposable
{
    private readonly InMemorySettingsStore _settings = new();
    private readonly TestClock _clock = new();
    private readonly RecordingShutdown _shutdown = new();
    private readonly FakeUpdateService _updates = new();
    private readonly AttentionService _attention;
    private readonly UpdateNotice _notice;

    public UpdateNoticeTests()
    {
        _attention = new AttentionService(_settings, _clock);
        _notice = new UpdateNotice(_attention, _updates, _settings, _shutdown, _clock, new InlineSynchronizationContext());
    }

    public void Dispose() => _notice.Dispose();

    [Fact]
    public void Automatic_checking_runs_once_at_startup_and_once_a_day()
    {
        _notice.Start();
        Assert.Equal(1, _updates.Checks);

        _clock.Advance(TimeSpan.FromHours(23));
        Assert.Equal(1, _updates.Checks);

        _clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(2, _updates.Checks);

        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(3, _updates.Checks);
    }

    [Fact]
    public void Turning_automatic_checking_off_leaves_only_the_manual_check()
    {
        _settings.Write(UpdateSettings.SectionName, new UpdateSettings { AutomaticCheck = false });

        _notice.Start();

        Assert.Equal(0, _updates.Checks);
        _clock.Advance(TimeSpan.FromDays(3));
        Assert.Equal(0, _updates.Checks);
    }

    [Fact]
    public void A_build_without_an_update_source_never_checks_and_never_shows_an_item()
    {
        _updates.IsAvailable = false;

        _notice.Start();

        Assert.Equal(0, _updates.Checks);
        Assert.Empty(_attention.Items);
    }

    [Fact]
    public void A_newer_version_becomes_an_item_whose_action_downloads_and_restarts()
    {
        using var culture = CultureScope.English();
        _notice.Start();
        _updates.Publish(UpdateState.UpdateAvailable, "2.0.0");

        AttentionItem item = Assert.Single(_attention.Items);
        Assert.Equal("update.available:application", item.Key);
        Assert.Equal("An update is available", item.Title);
        Assert.Equal(AttentionSeverity.Warning, item.Severity);
        Assert.Equal(AttentionPriority.Normal, item.Priority);
        Assert.Equal("Download and restart", item.PrimaryAction.Label);

        _attention.Invoke(item.PrimaryAction);

        Assert.Equal(1, _updates.Downloads);
        Assert.Equal(1, _updates.Applies);
        Assert.Equal(1, _shutdown.Exits);
    }

    /// <summary>已經下載完成時不再下載一次，直接重新啟動。</summary>
    [Fact]
    public void An_update_that_was_already_downloaded_only_restarts()
    {
        _notice.Start();
        _updates.Publish(UpdateState.ReadyToApply, "2.0.0");

        _attention.Invoke(Assert.Single(_attention.Items).PrimaryAction);

        Assert.Equal(0, _updates.Downloads);
        Assert.Equal(1, _updates.Applies);
        Assert.Equal(1, _shutdown.Exits);
    }

    [Theory]
    [InlineData(UpdateState.Checking)]
    [InlineData(UpdateState.UpToDate)]
    [InlineData(UpdateState.Failed)]
    public void Checking_being_up_to_date_and_failing_do_not_take_up_the_attention_centre(UpdateState state)
    {
        _notice.Start();
        _updates.Publish(state, null);

        Assert.Empty(_attention.Items);
    }

    [Fact]
    public void An_item_that_was_dismissed_comes_back_when_a_later_version_is_released()
    {
        _notice.Start();
        _updates.Publish(UpdateState.UpdateAvailable, "2.0.0");

        AttentionItem item = Assert.Single(_attention.Items);
        Assert.True(item.CanDismiss);
        _attention.Dismiss(item.Key);
        Assert.Empty(_attention.Items);

        _updates.Publish(UpdateState.UpdateAvailable, "3.0.0");
        Assert.Single(_attention.Items);
    }

    [Fact]
    public void Disposing_withdraws_the_item_and_stops_the_daily_check()
    {
        _notice.Start();
        _updates.Publish(UpdateState.UpdateAvailable, "2.0.0");
        Assert.Single(_attention.Items);

        _notice.Dispose();

        Assert.Empty(_attention.Items);
        Assert.Equal(0, _clock.ActiveTimers);
    }

    private sealed class FakeUpdateService : IUpdateService
    {
        private UpdateStatus _status = UpdateStatus.Initial;

        public event EventHandler? StatusChanged;

        public bool IsAvailable { get; set; } = true;

        public string CurrentVersion => "1.0.0";

        public UpdateStatus Status => _status;

        public int Checks { get; private set; }

        public int Downloads { get; private set; }

        public int Applies { get; private set; }

        public void Publish(UpdateState state, string? version)
        {
            _status = new UpdateStatus(state, version, 0, null);
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }

        public Task CheckAsync(CancellationToken cancellationToken)
        {
            Checks++;
            return Task.CompletedTask;
        }

        public Task DownloadAsync(CancellationToken cancellationToken)
        {
            Downloads++;
            Publish(UpdateState.ReadyToApply, _status.AvailableVersion);
            return Task.CompletedTask;
        }

        public bool ApplyAndRestart()
        {
            if (_status.State != UpdateState.ReadyToApply)
            {
                return false;
            }

            Applies++;
            return true;
        }
    }
}
