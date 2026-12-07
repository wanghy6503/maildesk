using MailDesk.Presentation.Attention;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Attention;

public sealed class AttentionCenterViewModelTests : IDisposable
{
    private readonly AttentionService _attention = new();
    private readonly AttentionCenterViewModel _center;

    public AttentionCenterViewModelTests() => _center = new AttentionCenterViewModel(_attention, new FixedTimeProvider(FixedTimeProvider.Thursday));

    public void Dispose() => _center.Dispose();

    [Fact]
    public void Without_items_the_center_explains_that_nothing_needs_attention()
    {
        using var culture = CultureScope.English();
        var center = new AttentionCenterViewModel(new AttentionService(), TimeProvider.System);

        Assert.True(center.IsEmpty);
        Assert.Empty(center.Rows);
        Assert.Equal("Nothing needs your attention right now.", center.EmptyText);
    }

    [Fact]
    public void Rows_follow_the_order_of_the_items_and_keep_their_instance_when_the_order_changes()
    {
        DateTimeOffset now = FixedTimeProvider.Thursday;
        _attention.Set("a", Items.Make(entity: "1", at: now.AddHours(-2)));
        _attention.Set("a", Items.Make(entity: "2", at: now.AddHours(-1)));
        AttentionRowViewModel first = _center.Rows[1];

        _attention.Set("a", Items.Make(entity: "3", priority: AttentionPriority.DataAtRisk, at: now.AddDays(-1)));

        Assert.Equal(["test:3", "test:2", "test:1"], _center.Rows.Select(row => row.Key));
        Assert.Same(first, _center.Rows[2]);
        Assert.False(_center.IsEmpty);
    }

    [Fact]
    public void Each_row_shows_the_description_the_local_time_and_its_actions_with_readable_names()
    {
        using var culture = CultureScope.English();
        _attention.Set("a", Items.Make(entity: "1", title: "Quarterly report", at: new DateTimeOffset(2026, 12, 24, 1, 5, 0, TimeSpan.Zero), dismissState: "x"));

        AttentionRowViewModel row = Assert.Single(_center.Rows);

        Assert.Equal("Quarterly report", row.Title);
        Assert.Equal("說明", row.Description);
        Assert.Equal("12/24/2026 9:05 AM", row.Time);
        Assert.Equal("前往", row.ActionLabel);
        Assert.Equal("前往: Quarterly report", row.ActionName);
        Assert.True(row.CanDismiss);
        Assert.Equal("Dismiss: Quarterly report", row.DismissName);
        Assert.Equal("Quarterly report. 說明. 12/24/2026 9:05 AM", row.AutomationName);
        Assert.Equal(row.AutomationName, row.ToString());
    }

    [Fact]
    public void Invoking_a_row_closes_the_center_before_running_its_primary_action()
    {
        bool? openWhenInvoked = null;
        _attention.Set("a", Items.Make(entity: "1", invoke: () => openWhenInvoked = _center.IsOpen));
        _center.IsOpen = true;

        _center.Rows[0].InvokeCommand.Execute(null);

        Assert.False(openWhenInvoked);
        Assert.False(_center.IsOpen);
    }

    [Fact]
    public void Dismissing_a_row_removes_it_and_lowers_the_count_while_the_center_stays_open()
    {
        _attention.Set("a", Items.Make(entity: "1", dismissState: "Low"));
        _attention.Set("a", Items.Make(entity: "2"));
        _center.IsOpen = true;

        _center.Rows.Single(row => row.Key == "test:1").DismissCommand.Execute(null);

        Assert.Equal(["test:2"], _center.Rows.Select(row => row.Key));
        Assert.Equal(1, _attention.Count);
        Assert.True(_center.IsOpen);
    }

    [Fact]
    public void A_row_that_cannot_be_dismissed_ignores_the_dismiss_command()
    {
        _attention.Set("a", Items.Make(entity: "1"));

        AttentionRowViewModel row = Assert.Single(_center.Rows);
        Assert.False(row.CanDismiss);
        row.DismissCommand.Execute(null);

        Assert.Single(_center.Rows);
    }

    [Fact]
    public void Showing_the_oldest_item_keeps_the_quick_path_and_closes_the_center()
    {
        List<string> invoked = [];
        DateTimeOffset now = FixedTimeProvider.Thursday;
        _attention.Set("a", Items.Make(entity: "registered-first", at: now, invoke: () => invoked.Add("first")));
        _attention.Set("a", Items.Make(entity: "registered-later", priority: AttentionPriority.DataAtRisk, at: now, invoke: () => invoked.Add("later")));
        _center.IsOpen = true;

        _center.ShowOldestCommand.Execute(null);

        Assert.Equal(["first"], invoked);
        Assert.False(_center.IsOpen);
    }

    [Fact]
    public void Opening_the_center_asks_the_sources_to_refresh()
    {
        int refreshes = 0;
        _attention.RefreshRequested += (_, _) => refreshes++;

        _center.Toggle();
        _center.Toggle();

        Assert.Equal(1, refreshes);
        Assert.False(_center.IsOpen);
    }

    [Fact]
    public void The_open_command_opens_the_center_from_the_keyboard()
    {
        var registry = new CommandRegistry(WorkspaceCommands.Create());
        _center.BindCommand(registry);

        new CommandDispatcher(registry, new FakeCommandContext()).Execute(CommandIds.AttentionOpen);

        Assert.True(_center.IsOpen);
    }
}
