using MailDesk.Core.Calendar;
using MailDesk.Presentation.Calendar;

namespace MailDesk.Presentation.Tests.Calendar;

/// <summary>
/// 詳情中來賓的「提議新時間」：只有來賓而且有提議的入口時顯示，按下時讀出事件（看到的值）交給入口；主辦人與唯讀沒有這個動作。
/// </summary>
public sealed class CalendarDetailsProposalTests : IDisposable
{
    private readonly ProposalEditing _editing = new();
    private readonly List<EditableCalendarEvent> _proposed = [];
    private readonly CalendarHarness _harness;

    public CalendarDetailsProposalTests()
    {
        _harness = new CalendarHarness(configure: services => services with
        {
            Editing = _editing,
            ProposeNewTime = target =>
            {
                _proposed.Add(target);
                return Task.CompletedTask;
            },
        });
    }

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task A_guest_sees_propose_new_time_and_it_hands_the_seen_event_to_the_proposal()
    {
        CalendarEventItemViewModel item = await OpenAsync();
        _editing.Event = Event(item, CalendarEventRole.Guest);

        _harness.Calendar.Activate(item);
        await _harness.SettleAsync();

        CalendarDetailsViewModel details = _harness.Calendar.Details!;
        Assert.True(details.CanProposeNewTime);
        Assert.True(details.HasActions);
        Assert.Equal("提議新時間", details.ProposeLabel);
        await _harness.Calendar.ProposeSelectedCommand.ExecuteAsync(null);
        Assert.Same(_editing.Event, Assert.Single(_proposed));
    }

    [Theory]
    [InlineData(CalendarEventRole.Organizer)]
    [InlineData(CalendarEventRole.ReadOnly)]
    public async Task Organizers_and_read_only_events_have_no_proposal(CalendarEventRole role)
    {
        CalendarEventItemViewModel item = await OpenAsync();
        _editing.Event = Event(item, role);

        _harness.Calendar.Activate(item);
        await _harness.SettleAsync();
        await _harness.Calendar.ProposeSelectedCommand.ExecuteAsync(null);

        Assert.False(_harness.Calendar.Details!.CanProposeNewTime);
        Assert.Empty(_proposed);
    }

    private async Task<CalendarEventItemViewModel> OpenAsync()
    {
        CalendarOccurrence occurrence = CalendarData.Timed(CalendarData.Work, "Design review", new DateTime(2026, 12, 22, 10, 0, 0), new DateTime(2026, 12, 22, 11, 0, 0));
        _harness.Occurrences.Data.Add(occurrence);
        await _harness.OpenAsync();
        _harness.Calendar.GoToDate(new DateOnly(2026, 12, 22));
        await _harness.SettleAsync();
        CalendarEventItemViewModel item = _harness.Item(occurrence.Summary);
        _harness.Calendar.Select(item);
        return item;
    }

    private static EditableCalendarEvent Event(CalendarEventItemViewModel item, CalendarEventRole role) => new()
    {
        Resource = item.Occurrence.Resource,
        Calendar = item.Occurrence.Calendar,
        Uid = item.Occurrence.Uid,
        Role = role,
        Fields = new CalendarEventFields { Summary = item.Title, Start = item.Occurrence.Start, End = item.Occurrence.End },
    };

    /// <summary>只能讀出事件的編輯服務：讀出測試放入的事件。</summary>
    private sealed class ProposalEditing : ICalendarEditing
    {
        public EditableCalendarEvent? Event { get; set; }

        public Task<EditableCalendarEvent?> LoadAsync(CalendarResourceId resource, CalendarTime? occurrence, CancellationToken cancellationToken = default) =>
            Task.FromResult(Event);

        public Task<IReadOnlyList<CalendarInfo>> GetWritableCalendarsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CalendarInfo>>([]);

        public Task<CalendarId?> GetDefaultCalendarAsync(CancellationToken cancellationToken = default) => Task.FromResult<CalendarId?>(null);

        public Task<CalendarEventEditResult> CreateAsync(CalendarCreateRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<CalendarEventEditResult> UpdateAsync(CalendarUpdateRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<CalendarEventEditResult> DeleteAsync(CalendarDeleteRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task OverwriteAsync(CalendarChangeId change, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
