using MailDesk.Presentation.Attention;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Shell;

namespace MailDesk.Presentation.Tests.Attention;

public sealed class AttentionItemsTests
{
    private readonly InMemorySettingsStore _settings = new();
    private readonly AttentionService _attention;

    public AttentionItemsTests() => _attention = new AttentionService(_settings);

    [Fact]
    public void The_key_is_the_kind_and_the_entity()
    {
        AttentionItem item = Items.Make(kind: "account.offline", entity: "7");

        Assert.Equal("account.offline:7", item.Key);
    }

    [Fact]
    public void Registering_the_same_kind_and_entity_again_replaces_the_item_instead_of_adding_one()
    {
        _attention.Set("a", Items.Make(entity: "1", title: "舊的"));
        _attention.Set("a", Items.Make(entity: "1", title: "新的"));

        AttentionItem item = Assert.Single(_attention.Items);
        Assert.Equal("新的", item.Title);
        Assert.Equal(1, _attention.Count);
    }

    [Fact]
    public void A_snapshot_registered_again_after_a_refresh_does_not_duplicate_items()
    {
        AttentionItem[] snapshot = [Items.Make(entity: "1"), Items.Make(entity: "2")];

        _attention.Replace("a", snapshot);
        _attention.Replace("a", snapshot);

        Assert.Equal(2, _attention.Count);
        Assert.Equal(2, _attention.Items.Count);
    }

    [Fact]
    public void A_key_registered_only_by_id_shows_the_full_item_once_another_source_provides_it()
    {
        _attention.Add("sending", "submission:4");
        _attention.Set("outbox", Items.Make(kind: "submission", entity: "4", title: "季報"));

        AttentionItem item = Assert.Single(_attention.Items);
        Assert.Equal("季報", item.Title);
        Assert.Equal(1, _attention.Count);
    }

    [Fact]
    public void A_key_registered_only_by_id_is_listed_with_its_show_action_or_the_default_action()
    {
        using var culture = CultureScope.English();
        int shown = 0;
        int fallback = 0;
        _attention.DefaultAction = () => fallback++;
        _attention.Add("sending", "submission:4", () => shown++);
        _attention.Add("sync", "folder:9");

        IReadOnlyList<AttentionItem> items = _attention.Items;
        Assert.Equal(["folder:9", "submission:4"], items.Select(item => item.Key).Order(StringComparer.Ordinal));
        Assert.All(items, item => Assert.Equal("Item that needs attention", item.Title));
        foreach (AttentionItem item in items)
        {
            _attention.Invoke(item.PrimaryAction);
        }

        Assert.Equal(1, shown);
        Assert.Equal(1, fallback);
    }

    [Fact]
    public void Items_that_risk_data_come_first_then_accounts_that_cannot_sync_then_everything_else_newest_first()
    {
        DateTimeOffset now = FixedTimeProvider.Thursday;
        _attention.Set("a", Items.Make(entity: "old", at: now.AddHours(-3)));
        _attention.Set("a", Items.Make(entity: "account", priority: AttentionPriority.AccountCannotSync, at: now.AddHours(-5)));
        _attention.Set("a", Items.Make(entity: "new", at: now.AddHours(-1)));
        _attention.Set("a", Items.Make(entity: "unknown-outcome", priority: AttentionPriority.DataAtRisk, at: now.AddDays(-2)));
        _attention.Set("a", Items.Make(entity: "restore", priority: AttentionPriority.DataAtRisk, at: now.AddDays(-1)));

        Assert.Equal(
            ["test:restore", "test:unknown-outcome", "test:account", "test:new", "test:old"],
            _attention.Items.Select(item => item.Key));
    }

    [Fact]
    public void The_count_is_the_number_of_items_that_are_not_dismissed()
    {
        _attention.Set("a", Items.Make(entity: "1", dismissState: "Offline"));
        _attention.Set("a", Items.Make(entity: "2"));

        Assert.True(_attention.Dismiss("test:1"));

        Assert.Equal(1, _attention.Count);
        Assert.Equal(["test:2"], _attention.Items.Select(item => item.Key));
        Assert.True(_attention.IsVisible);
    }

    [Fact]
    public void With_every_item_dismissed_the_count_is_zero_and_nothing_is_shown()
    {
        List<string?> changed = [];
        _attention.Set("a", Items.Make(entity: "1", dismissState: "Low"));
        _attention.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        _attention.Dismiss("test:1");

        Assert.Equal(0, _attention.Count);
        Assert.False(_attention.IsVisible);
        Assert.Contains(nameof(AttentionService.IsVisible), changed);
    }

    [Fact]
    public void Items_that_cannot_be_dismissed_stay()
    {
        _attention.Set("a", Items.Make(entity: "1"));

        Assert.False(_attention.Dismiss("test:1"));
        Assert.False(_attention.Dismiss("test:missing"));

        Assert.Equal(1, _attention.Count);
    }

    [Fact]
    public void A_dismissed_item_stays_hidden_after_a_restart_while_the_same_problem_persists()
    {
        _attention.Replace("health", [Items.Make(kind: "health", entity: "Disk", dismissState: "DiskSpaceLow")]);
        _attention.Dismiss("health:Disk");
        _attention.Withdraw("health");

        var restarted = new AttentionService(_settings);
        restarted.Replace("health", [Items.Make(kind: "health", entity: "Disk", dismissState: "DiskSpaceLow")]);

        Assert.Equal(0, restarted.Count);
        Assert.Empty(restarted.Items);
    }

