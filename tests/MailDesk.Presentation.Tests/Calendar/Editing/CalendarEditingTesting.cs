using MailDesk.Core.Calendar;
using MailDesk.Core.Compose.Recipients;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Calendar.Editing;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Tests.Calendar.Editing;

/// <summary>編輯服務的替身：載入的事件、行事曆與每個動作的結果由測試設定，要求記在清單中。</summary>
internal sealed class FakeCalendarEditing : ICalendarEditing
{
    public static readonly CalendarId Work = new(1);
    public static readonly CalendarId Family = new(2);

    public List<CalendarInfo> Calendars { get; } =
    [
        new(Work, new AccountId(1), "Work", null, false, false, CalendarOwnership.Mine),
        new(Family, new AccountId(2), "Family", null, false, false, CalendarOwnership.Mine),
    ];

    public CalendarId? DefaultCalendar { get; set; } = Family;

    public EditableCalendarEvent? Loaded { get; set; }

    public CalendarEditOutcome Outcome { get; set; } = CalendarEditOutcome.Queued;

    public Exception? Failure { get; set; }

    public List<CalendarCreateRequest> Created { get; } = [];

    public List<CalendarUpdateRequest> Updated { get; } = [];

    public List<CalendarDeleteRequest> Deleted { get; } = [];

    public Task<EditableCalendarEvent?> LoadAsync(CalendarResourceId resource, CalendarTime? occurrence, CancellationToken cancellationToken = default) =>
        Task.FromResult(Loaded);

    public Task<IReadOnlyList<CalendarInfo>> GetWritableCalendarsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<CalendarInfo>>([.. Calendars]);

    public Task<CalendarId?> GetDefaultCalendarAsync(CancellationToken cancellationToken = default) => Task.FromResult(DefaultCalendar);

    public Task<CalendarEventEditResult> CreateAsync(CalendarCreateRequest request, CancellationToken cancellationToken = default)
    {
        Created.Add(request);
        return Result();
    }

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

    private Task<CalendarEventEditResult> Result() => Failure is { } failure
        ? Task.FromException<CalendarEventEditResult>(failure)
        : Task.FromResult(new CalendarEventEditResult(Outcome, Outcome == CalendarEditOutcome.Queued ? new CalendarChangeId(7) : null, new CalendarResourceId(9)));
}

/// <summary>
/// 時區的替身：以系統的時區資料換算（台北、紐約、倫敦、加爾各答與 UTC）。不存在的牆上時間往後移一小時、重複的取較早的那一次，
/// 與時區層的規則相同；UTC 可以查到但不在清單中（別名）。
/// </summary>
internal sealed class FakeTimeZones : ICalendarTimeZones
{
    private static readonly Dictionary<string, (TimeZoneInfo Zone, string Name)> Zones = new(StringComparer.Ordinal)
    {
        ["Asia/Taipei"] = (TimeZoneInfo.CreateCustomTimeZone("Asia/Taipei", TimeSpan.FromHours(8), "Taipei", "Taipei"), "(UTC+08:00) 台北"),
        ["America/New_York"] = (TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"), "(UTC-05:00) Eastern Time (US & Canada)"),
        ["Europe/London"] = (TimeZoneInfo.FindSystemTimeZoneById("GMT Standard Time"), "(UTC+00:00) Dublin, Edinburgh, Lisbon, London"),
        ["Asia/Kolkata"] = (TimeZoneInfo.CreateCustomTimeZone("Asia/Kolkata", new TimeSpan(5, 30, 0), "Kolkata", "Kolkata"), "(UTC+05:30) Chennai, Kolkata, Mumbai, New Delhi"),
        ["UTC"] = (TimeZoneInfo.Utc, "UTC"),
    };

    public string LocalZoneId { get; set; } = "Asia/Taipei";

    public IReadOnlyList<CalendarTimeZoneInfo> GetZones(DateTimeOffset at) =>
        [.. Zones.Keys.Where(id => id != "UTC").Select(id => Find(id, at)!).OrderBy(zone => zone.Offset).ThenBy(zone => zone.Id, StringComparer.Ordinal)];

    public CalendarTimeZoneInfo? Find(string id, DateTimeOffset at) =>
        Zones.TryGetValue(id, out (TimeZoneInfo Zone, string Name) entry) ? new CalendarTimeZoneInfo(id, entry.Name, entry.Zone.GetUtcOffset(at)) : null;

    public DateTimeOffset ToInstant(DateTime wall, string zoneId)
    {
        TimeZoneInfo zone = Zone(zoneId);
        DateTime local = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local))
        {
            local = local.AddHours(1);
        }

        TimeSpan offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset);
    }

    public DateTime ToWall(DateTimeOffset instant, string zoneId) =>
        DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(instant, Zone(zoneId)).DateTime, DateTimeKind.Unspecified);

    private static TimeZoneInfo Zone(string id) =>
        Zones.TryGetValue(id, out (TimeZoneInfo Zone, string Name) entry) ? entry.Zone : throw new ArgumentException("Unknown zone.", nameof(id));
}

