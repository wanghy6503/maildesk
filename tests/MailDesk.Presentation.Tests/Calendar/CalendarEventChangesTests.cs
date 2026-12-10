using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Presentation.Calendar;
using MailDesk.Presentation.Calendar.Editing;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Calendar.Editing;

namespace MailDesk.Presentation.Tests.Calendar;

/// <summary>
/// 行事曆檢視中的移動、刪除與復原：只有主辦人能移動、重複的事件詢問範圍、看到的值與改成的值、結果不是排入時說明原因、
/// 帶「復原」的短暫通知，以及詳情中依角色的動作。編輯與復原的服務是替身（本機是台北）。
/// </summary>
public sealed class CalendarEventChangesTests : IDisposable
{
    private static readonly TimeSpan Taipei = TimeSpan.FromHours(8);

    private readonly ChangeEditing _editing = new();
    private readonly FakeUndo _undo = new();
    private readonly FakeConfirmations _confirmations = new();
    private readonly List<Toast> _toasts = [];
    private readonly ToastService _toastService = new(TimeProvider.System, new Feedback.RecordingAnnouncer());
    private readonly CalendarHarness _harness;

    public CalendarEventChangesTests()
    {
        _harness = new CalendarHarness(configure: services => services with
        {
            Editing = _editing,
            TimeZones = new FakeTimeZones(),
            Undo = _undo,
            Confirmations = new ConfirmationService(_confirmations),
            ShowToast = toast =>
            {
                _toasts.Add(toast);
                _toastService.Show(toast);
            },
        });
    }

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task Moving_an_event_i_organize_sends_the_seen_and_changed_times_and_offers_undo()
    {
        CalendarEventItemViewModel item = await OpenWithAsync(Meeting("Design review", 10));
        _editing.Load(item, Organizer(item));

        bool moved = await _harness.Calendar.MoveAsync(item, Times(new DateTimeOffset(2026, 12, 22, 14, 0, 0, Taipei), TimeSpan.FromHours(1)));

        Assert.True(moved);
        CalendarUpdateRequest request = Assert.Single(_editing.Updated);
        Assert.Equal(CalendarEditScope.AllOccurrences, request.Scope);
        Assert.Equal(item.Occurrence.Start, request.Seen.Start);
        Assert.Equal(new DateTimeOffset(2026, 12, 22, 14, 0, 0, Taipei), request.Changed.Start.Instant);
        Assert.Equal(new DateTimeOffset(2026, 12, 22, 15, 0, 0, Taipei), request.Changed.End.Instant);
        Assert.Equal(request.Seen with { Start = request.Changed.Start, End = request.Changed.End }, request.Changed);
        Toast toast = Assert.Single(_toasts);
        Assert.Equal("已移動「Design review」", toast.Message);
        Assert.Equal("復原", toast.Action!.Label);

        await _toastService.InvokeActionAsync();

        Assert.Equal([ChangeEditing.UndoEntry], _undo.Undone);
        Assert.Contains("已復原", _harness.Notices);
    }

    [Fact]
    public async Task A_recurring_event_asks_for_the_scope_and_cancelling_leaves_it_in_place()
    {
        CalendarEventItemViewModel item = await OpenWithAsync(Meeting("Stand-up", 9));
        _editing.Load(item, Organizer(item) with { IsRecurring = true, Occurrence = item.Occurrence.Start, CanSplit = true });
        CalendarMoveTimes later = Times(new DateTimeOffset(2026, 12, 22, 9, 30, 0, Taipei), TimeSpan.FromHours(1));

        Task<bool> cancelled = _harness.Calendar.MoveAsync(item, later);
        await WaitUntilAsync(() => _harness.Calendar.ScopePrompt.IsOpen);
        Assert.Equal(
            [CalendarEditScope.ThisOccurrence, CalendarEditScope.ThisAndFollowing, CalendarEditScope.AllOccurrences],
            _harness.Calendar.ScopePrompt.Options.Select(option => option.Scope));
        Assert.Equal("移動", _harness.Calendar.ScopePrompt.ConfirmText);
        _harness.Calendar.ScopePrompt.Cancel();

        Assert.False(await cancelled);
        Assert.Empty(_editing.Updated);

        Task<bool> chosen = _harness.Calendar.MoveAsync(item, later);
        await WaitUntilAsync(() => _harness.Calendar.ScopePrompt.IsOpen);
        _harness.Calendar.ScopePrompt.Choose(CalendarEditScope.ThisOccurrence);

        Assert.True(await chosen);
        CalendarUpdateRequest request = Assert.Single(_editing.Updated);
        Assert.Equal(CalendarEditScope.ThisOccurrence, request.Scope);
        Assert.Equal(item.Occurrence.Start, request.Occurrence);
    }

