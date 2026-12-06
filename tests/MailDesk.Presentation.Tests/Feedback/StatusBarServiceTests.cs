using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Commands;

namespace MailDesk.Presentation.Tests.Feedback;

public sealed class StatusBarServiceTests
{
    private readonly StatusBarService _status = new() { IdleText = "Last synced at 2:32 PM" };

    [Fact]
    public void Without_activities_or_alerts_the_idle_text_is_shown()
    {
        Assert.Equal((StatusKind.Idle, "Last synced at 2:32 PM"), (_status.Kind, _status.StatusText));
    }

    [Fact]
    public void One_activity_shows_its_description()
    {
        _status.Start(new Activity("sync-work", "Syncing Inbox") { AccountName = "Work", Progress = 0.4 });

        Assert.Equal((StatusKind.Busy, "Syncing Inbox"), (_status.Kind, _status.StatusText));
    }

    [Fact]
    public void Several_activities_show_how_many_are_in_progress()
    {
        using var culture = new UiCultureScope("en");
        _status.Start(new Activity("sync-work", "Syncing Inbox"));
        _status.Start(new Activity("sync-home", "Syncing Sent"));

        Assert.Equal((StatusKind.Busy, "2 tasks in progress"), (_status.Kind, _status.StatusText));
    }

    [Fact]
    public void A_connection_alert_takes_priority_over_activities_until_it_is_cleared()
    {
        _status.Start(new Activity("sync-work", "Syncing Inbox"));

        _status.ConnectionAlert = "Offline";
        Assert.Equal((StatusKind.Attention, "Offline"), (_status.Kind, _status.StatusText));

        _status.ConnectionAlert = null;
        Assert.Equal((StatusKind.Busy, "Syncing Inbox"), (_status.Kind, _status.StatusText));
    }

    [Fact]
    public void A_notice_replaces_the_idle_text_without_changing_the_kind_until_it_is_cleared()
    {
        var changed = new List<string?>();
        _status.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        _status.Notice = "Taiwan Traditional display is temporarily unavailable";
        Assert.Equal((StatusKind.Idle, "Taiwan Traditional display is temporarily unavailable"), (_status.Kind, _status.StatusText));
        Assert.Contains(nameof(StatusBarService.StatusText), changed);

        _status.Notice = null;
        Assert.Equal((StatusKind.Idle, "Last synced at 2:32 PM"), (_status.Kind, _status.StatusText));
    }

    [Fact]
    public void Activities_and_alerts_take_priority_over_a_notice()
    {
        _status.Notice = "Taiwan Traditional display is temporarily unavailable";

        _status.Start(new Activity("sync-work", "Syncing Inbox"));
        Assert.Equal((StatusKind.Busy, "Syncing Inbox"), (_status.Kind, _status.StatusText));

        _status.ConnectionAlert = "Offline";
        Assert.Equal((StatusKind.Attention, "Offline"), (_status.Kind, _status.StatusText));

        _status.ConnectionAlert = null;
        _status.Finish("sync-work");
        Assert.Equal((StatusKind.Idle, "Taiwan Traditional display is temporarily unavailable"), (_status.Kind, _status.StatusText));
    }

    [Fact]
    public void Finishing_the_last_activity_returns_to_the_idle_text()
    {
        _status.Start(new Activity("sync-work", "Syncing Inbox"));

        _status.Finish("sync-work");

        Assert.Equal(StatusKind.Idle, _status.Kind);
        Assert.Empty(_status.Activities);
    }

    [Fact]
    public void The_activity_panel_lists_every_activity_in_start_order_with_updates_in_place()
    {
        _status.Start(new Activity("a", "First"));
        _status.Start(new Activity("b", "Second"));
        _status.Update(new Activity("a", "First, half done") { Progress = 0.5 });
        _status.Start(new Activity("b", "Second, restarted"));

        Assert.Equal(["First, half done", "Second, restarted"], _status.Activities.Select(activity => activity.Description));
        Assert.Equal(0.5, _status.Activities[0].Progress);
    }

    [Fact]
    public void A_late_update_after_the_activity_finished_is_ignored()
    {
        _status.Start(new Activity("a", "First"));
        _status.Finish("a");

        _status.Update(new Activity("a", "First, late report"));

        Assert.Empty(_status.Activities);
    }

    [Fact]
    public void Status_changes_are_reported_for_binding()
    {
        List<string?> changed = [];
        _status.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        _status.Start(new Activity("a", "First"));

        Assert.Contains(nameof(StatusBarService.Activities), changed);
        Assert.Contains(nameof(StatusBarService.StatusText), changed);
        Assert.Contains(nameof(StatusBarService.Kind), changed);
    }
}
