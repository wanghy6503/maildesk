using MailDesk.Core.Diagnostics;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Attention;
using MailDesk.Presentation.Diagnostics;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Diagnostics;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Shell;

namespace MailDesk.Presentation.Tests.Attention;

public sealed class HealthAttentionSourceTests : IDisposable
{
    private static readonly DateTimeOffset First = FixedTimeProvider.Thursday;

    private readonly InMemorySettingsStore _settings = new();
    private readonly FakeHealth _health = new();
    private readonly RecordingSettingsLinks _links = new();
    private AttentionService _attention;
    private HealthAttentionSource _source;

    public HealthAttentionSourceTests()
    {
        _attention = new AttentionService(_settings);
        _source = Create();
    }

    public void Dispose() => _source.Dispose();

    [Fact]
    public void Nothing_is_registered_before_the_first_check_completes()
    {
        _source.Start();

        Assert.Empty(_attention.Items);
    }

    [Fact]
    public void Warnings_and_errors_become_items_and_normal_results_do_not()
    {
        using var culture = CultureScope.English();
        _source.Start();

        _health.Publish(Report(
            First,
            new HealthCheckItem(HealthCheckArea.BrowserRuntime, HealthStatus.Ok, HealthFinding.BrowserRuntimeSupported) { Version = "130.0" },
            new HealthCheckItem(HealthCheckArea.MailDatabase, HealthStatus.Error, HealthFinding.DatabaseIntegrityFailed) { Action = HealthAction.RestoreFromBackup, Count = 2 },
            new HealthCheckItem(HealthCheckArea.Disk, HealthStatus.Warning, HealthFinding.DiskSpaceLow) { Action = HealthAction.FreeDiskSpace, FreeBytes = 1024 }));

        Assert.Equal(["health:Disk", "health:MailDatabase"], _attention.Items.Select(item => item.Key).Order(StringComparer.Ordinal));
        AttentionItem database = _attention.Items.Single(item => item.Key == "health:MailDatabase");
        Assert.Equal(DiagnosticsText.Title(new HealthCheckItem(HealthCheckArea.MailDatabase, HealthStatus.Error, HealthFinding.DatabaseIntegrityFailed)), database.Title);
        Assert.Equal(AttentionSeverity.Error, database.Severity);
        Assert.False(database.CanDismiss);
        Assert.True(_attention.Items.Single(item => item.Key == "health:Disk").CanDismiss);
    }

    [Fact]
    public void The_primary_action_opens_the_settings_page_that_handles_the_problem()
    {
        _source.Start();
        _health.Publish(Report(
            First,
            new HealthCheckItem(HealthCheckArea.Disk, HealthStatus.Warning, HealthFinding.DiskSpaceLow) { Action = HealthAction.FreeDiskSpace },
            new HealthCheckItem(HealthCheckArea.BrowserRuntime, HealthStatus.Warning, HealthFinding.BrowserRuntimeOutdated) { Version = "100.0", MinimumVersion = "120.0" }));

        foreach (AttentionItem item in _attention.Items.OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            _attention.Invoke(item.PrimaryAction);
        }

        Assert.Equal(
            [
                (DiagnosticsSettingsPages.PageId, (string?)DiagnosticsSettingsPages.HealthCheckItem),
                (HealthActionTargets.StoragePageId, null),
            ],
            _links.Opened);
    }

    [Fact]
    public void A_problem_found_again_by_the_next_check_is_the_same_item_with_its_first_time()
    {
        _source.Start();
        var disk = new HealthCheckItem(HealthCheckArea.Disk, HealthStatus.Warning, HealthFinding.DiskSpaceLow);
        _health.Publish(Report(First, disk));

        _health.Publish(Report(First.AddHours(1), disk));

        AttentionItem item = Assert.Single(_attention.Items);
        Assert.Equal(First, item.OccurredAt);
    }

    [Fact]
    public void The_item_disappears_when_the_check_becomes_normal()
    {
        _source.Start();
        _health.Publish(Report(First, new HealthCheckItem(HealthCheckArea.Disk, HealthStatus.Warning, HealthFinding.DiskSpaceLow)));

        _health.Publish(Report(First.AddHours(1), new HealthCheckItem(HealthCheckArea.Disk, HealthStatus.Ok, HealthFinding.DiskSpaceSufficient)));

        Assert.Empty(_attention.Items);
    }

    [Fact]
    public void A_dismissed_warning_stays_hidden_after_a_restart_and_returns_after_it_was_resolved_and_found_again()
    {
        var low = new HealthCheckItem(HealthCheckArea.Disk, HealthStatus.Warning, HealthFinding.DiskSpaceLow);
        _source.Start();
        _health.Publish(Report(First, low));
        _attention.Dismiss("health:Disk");

        _source.Dispose();
        _attention = new AttentionService(_settings);
        _source = Create();
        _source.Start();
        Assert.Equal(0, _attention.Count);

        _health.Publish(Report(First.AddHours(1), new HealthCheckItem(HealthCheckArea.Disk, HealthStatus.Ok, HealthFinding.DiskSpaceSufficient)));
        _health.Publish(Report(First.AddHours(2), low));

        Assert.Equal(1, _attention.Count);
    }

    [Fact]
    public void Accounts_and_the_settings_file_are_left_to_their_own_sources_so_a_problem_is_listed_once()
    {
        _source.Start();

        _health.Publish(Report(
            First,
            new HealthCheckItem(HealthCheckArea.Account, HealthStatus.Error, HealthFinding.AccountNeedsSignIn) { Account = new AccountId(1), Action = HealthAction.SignInAgain },
            new HealthCheckItem(HealthCheckArea.Account, HealthStatus.Warning, HealthFinding.AccountRestoreHeld) { Account = new AccountId(2), Action = HealthAction.ReviewRestore },
            new HealthCheckItem(HealthCheckArea.Settings, HealthStatus.Warning, HealthFinding.SettingsResetUnreadable)));

        Assert.Empty(_attention.Items);
    }

    [Fact]
    public void A_search_index_that_needs_rebuilding_shares_the_key_of_the_search_index_source()
    {
        var signal = new StubIndexSignal { NeedsRebuild = true };
        using var index = new SearchIndexAttentionSource(_attention, signal, _links.Open, TimeProvider.System, new InlineSynchronizationContext());
        index.Start();
        _source.Start();

        _health.Publish(Report(
            First,
            new HealthCheckItem(HealthCheckArea.SearchIndex, HealthStatus.Warning, HealthFinding.SearchIndexNeedsRebuild) { Action = HealthAction.RebuildSearchIndex, Count = 5, Total = 10 }));

        AttentionItem item = Assert.Single(_attention.Items);
        Assert.Equal("searchIndex:rebuild", item.Key);
        Assert.False(item.CanDismiss);
        Assert.Equal(1, _attention.Count);
    }

    [Fact]
    public void A_search_index_that_is_only_updating_is_not_an_item()
    {
        _source.Start();

        _health.Publish(Report(First, new HealthCheckItem(HealthCheckArea.SearchIndex, HealthStatus.Warning, HealthFinding.SearchIndexUpdating) { Count = 5, Total = 10 }));

        Assert.Empty(_attention.Items);
    }

    private HealthAttentionSource Create() => new(_attention, _health, _links.Open, new FixedTimeProvider(First), new InlineSynchronizationContext());

    private static HealthCheckReport Report(DateTimeOffset completedAt, params HealthCheckItem[] items) => new(completedAt, HealthCheckDepth.Quick, items);
}