    [Fact]
    public void A_dismissed_item_appears_again_when_the_problem_changes()
    {
        _attention.Set("a", Items.Make(entity: "1", dismissState: "ConnectionFailed"));
        _attention.Dismiss("test:1");

        _attention.Set("a", Items.Make(entity: "1", dismissState: "ServerUnavailable"));

        Assert.Equal(1, _attention.Count);

        // 回到原本的狀態也不再隱藏：中間已經是另一個問題
        _attention.Set("a", Items.Make(entity: "1", dismissState: "ConnectionFailed"));
        Assert.Equal(1, _attention.Count);
    }

    [Fact]
    public void A_dismissed_item_appears_again_when_the_problem_is_resolved_and_happens_again()
    {
        AttentionItem disk = Items.Make(kind: "health", entity: "Disk", dismissState: "DiskSpaceLow");
        _attention.Replace("health", [disk]);
        _attention.Dismiss("health:Disk");
        Assert.Equal(0, _attention.Count);

        _attention.Replace("health", []);
        _attention.Replace("health", [disk]);

        Assert.Equal(1, _attention.Count);
    }

    [Fact]
    public void Withdrawing_or_removing_a_registration_does_not_forget_the_dismissal()
    {
        AttentionItem disk = Items.Make(kind: "health", entity: "Disk", dismissState: "DiskSpaceLow");
        _attention.Replace("health", [disk]);
        _attention.Dismiss("health:Disk");

        _attention.Withdraw("health");
        _attention.Set("health", disk);
        _attention.Remove("health", "health:Disk");
        _attention.Replace("health", [disk]);

        Assert.Equal(0, _attention.Count);
    }

    [Fact]
    public void A_snapshot_keeps_the_dismissal_of_a_problem_it_reports_as_unresolved()
    {
        AttentionItem offline = Items.Make(kind: "account.offline", entity: "1", dismissState: "ConnectionFailed");
        _attention.Replace("accounts", [offline]);
        _attention.Dismiss("account.offline:1");

        _attention.Replace("accounts", [], unresolved: ["account.offline:1"]);
        _attention.Replace("accounts", [offline]);

        Assert.Equal(0, _attention.Count);
    }

    [Fact]
    public void A_snapshot_from_another_source_does_not_clear_a_dismissal()
    {
        _attention.Replace("health", [Items.Make(kind: "health", entity: "Disk", dismissState: "DiskSpaceLow")]);
        _attention.Dismiss("health:Disk");

        _attention.Replace("accounts", []);

        Assert.Single(_settings.Read(AttentionService.SettingsSection, new AttentionPreferences()).Dismissed);
        Assert.Equal(0, _attention.Count);
    }

    [Fact]
    public void The_dismissal_is_saved_with_only_the_key_state_and_source()
    {
        _attention.Set("settings", Items.Make(kind: "settings.recovery", entity: "profile", dismissState: "Unreadable"));

        _attention.Dismiss("settings.recovery:profile");

        DismissedItem saved = Assert.Single(_settings.Read(AttentionService.SettingsSection, new AttentionPreferences()).Dismissed);
        Assert.Equal(("settings.recovery:profile", "Unreadable", "settings"), (saved.Key, saved.State, saved.Source));
    }

    [Fact]
    public void A_dismissal_that_cannot_be_saved_still_applies_for_this_run_and_is_reported()
    {
        List<Exception> failures = [];
        var attention = new AttentionService(new FailingSettingsStore()) { ReportFailure = failures.Add };
        attention.Set("a", Items.Make(entity: "1", dismissState: "Low"));

        Assert.True(attention.Dismiss("test:1"));

        Assert.Equal(0, attention.Count);
        Assert.IsType<IOException>(Assert.Single(failures));
    }

    [Fact]
    public void Showing_the_oldest_runs_the_primary_action_of_the_earliest_registered_item_that_is_not_dismissed()
    {
        List<string> invoked = [];
        _attention.Set("a", Items.Make(entity: "first", dismissState: "x", invoke: () => invoked.Add("first")));
        _attention.Set("a", Items.Make(entity: "second", invoke: () => invoked.Add("second")));
        _attention.Set("a", Items.Make(entity: "third", invoke: () => invoked.Add("third")));
        _attention.Dismiss("test:first");

        Assert.True(_attention.ShowOldest());

        Assert.Equal(["second"], invoked);
    }

    [Fact]
    public void A_failing_asynchronous_action_is_reported_instead_of_being_lost()
    {
        List<Exception> failures = [];
        _attention.ReportFailure = failures.Add;
        var action = new AttentionAction("前往", () => Task.FromException(new InvalidOperationException("broken")));

        _attention.Invoke(action);

        Assert.IsType<InvalidOperationException>(Assert.Single(failures));
    }

    [Fact]
    public void Item_changes_are_announced()
    {
        int changes = 0;
        _attention.ItemsChanged += (_, _) => changes++;

        _attention.Replace("a", [Items.Make(entity: "1"), Items.Make(entity: "2")]);
        _attention.Replace("a", [Items.Make(entity: "1")]);

        Assert.Equal(2, changes);
    }

    [Fact]
    public void Requesting_a_refresh_asks_the_sources_to_read_again()
    {
        int requests = 0;
        _attention.RefreshRequested += (_, _) => requests++;

        _attention.RequestRefresh();

        Assert.Equal(1, requests);
    }
}
