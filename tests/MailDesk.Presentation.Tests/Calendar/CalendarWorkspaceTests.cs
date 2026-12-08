using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Calendar;

public sealed class CalendarWorkspaceTests
{
    private readonly WorkspaceContext _workspace = new(new MailboxView(MailboxViewKind.UnifiedInbox));

    public static TheoryData<string> OtherModes => ["outbox", "contacts", "assistant"];

    [Fact]
    public void Showing_the_calendar_replaces_the_list_and_leaves_no_thread_targets()
    {
        _workspace.SetItems([new ThreadId(1)], []);
        _workspace.Click(new ThreadId(1));

        _workspace.ShowCalendar();

        Assert.True(_workspace.IsCalendarShown);
        Assert.True(_workspace.IsListReplaced);
        Assert.Empty(_workspace.TargetThreads);
        Assert.Null(_workspace.TargetThread);
        Assert.False(_workspace.Escape());
        Assert.False(_workspace.GoBack());
        Assert.Equal([new ThreadId(1)], _workspace.SelectedThreads);
    }

    [Theory]
    [MemberData(nameof(OtherModes))]
    public void The_calendar_and_any_other_mode_are_never_shown_together(string other)
    {
        _workspace.ShowCalendar();
        Show(other);
        Assert.False(_workspace.IsCalendarShown);
        Assert.True(IsShown(other));

        _workspace.ShowCalendar();
        Assert.True(_workspace.IsCalendarShown);
        Assert.False(IsShown(other));
    }

    [Fact]
    public void Going_to_any_view_or_searching_returns_from_the_calendar_to_the_list()
    {
        _workspace.ShowCalendar();
        _workspace.NavigateTo(_workspace.CurrentView);
        Assert.False(_workspace.IsCalendarShown);

        _workspace.ShowCalendar();
        _workspace.Search("報價");
        Assert.False(_workspace.IsCalendarShown);
        Assert.True(_workspace.CurrentView.IsSearch);

        _workspace.ShowCalendar();
        _workspace.Search(new MailboxView(MailboxViewKind.AllMail) { SearchText = "合約" });
        Assert.False(_workspace.IsCalendarShown);
    }

    [Fact]
    public void Showing_the_calendar_closes_a_reading_view_over_the_list_and_raises_the_change()
    {
        _workspace.ReadingPanePosition = ReadingPanePosition.Off;
        _workspace.SetItems([new ThreadId(1)], []);
        _workspace.Click(new ThreadId(1));
        Assert.True(_workspace.IsReadingViewOverList);
        List<string?> changed = [];
        _workspace.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        _workspace.ShowCalendar();

        Assert.False(_workspace.IsReadingViewOverList);
        Assert.False(_workspace.CanGoBack);
        Assert.Contains(nameof(WorkspaceContext.IsCalendarShown), changed);
        Assert.Contains(nameof(WorkspaceContext.IsListReplaced), changed);
    }

    private void Show(string mode)
    {
        switch (mode)
        {
            case "outbox":
                _workspace.ShowOutbox();
                break;
            case "contacts":
                _workspace.ShowContacts();
                break;
            default:
                _workspace.ShowAssistant();
                break;
        }
    }

    private bool IsShown(string mode) => mode switch
    {
        "outbox" => _workspace.IsOutboxShown,
        "contacts" => _workspace.IsContactsShown,
        _ => _workspace.IsAssistantShown,
    };
}