    [Fact]
    public async Task A_rule_that_cannot_move_to_other_dates_offers_only_this_occurrence_when_the_date_changes()
    {
        CalendarEventItemViewModel item = await OpenWithAsync(Meeting("Monthly review", 9));
        _editing.Load(item, Organizer(item) with { IsRecurring = true, Occurrence = item.Occurrence.Start, CanSplit = true, CanMoveSeriesDates = false });

        Task<bool> moving = _harness.Calendar.MoveSelectedAsync(CalendarKeyMove.NextDay);
        await WaitUntilAsync(() => _harness.Calendar.ScopePrompt.IsOpen);

        Assert.Equal([CalendarEditScope.ThisOccurrence], _harness.Calendar.ScopePrompt.Options.Select(option => option.Scope));
        Assert.NotNull(_harness.Calendar.ScopePrompt.Reason);
        _harness.Calendar.ScopePrompt.Confirm();
        Assert.True(await moving);
    }

    [Theory]
    [InlineData(CalendarKeyMove.Later)]
    [InlineData(CalendarKeyMove.EndLater)]
    public async Task A_series_rescheduled_from_one_occurrence_on_offers_only_this_occurrence_for_any_move(CalendarKeyMove move)
    {
        CalendarEventItemViewModel item = await OpenWithAsync(Meeting("Stand-up", 9));
        _editing.Load(item, Organizer(item) with { IsRecurring = true, Occurrence = item.Occurrence.Start, CanSplit = true, SeriesTimesLocked = true });

        Task<bool> moving = _harness.Calendar.MoveSelectedAsync(move);
        await WaitUntilAsync(() => _harness.Calendar.ScopePrompt.IsOpen);

        Assert.Equal([CalendarEditScope.ThisOccurrence], _harness.Calendar.ScopePrompt.Options.Select(option => option.Scope));
        Assert.Equal(CalendarEditingStrings.Get("Scope.TimesLocked"), _harness.Calendar.ScopePrompt.Reason);
        _harness.Calendar.ScopePrompt.Confirm();
        Assert.True(await moving);
        Assert.Equal(CalendarEditScope.ThisOccurrence, Assert.Single(_editing.Updated).Scope);
    }

    [Theory]
    [InlineData(CalendarKeyMove.Later)]
    [InlineData(CalendarKeyMove.EndLater)]
    public async Task The_occurrence_where_such_a_reschedule_starts_cannot_be_moved_here_and_the_reason_is_explained(CalendarKeyMove move)
    {
        CalendarEventItemViewModel item = await OpenWithAsync(Meeting("Stand-up", 9));
        _editing.Load(item, Organizer(item) with
        {
            IsRecurring = true,
            Occurrence = item.Occurrence.Start,
            IsException = true,
            CanSplit = true,
            SeriesTimesLocked = true,
            ThisOccurrenceLocked = true,
        });

        Assert.False(await _harness.Calendar.MoveSelectedAsync(move));

        Assert.False(_harness.Calendar.ScopePrompt.IsOpen);
        Assert.Equal(CalendarEditingStrings.Get("Scope.RangeStartNoOption"), _harness.Notices[^1]);
        Assert.Empty(_editing.Updated);
    }

    [Fact]
    public async Task Deleting_the_occurrence_where_such_a_reschedule_starts_does_not_offer_this_occurrence_only()
    {
        CalendarEventItemViewModel item = await OpenWithAsync(Meeting("Stand-up", 9));
        _editing.Load(item, Organizer(item) with
        {
            IsRecurring = true,
            Occurrence = item.Occurrence.Start,
            IsException = true,
            CanSplit = true,
            SeriesTimesLocked = true,
            ThisOccurrenceLocked = true,
        });

        Task<bool> deleting = _harness.Calendar.DeleteAsync();
        await WaitUntilAsync(() => _harness.Calendar.ScopePrompt.IsOpen);

        Assert.Equal(
            [CalendarEditScope.ThisAndFollowing, CalendarEditScope.AllOccurrences],
            _harness.Calendar.ScopePrompt.Options.Select(option => option.Scope));
        Assert.Equal(CalendarEditingStrings.Get("Scope.RangeStartDelete"), _harness.Calendar.ScopePrompt.Reason);
        _harness.Calendar.ScopePrompt.Choose(CalendarEditScope.ThisAndFollowing);
        Assert.True(await deleting);
        Assert.Equal(CalendarEditScope.ThisAndFollowing, Assert.Single(_editing.Deleted).Scope);
    }

