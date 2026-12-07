using MailDesk.Core.Restore;
using MailDesk.Core.Settings;
using MailDesk.Presentation.Attention;
using MailDesk.Presentation.Diagnostics;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Restore;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Shell;

namespace MailDesk.Presentation.Tests.Attention;

/// <summary>屬於整個設定檔的來源：還原後的暫停、需要重建的全文索引、啟動時改用預設值的設定檔。</summary>
public sealed class ProfileAttentionSourceTests
{
    private readonly InMemorySettingsStore _settings = new();
    private readonly RecordingSettingsLinks _links = new();
    private readonly TestClock _clock = new();
    private readonly AttentionService _attention;

    public ProfileAttentionSourceTests() => _attention = new AttentionService(_settings, _clock);

    [Fact]
    public void A_profile_on_hold_after_a_restore_is_the_first_item_and_opens_the_restore_review()
    {
        using var culture = CultureScope.English();
        DateTimeOffset restoredAt = _clock.Now.AddDays(-3);
        var hold = new StubRestoreHold
        {
            State = new RestoreHoldState(true, new RestoreOrigin(new DateTimeOffset(2026, 12, 20, 2, 0, 0, TimeSpan.Zero), BackupScope.UserData, "1.0"), restoredAt, null),
        };
        _attention.Set("other", Items.Make(entity: "newer", at: _clock.Now));
        using var source = new RestoreHoldAttentionSource(_attention, hold, _links.Open, _clock, new InlineSynchronizationContext());

        source.Start();

        AttentionItem item = _attention.Items[0];
        Assert.Equal("restore.hold:profile", item.Key);
        Assert.Equal(AttentionPriority.DataAtRisk, item.Priority);
        Assert.Equal(restoredAt, item.OccurredAt);
        Assert.Contains("12/20/2026 10:00 AM", item.Description, StringComparison.Ordinal);
        Assert.False(item.CanDismiss);
        _attention.Invoke(item.PrimaryAction);
        Assert.Equal([(RestoreReviewPageViewModel.PageId, (string?)null)], _links.Opened);
    }

    [Fact]
    public async Task The_restore_hold_item_disappears_when_the_user_resumes()
    {
        var hold = new StubRestoreHold { State = new RestoreHoldState(true, null, null, null) };
        using var source = new RestoreHoldAttentionSource(_attention, hold, _links.Open, _clock, new InlineSynchronizationContext());
        source.Start();
        Assert.Equal(1, _attention.Count);

        await hold.ReleaseAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, _attention.Count);
    }

    [Fact]
    public void A_profile_that_was_not_restored_has_no_item()
    {
        using var source = new RestoreHoldAttentionSource(_attention, new StubRestoreHold(), _links.Open, _clock, new InlineSynchronizationContext());

        source.Start();

        Assert.Empty(_attention.Items);
    }

    [Fact]
    public void A_search_index_that_needs_rebuilding_is_an_item_that_opens_the_rebuild_and_disappears_once_rebuilt()
    {
        var signal = new StubIndexSignal();
        using var source = new SearchIndexAttentionSource(_attention, signal, _links.Open, _clock, new InlineSynchronizationContext());
        source.Start();
        Assert.Empty(_attention.Items);

        signal.NeedsRebuild = true;
        signal.NeedsRebuild = true;

        AttentionItem item = Assert.Single(_attention.Items);
        Assert.Equal("searchIndex:rebuild", item.Key);
        Assert.False(item.CanDismiss);
        _attention.Invoke(item.PrimaryAction);
        Assert.Equal([(HealthActionTargets.StoragePageId, (string?)HealthActionTargets.RebuildIndexItem)], _links.Opened);

        signal.NeedsRebuild = false;
        Assert.Empty(_attention.Items);
    }

    [Fact]
    public void Settings_reset_to_defaults_at_startup_is_a_dismissable_item_that_opens_diagnostics()
    {
        using var culture = CultureScope.English();
        var settings = new FailingSettingsStore(new SettingsRecovery(SettingsRecoveryReason.Unreadable, @"C:\Users\someone\settings.backup-20261224.json"));

        SettingsRecoveryAttention.Publish(_attention, settings, _links.Open, _clock);

        AttentionItem item = Assert.Single(_attention.Items);
        Assert.Equal("settings.recovery:profile", item.Key);
        Assert.Contains("settings.backup-20261224.json", item.Description, StringComparison.Ordinal);
        Assert.Equal("Unreadable", item.DismissState);
        _attention.Invoke(item.PrimaryAction);
        Assert.Equal([(DiagnosticsSettingsPages.PageId, (string?)DiagnosticsSettingsPages.HealthCheckItem)], _links.Opened);
    }

    [Fact]
    public void A_dismissed_settings_reset_saves_no_path_and_is_forgotten_after_a_normal_start()
    {
        var recovered = new FailingSettingsStore(new SettingsRecovery(SettingsRecoveryReason.NewerVersion, @"C:\Users\someone\settings.backup.json"));
        SettingsRecoveryAttention.Publish(_attention, recovered, _links.Open, _clock);
        _attention.Dismiss("settings.recovery:profile");

        DismissedItem saved = Assert.Single(_settings.Read(AttentionService.SettingsSection, new AttentionPreferences()).Dismissed);
        Assert.DoesNotContain("someone", saved.State, StringComparison.Ordinal);

        var restarted = new AttentionService(_settings, _clock);
        SettingsRecoveryAttention.Publish(restarted, _settings, _links.Open, _clock);

        Assert.Empty(_settings.Read(AttentionService.SettingsSection, new AttentionPreferences()).Dismissed);
    }

}
