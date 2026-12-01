using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Commands;

namespace MailDesk.Presentation.Tests.Feedback;

public sealed class NotificationBarServiceTests
{
    private readonly RecordingAnnouncer _announcer = new();
    private readonly NotificationBarService _bar;

    public NotificationBarServiceTests() => _bar = new NotificationBarService(_announcer);

    [Fact]
    public void Publishing_the_same_id_again_updates_the_notification_instead_of_adding_one()
    {
        _bar.Publish(Note("offline", NotificationSeverity.Warning, "Offline"));
        _bar.Publish(Note("relogin", NotificationSeverity.Warning, "Sign in again"));

        _bar.Publish(Note("offline", NotificationSeverity.Warning, "Still offline"));

        Assert.Equal(["Still offline", "Sign in again"], _bar.Items.Select(item => item.Title));
    }

    [Fact]
    public void A_new_notification_is_announced_once_and_updates_are_not_announced()
    {
        using var culture = new UiCultureScope("en");

        _bar.Publish(Note("offline", NotificationSeverity.Warning, "Offline", "Changes are saved and sent later."));
        _bar.Publish(Note("offline", NotificationSeverity.Warning, "Offline", "Retrying in 30 seconds."));

        Assert.Equal(["Offline. Changes are saved and sent later."], _announcer.Announcements);
    }

    [Fact]
    public void Notifications_are_ordered_by_severity_and_then_by_when_they_were_first_published()
    {
        _bar.Publish(Note("a", NotificationSeverity.Info, "Info A"));
        _bar.Publish(Note("b", NotificationSeverity.Warning, "Warning B"));
        _bar.Publish(Note("c", NotificationSeverity.Error, "Error C"));
        _bar.Publish(Note("d", NotificationSeverity.Warning, "Warning D"));
        _bar.Publish(Note("e", NotificationSeverity.Success, "Success E"));

        // 更新內容不改變發布順序
        _bar.Publish(Note("b", NotificationSeverity.Warning, "Warning B updated"));

        Assert.Equal(["Error C", "Warning B updated", "Warning D", "Success E", "Info A"], _bar.Items.Select(item => item.Title));
    }

    [Fact]
    public void Changing_the_severity_on_update_moves_the_notification()
    {
        _bar.Publish(Note("a", NotificationSeverity.Warning, "A"));
        _bar.Publish(Note("b", NotificationSeverity.Warning, "B"));

        _bar.Publish(Note("b", NotificationSeverity.Error, "B"));

        Assert.Equal(["B", "A"], _bar.Items.Select(item => item.Title));
    }

    [Fact]
    public void At_most_three_are_shown_and_the_rest_are_counted()
    {
        using var culture = new UiCultureScope("zh-TW");
        PublishMany(5);

        Assert.Equal(["1", "2", "3"], _bar.VisibleItems.Select(item => item.Title));
        Assert.Equal(2, _bar.HiddenCount);
        Assert.True(_bar.HasOverflow);
        Assert.Equal("還有 2 則", _bar.OverflowText);
    }

    [Fact]
    public void Three_or_fewer_have_nothing_to_expand()
    {
        PublishMany(3);

        Assert.Equal(3, _bar.VisibleItems.Count);
        Assert.Equal(0, _bar.HiddenCount);
        Assert.False(_bar.HasOverflow);

        _bar.IsExpanded = true;
        Assert.False(_bar.IsExpanded);
    }

    [Fact]
    public void Expanding_shows_every_notification_and_collapsing_returns_to_three()
    {
        PublishMany(5);

        _bar.ToggleExpanded();
        Assert.True(_bar.IsExpanded);
        Assert.Equal(5, _bar.VisibleItems.Count);
        Assert.Equal(0, _bar.HiddenCount);

        _bar.ToggleExpanded();
        Assert.Equal(3, _bar.VisibleItems.Count);
    }

    [Fact]
    public void The_expanded_state_ends_when_the_overflow_is_gone()
    {
        PublishMany(4);
        _bar.IsExpanded = true;

        _bar.Remove("4");

        Assert.False(_bar.IsExpanded);
    }

    [Fact]
    public void The_publisher_removes_a_notification_by_id_when_the_problem_is_resolved()
    {
        _bar.Publish(Note("offline", NotificationSeverity.Warning, "Offline"));

        Assert.True(_bar.Remove("offline"));
        Assert.False(_bar.Remove("offline"));
        Assert.Empty(_bar.Items);
    }

    [Fact]
    public void A_dismissed_notification_does_not_come_back_in_the_same_run()
    {
        _bar.Publish(Note("offline", NotificationSeverity.Warning, "Offline"));

        Assert.True(_bar.Dismiss("offline"));
        _bar.Publish(Note("offline", NotificationSeverity.Warning, "Offline"));

        Assert.Empty(_bar.Items);
        Assert.Single(_announcer.Announcements);
    }

    [Fact]
    public void The_publisher_can_let_a_dismissed_notification_come_back()
    {
        _bar.Publish(Note("relogin", NotificationSeverity.Error, "Sign in again"));
        _bar.Dismiss("relogin");

        _bar.Publish(Note("relogin", NotificationSeverity.Error, "Sign in again") with { ShowAgainAfterDismissed = true });

        Assert.Single(_bar.Items);
        Assert.Equal(2, _announcer.Announcements.Count);
    }

    [Fact]
    public void A_notification_that_is_not_dismissible_cannot_be_dismissed()
    {
        _bar.Publish(Note("offline", NotificationSeverity.Warning, "Offline") with { IsDismissible = false });

        Assert.False(_bar.Dismiss("offline"));
        Assert.Single(_bar.Items);
    }

    [Fact]
    public void A_notification_can_have_at_most_two_actions()
    {
        FeedbackAction action = FeedbackTest.Action("Retry");

        _bar.Publish(Note("ok", NotificationSeverity.Info, "Two") with { Actions = [action, action] });

        Assert.Throws<ArgumentException>(() => _bar.Publish(Note("bad", NotificationSeverity.Info, "Three") with { Actions = [action, action, action] }));
    }

    [Fact]
    public async Task Running_an_action_keeps_the_notification_and_reports_a_failure_to_the_publisher()
    {
        var failure = new InvalidOperationException("Sign-in failed.");
        Exception? reported = null;
        _bar.Publish(Note("relogin", NotificationSeverity.Error, "Sign in again") with
        {
            Actions = [FeedbackTest.Action("Later"), FeedbackTest.Action("Sign in", () => throw failure, exception => reported = exception)],
        });

        await _bar.InvokeActionAsync("relogin", 1);

        Assert.Same(failure, reported);
        Assert.Single(_bar.Items);
    }

    private static Notification Note(string id, NotificationSeverity severity, string title, string message = "Details") =>
        new(id, severity, title, message);

    private void PublishMany(int count)
    {
        for (int number = 1; number <= count; number++)
        {
            string id = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
            _bar.Publish(Note(id, NotificationSeverity.Warning, id));
        }
    }
}