    [Fact]
    public async Task Only_the_part_holding_the_start_or_the_end_of_an_event_past_midnight_resizes_that_end()
    {
        CalendarEventItemViewModel train = await OpenWithAsync(
            CalendarData.Timed(CalendarData.Work, "Night train", new DateTime(2026, 12, 22, 22, 0, 0), new DateTime(2026, 12, 23, 3, 0, 0)));
        DateOnly first = new(2026, 12, 22);
        DateOnly second = first.AddDays(1);

        Assert.Equal(CalendarDragKind.ResizeStart, CalendarMoves.EdgeKind(train, first, topEdge: true, bottomEdge: false));
        Assert.Equal(CalendarDragKind.Move, CalendarMoves.EdgeKind(train, first, topEdge: false, bottomEdge: true));
        Assert.Equal(CalendarDragKind.Move, CalendarMoves.EdgeKind(train, second, topEdge: true, bottomEdge: false));
        Assert.Equal(CalendarDragKind.ResizeEnd, CalendarMoves.EdgeKind(train, second, topEdge: false, bottomEdge: true));
        Assert.Equal(CalendarDragKind.Move, CalendarMoves.EdgeKind(train, second, topEdge: false, bottomEdge: false));
    }

    [Fact]
    public async Task A_drag_does_not_start_while_the_editor_is_open_and_the_reason_is_explained()
    {
        using var harness = new CalendarHarness(editor: new EditorFixture().Factory);
        harness.Occurrences.Data.Add(Meeting("Design review", 10));
        await harness.OpenAsync();
        Assert.True(harness.Calendar.TryBeginDrag());

        Assert.True(await harness.Calendar.NewEventAsync());

        Assert.False(harness.Calendar.TryBeginDrag());
        Assert.Equal(CalendarStrings.Get("Unavailable.EditorOpen"), harness.Notices[^1]);
        Assert.True(harness.Calendar.IsEditorOpen);
    }

    [Fact]
    public async Task Guests_and_read_only_events_are_not_moved_and_the_reason_is_explained()
    {
        CalendarEventItemViewModel item = await OpenWithAsync(Meeting("Board meeting", 9));
        _editing.Load(item, Organizer(item) with { Role = CalendarEventRole.Guest });

        Assert.False(await _harness.Calendar.MoveSelectedAsync(CalendarKeyMove.Later));
        Assert.Equal("你是這個事件的來賓，不能移動它。要改時間時請提議新時間。", _harness.Notices[^1]);

        _editing.Load(item, Organizer(item) with { Role = CalendarEventRole.ReadOnly });
        Assert.False(await _harness.Calendar.MoveSelectedAsync(CalendarKeyMove.Later));
        Assert.Equal("這個事件是唯讀的，不能修改或刪除。", _harness.Notices[^1]);
        Assert.Empty(_editing.Updated);
    }

    [Fact]
    public async Task A_move_that_is_not_queued_explains_why_and_the_event_stays_put()
    {
        CalendarEventItemViewModel item = await OpenWithAsync(Meeting("Design review", 10));
        _editing.Load(item, Organizer(item));
        _editing.Outcome = CalendarEditOutcome.EventNotFound;

        Assert.False(await _harness.Calendar.MoveSelectedAsync(CalendarKeyMove.Later));

        Assert.Equal("沒有移動：這個事件已在其他地方被修改或刪除。", _harness.Notices[^1]);
        Assert.Empty(_toasts);
    }