/// <summary>確認對話框的替身：記下顯示的對話框，依序回答 <see cref="Answers"/>（沒有時取消）。</summary>
internal sealed class FakeConfirmations : IConfirmationPresenter
{
    public List<ConfirmationDialog> Shown { get; } = [];

    public Queue<ConfirmationChoice> Answers { get; } = [];

    public Task<ConfirmationResult> ShowAsync(ConfirmationDialog dialog)
    {
        Shown.Add(dialog);
        return Task.FromResult(new ConfirmationResult(Answers.TryDequeue(out ConfirmationChoice choice) ? choice : ConfirmationChoice.Cancel, false));
    }
}

/// <summary>自動完成的替身：記下查詢的帳號，沒有建議。</summary>
internal sealed class FakeSuggestions : IRecipientSuggestions
{
    public List<IReadOnlyList<AccountId>> Queries { get; } = [];

    public Task<IReadOnlyList<RecipientSuggestion>> FindAsync(IReadOnlyList<AccountId> accounts, string query, int limit, CancellationToken cancellationToken = default)
    {
        Queries.Add(accounts);
        return Task.FromResult<IReadOnlyList<RecipientSuggestion>>([]);
    }
}

/// <summary>固定的現在：2026-12-24（星期四）15:12，台北。</summary>
internal sealed class FixedNow(DateTimeOffset now) : TimeProvider
{
    public static readonly DateTimeOffset Default = new(2026, 12, 24, 15, 12, 0, TimeSpan.FromHours(8));

    public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
}

/// <summary>建立編輯器與它的替身。</summary>
internal sealed class EditorFixture
{
    public EditorFixture(DateTimeOffset? now = null)
    {
        Services = new CalendarEditorServices(Editing, Zones, Suggestions, new ConfirmationService(Confirmations), new FixedNow(now ?? FixedNow.Default))
        {
            ShowNotice = Notices.Add,
            ReportFailure = Failures.Add,
            ProposeNewTime = target =>
            {
                Proposals.Add(target);
                return Task.CompletedTask;
            },
        };
        Factory = new CalendarEventEditorFactory(Services);
    }

    public FakeCalendarEditing Editing { get; } = new();

    public FakeTimeZones Zones { get; } = new();

    public FakeSuggestions Suggestions { get; } = new();

    public FakeConfirmations Confirmations { get; } = new();

    public List<string> Notices { get; } = [];

    public List<Exception> Failures { get; } = [];

    public List<EditableCalendarEvent> Proposals { get; } = [];

    public CalendarEditorServices Services { get; }

    public CalendarEventEditorFactory Factory { get; }

    public static DateTimeOffset Taipei(int year, int month, int day, int hour, int minute = 0) => new(year, month, day, hour, minute, 0, TimeSpan.FromHours(8));

    /// <summary>一個計時的事件：2026-12-22 10:00–11:00（台北）、有一位來賓與一個提醒。</summary>
    public static CalendarEventFields Meeting(Func<CalendarEventFields, CalendarEventFields>? change = null)
    {
        var fields = new CalendarEventFields
        {
            Summary = "Design review",
            Location = "Room 3",
            Description = "Agenda\nNumbers",
            Start = CalendarTime.At(Taipei(2026, 12, 22, 10)),
            End = CalendarTime.At(Taipei(2026, 12, 22, 11)),
            TimeZone = "Asia/Taipei",
            Guests = [new CalendarAttendee(new InvitePerson("Alice Chen", "alice@example.com"), CalendarAttendeeRole.Required, InviteParticipation.Accepted)],
            Alarms = [new CalendarAlarm(TimeSpan.FromMinutes(-10))],
        };
        return change is null ? fields : change(fields);
    }

    /// <summary>可以編輯的事件；預設是我主辦、不重複。</summary>
    public static EditableCalendarEvent Event(CalendarEventFields fields, Func<EditableCalendarEvent, EditableCalendarEvent>? change = null)
    {
        var target = new EditableCalendarEvent
        {
            Resource = new CalendarResourceId(5),
            Calendar = FakeCalendarEditing.Work,
            Uid = "event-1@example.com",
            Role = CalendarEventRole.Organizer,
            Fields = fields,
            RecurrenceEditable = true,
            AlarmsEditable = true,
            CanSplit = true,
            CanMoveSeriesDates = true,
        };
        return change is null ? target : change(target);
    }

    /// <summary>重複事件的某一次（不是第一次）。</summary>
    public static EditableCalendarEvent Occurrence(CalendarEventFields fields, Func<EditableCalendarEvent, EditableCalendarEvent>? change = null) =>
        Event(fields, target => (change ?? (value => value))(target with
        {
            Occurrence = fields.Start,
            IsRecurring = true,
        }));

    public async Task<CalendarEventEditorViewModel> OpenAsync(EditableCalendarEvent target)
    {
        Editing.Loaded = target;
        return await Factory.OpenAsync(target.Resource, target.Occurrence, TestContext.Current.CancellationToken)
            ?? throw new InvalidOperationException("The editor did not open.");
    }

    public Task<CalendarEventEditorViewModel> CreateAsync(CalendarTime? start = null, CalendarTime? end = null) =>
        Factory.CreateAsync(start, end, TestContext.Current.CancellationToken);
}