    [Fact]
    public async Task The_keyboard_moves_the_selected_event_and_explains_what_it_cannot_do()
    {
        CalendarEventItemViewModel item = await OpenWithAsync(Meeting("Design review", 10));
        _editing.Load(item, Organizer(item));

        int focusRequests = 0;
        _harness.Calendar.SelectionFocusRequested += (_, _) => focusRequests++;

        Assert.True(await _harness.Calendar.MoveSelectedAsync(CalendarKeyMove.Later));
        Assert.Equal(new DateTimeOffset(2026, 12, 22, 10, 15, 0, Taipei), _editing.Updated[^1].Changed.Start.Instant);
        Assert.Equal(1, focusRequests);

        _harness.Occurrences.Data.Add(CalendarData.AllDay(CalendarData.Work, "Holiday", new DateOnly(2026, 12, 23)));
        await _harness.Calendar.CurrentChange;
        _harness.Occurrences.RaiseChanged();
        await _harness.SettleAsync();
        _harness.Calendar.Select(_harness.Item("Holiday"));

        Assert.False(await _harness.Calendar.MoveSelectedAsync(CalendarKeyMove.Earlier));
        Assert.Equal("全天的事件以天移動，請用 Alt 加左右方向鍵。", _harness.Notices[^1]);
    }

    [Fact]
    public async Task Deleting_asks_for_confirmation_and_guests_remove_the_whole_event()
    {
        CalendarEventItemViewModel item = await OpenWithAsync(Meeting("Design review", 10));
        _editing.Load(item, Organizer(item));

        _confirmations.Answers.Enqueue(ConfirmationChoice.Cancel);
        Assert.False(await _harness.Calendar.DeleteAsync());
        _confirmations.Answers.Enqueue(ConfirmationChoice.Primary);
        Assert.True(await _harness.Calendar.DeleteAsync());

        Assert.Equal(["刪除事件？", "刪除事件？"], _confirmations.Shown.Select(dialog => dialog.Title));
        CalendarDeleteRequest request = Assert.Single(_editing.Deleted);
        Assert.Equal(CalendarEditScope.AllOccurrences, request.Scope);
        Assert.Equal("已刪除「Design review」", _toasts[^1].Message);

        _editing.Load(item, Organizer(item) with { Role = CalendarEventRole.Guest, IsRecurring = true, Occurrence = item.Occurrence.Start });
        _confirmations.Answers.Enqueue(ConfirmationChoice.Primary);
        Assert.True(await _harness.Calendar.DeleteAsync(item));
        Assert.Equal("從我的行事曆移除？", _confirmations.Shown[^1].Title);
        Assert.Equal(CalendarEditScope.AllOccurrences, _editing.Deleted[^1].Scope);
        Assert.Equal("已從你的行事曆移除「Design review」", _toasts[^1].Message);
    }

    [Fact]
    public async Task Deleting_a_recurring_event_asks_for_the_scope_as_a_destructive_choice()
    {
        CalendarEventItemViewModel item = await OpenWithAsync(Meeting("Stand-up", 9));
        _editing.Load(item, Organizer(item) with { IsRecurring = true, Occurrence = item.Occurrence.Start, IsFirstOccurrence = true });

        Task<bool> deleting = _harness.Calendar.DeleteAsync();
        await WaitUntilAsync(() => _harness.Calendar.ScopePrompt.IsOpen);

        Assert.True(_harness.Calendar.ScopePrompt.IsDestructive);
        Assert.Equal([CalendarEditScope.ThisOccurrence, CalendarEditScope.AllOccurrences], _harness.Calendar.ScopePrompt.Options.Select(option => option.Scope));
        Assert.Equal("來賓會收到取消。", _harness.Calendar.ScopePrompt.Message);
        _harness.Calendar.ScopePrompt.Choose(CalendarEditScope.ThisOccurrence);

        Assert.True(await deleting);
        Assert.Equal(CalendarEditScope.ThisOccurrence, Assert.Single(_editing.Deleted).Scope);
        Assert.Empty(_confirmations.Shown);
    }

    [Fact]
    public async Task Undo_and_redo_report_the_result_and_what_is_available()
    {
        await OpenWithAsync(Meeting("Design review", 10));

        Assert.Equal("沒有可以復原的行事曆動作", _harness.Calendar.UnavailableReason(CalendarEventAction.Undo));
        await _harness.Calendar.UndoAsync();
        Assert.Equal("沒有可以復原的行事曆動作", _harness.Notices[^1]);

        _undo.CanUndo = true;
        _undo.CanRedo = true;
        Assert.Null(_harness.Calendar.UnavailableReason(CalendarEventAction.Undo));
        await _harness.Calendar.UndoAsync();
        Assert.Equal("已復原", _harness.Notices[^1]);
        await _harness.Calendar.RedoAsync();
        Assert.Equal("已重做", _harness.Notices[^1]);
        Assert.Equal([(long?)null], _undo.Undone);
        Assert.Equal(1, _undo.Redone);
    }

    [Fact]
    public async Task The_commands_need_a_selection_and_the_editing_services()
    {
        await OpenWithAsync(Meeting("Design review", 10));
        _harness.Calendar.Select(null);

        Assert.Equal("請先選取事件", _harness.Calendar.UnavailableReason(CalendarEventAction.Move));
        Assert.Equal("請先選取事件", _harness.Calendar.UnavailableReason(CalendarEventAction.Delete));
        Assert.Equal("行事曆目前只能檢視", _harness.Calendar.UnavailableReason(CalendarEventAction.New));

        using var viewOnly = new CalendarHarness();
        Assert.False(viewOnly.Calendar.CanMoveEvents);
        Assert.Equal("行事曆目前只能檢視", viewOnly.Calendar.UnavailableReason(CalendarEventAction.Move));
        Assert.Equal("行事曆目前只能檢視", viewOnly.Calendar.UnavailableReason(CalendarEventAction.New));
    }

    [Fact]
    public async Task Roles_are_read_once_and_shared_or_read_only_calendars_need_no_read()
    {
        _harness.Occurrences.Data.Add(CalendarData.Timed(CalendarData.Team, "Shared", new DateTime(2026, 12, 22, 13, 0, 0), new DateTime(2026, 12, 22, 14, 0, 0)));
        CalendarEventItemViewModel mine = await OpenWithAsync(Meeting("Design review", 10));
        CalendarEventItemViewModel shared = _harness.Item("Shared");
        _editing.Load(mine, Organizer(mine));

        Assert.Equal(CalendarEventRole.ReadOnly, await _harness.Calendar.GetRoleAsync(shared));
        Assert.Equal(CalendarEventRole.Organizer, await _harness.Calendar.GetRoleAsync(mine));
        Assert.Equal(CalendarEventRole.Organizer, await _harness.Calendar.GetRoleAsync(mine));
        Assert.Equal(CalendarEventRole.Organizer, _harness.Calendar.KnownRole(mine));
        Assert.Equal(1, _editing.Loads);
    }

    [Fact]
    public async Task The_details_show_edit_and_delete_for_the_organizer_and_the_guest_wording_for_guests()
    {
        CalendarEventItemViewModel item = await OpenWithAsync(Meeting("Design review", 10));
        _editing.Load(item, Organizer(item) with { Role = CalendarEventRole.Guest });

        _harness.Calendar.Activate(item);
        await _harness.SettleAsync();

        CalendarDetailsViewModel details = _harness.Calendar.Details!;
        Assert.True(details.CanDelete);
        Assert.Equal("從我的行事曆移除", details.DeleteLabel);
        Assert.False(details.CanEdit, "Without an editor factory the editor cannot open.");

        _editing.Load(item, Organizer(item));
        _harness.Occurrences.RaiseChanged();
        await _harness.SettleAsync();
        _harness.Calendar.CloseDetails();
        _harness.Calendar.Activate(item);
        await _harness.SettleAsync();
        Assert.Equal("刪除", _harness.Calendar.Details!.DeleteLabel);
    }

    private async Task<CalendarEventItemViewModel> OpenWithAsync(CalendarOccurrence occurrence)
    {
        _harness.Occurrences.Data.Add(occurrence);
        await _harness.OpenAsync();
        _harness.Calendar.GoToDate(new DateOnly(2026, 12, 22));
        await _harness.SettleAsync();
        CalendarEventItemViewModel item = _harness.Item(occurrence.Summary);
        _harness.Calendar.Select(item);
        return item;
    }

    private static CalendarOccurrence Meeting(string title, int hour) =>
        CalendarData.Timed(CalendarData.Work, title, new DateTime(2026, 12, 22, hour, 0, 0), new DateTime(2026, 12, 22, hour + 1, 0, 0));

    private static EditableCalendarEvent Organizer(CalendarEventItemViewModel item) => new()
    {
        Resource = item.Occurrence.Resource,
        Calendar = item.Occurrence.Calendar,
        Uid = item.Occurrence.Uid,
        Role = CalendarEventRole.Organizer,
        CanSplit = true,
        CanMoveSeriesDates = true,
        Fields = new CalendarEventFields
        {
            Summary = item.Title,
            Location = "Room 3",
            Start = item.Occurrence.Start,
            End = item.Occurrence.End,
            TimeZone = "Asia/Taipei",
            Guests = [new CalendarAttendee(new InvitePerson("Alice Chen", "alice@example.com"), CalendarAttendeeRole.Required, InviteParticipation.Accepted)],
        },
    };

    private static CalendarMoveTimes Times(DateTimeOffset start, TimeSpan length) => new(CalendarTime.At(start), CalendarTime.At(start + length));

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (int attempt = 0; attempt < 200 && !condition(); attempt++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.True(condition(), "The condition was not reached.");
    }

    /// <summary>編輯服務的替身：每個資源載入預先放入的事件，排入的結果帶有復原堆疊的項目。</summary>
    private sealed class ChangeEditing : ICalendarEditing
    {
        public const long UndoEntry = 42;

        private readonly Dictionary<CalendarResourceId, EditableCalendarEvent> _events = [];

        public CalendarEditOutcome Outcome { get; set; } = CalendarEditOutcome.Queued;

        public int Loads { get; private set; }

        public List<CalendarUpdateRequest> Updated { get; } = [];

        public List<CalendarDeleteRequest> Deleted { get; } = [];

        public void Load(CalendarEventItemViewModel item, EditableCalendarEvent target) => _events[item.Occurrence.Resource] = target;

        public Task<EditableCalendarEvent?> LoadAsync(CalendarResourceId resource, CalendarTime? occurrence, CancellationToken cancellationToken = default)
        {
            Loads++;
            return Task.FromResult(_events.GetValueOrDefault(resource));
        }

        public Task<IReadOnlyList<CalendarInfo>> GetWritableCalendarsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CalendarInfo>>([CalendarData.WorkCalendar]);

        public Task<CalendarId?> GetDefaultCalendarAsync(CancellationToken cancellationToken = default) => Task.FromResult<CalendarId?>(CalendarData.Work);

        public Task<CalendarEventEditResult> CreateAsync(CalendarCreateRequest request, CancellationToken cancellationToken = default) => Result();

        public Task<CalendarEventEditResult> UpdateAsync(CalendarUpdateRequest request, CancellationToken cancellationToken = default)
        {
            Updated.Add(request);
            return Result();
        }

        public Task<CalendarEventEditResult> DeleteAsync(CalendarDeleteRequest request, CancellationToken cancellationToken = default)
        {
            Deleted.Add(request);
            return Result();
        }

        public Task OverwriteAsync(CalendarChangeId change, CancellationToken cancellationToken = default) => Task.CompletedTask;

        private Task<CalendarEventEditResult> Result() => Task.FromResult(new CalendarEventEditResult(Outcome)
        {
            UndoEntry = Outcome == CalendarEditOutcome.Queued ? UndoEntry : null,
        });
    }
}

/// <summary>復原堆疊的替身：可以復原與重做的狀態由測試設定，呼叫記在清單中，結果一律是排入。</summary>
internal sealed class FakeUndo : ICalendarUndo
{
    public bool CanUndo { get; set; }

    public bool CanRedo { get; set; }

    public List<long?> Undone { get; } = [];

    public int Redone { get; private set; }

    public event EventHandler? Changed;

    public Task<CalendarEventEditResult?> UndoAsync(long? entry = null, CancellationToken cancellationToken = default)
    {
        if (entry is null && !CanUndo)
        {
            return Task.FromResult<CalendarEventEditResult?>(null);
        }

        Undone.Add(entry);
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.FromResult<CalendarEventEditResult?>(new CalendarEventEditResult(CalendarEditOutcome.Queued));
    }

    public Task<CalendarEventEditResult?> RedoAsync(CancellationToken cancellationToken = default)
    {
        if (!CanRedo)
        {
            return Task.FromResult<CalendarEventEditResult?>(null);
        }

        Redone++;
        return Task.FromResult<CalendarEventEditResult?>(new CalendarEventEditResult(CalendarEditOutcome.Queued));
    }
}
