using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Calendar;
using MailDesk.Presentation.Calendar.Editing;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Calendar;

/// <summary>記憶體中的發生：依視窗（半開區間）與隱藏的行事曆篩選；每次查詢的視窗記在 <see cref="Windows"/>，可以讓查詢停住。</summary>
internal sealed class FakeOccurrenceQuery(FakeCalendarDirectory directory) : ICalendarOccurrenceQuery
{
    private TaskCompletionSource? _gate;

    public List<CalendarOccurrence> Data { get; } = [];

    public List<CalendarWindow> Windows { get; } = [];

    public event EventHandler? Changed;

    /// <summary>之後的查詢停住，直到 <see cref="Release"/>。</summary>
    public void Hold() => _gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Release()
    {
        TaskCompletionSource? gate = _gate;
        _gate = null;
        gate?.SetResult();
    }

    public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    public async Task<IReadOnlyList<CalendarOccurrence>> GetOccurrencesAsync(CalendarWindow window, CalendarOccurrenceFilter filter, CancellationToken cancellationToken = default)
    {
        lock (Windows)
        {
            Windows.Add(window);
        }

        if (_gate is { } gate)
        {
            await gate.Task.WaitAsync(cancellationToken);
        }

        HashSet<CalendarId> hidden = [.. directory.Calendars.Where(calendar => calendar.IsHidden).Select(calendar => calendar.Id)];
        return [.. Data
            .Where(occurrence => window.Overlaps(occurrence.StartsAt, occurrence.EndsAt) && (filter.IncludeHidden || !hidden.Contains(occurrence.Calendar)))
            .OrderBy(occurrence => occurrence.StartsAt)
            .ThenBy(occurrence => occurrence.EndsAt)];
    }

    public Task<IReadOnlyList<CalendarOccurrence>> FindConflictsAsync(CalendarWindow slot, CalendarConflictCriteria criteria, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<CalendarOccurrence>>([]);
}

/// <summary>記憶體中的行事曆清單與本機的顯示設定；寫入記在 <see cref="Calls"/> 之後引發改變的通知。</summary>
internal sealed class FakeCalendarDirectory : ICalendarDirectory, ICalendarDisplaySettings
{
    public List<CalendarInfo> Calendars { get; } = [];

    public List<string> Calls { get; } = [];

    public event EventHandler? Changed;

    public Task<IReadOnlyList<CalendarInfo>> GetCalendarsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<CalendarInfo>>([.. Calendars]);

    public Task SetColorAsync(CalendarId calendar, string? color, CancellationToken cancellationToken = default)
    {
        Calls.Add($"color {calendar.Value} {color ?? "server"}");
        Replace(calendar, info => info with { Color = color });
        return Task.CompletedTask;
    }

    public Task SetHiddenAsync(CalendarId calendar, bool hidden, CancellationToken cancellationToken = default)
    {
        Calls.Add($"hidden {calendar.Value} {hidden}");
        Replace(calendar, info => info with { IsHidden = hidden });
        return Task.CompletedTask;
    }

    private void Replace(CalendarId calendar, Func<CalendarInfo, CalendarInfo> change)
    {
        int index = Calendars.FindIndex(info => info.Id == calendar);
        Calendars[index] = change(Calendars[index]);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>行事曆同步的替身：開啟的帳號、狀態與呼叫的紀錄。</summary>
internal sealed class FakeCalendarSync : ICalendarSync
{
    public HashSet<AccountId> Enabled { get; } = [];

    public List<CalendarSyncStatus> Statuses { get; } = [];

    public int ViewOpenedCalls { get; private set; }

    public int SyncNowCalls { get; private set; }

    public event EventHandler? StatusChanged;

    public void RaiseStatusChanged() => StatusChanged?.Invoke(this, EventArgs.Empty);

    public Task<bool> IsEnabledAsync(AccountId account, CancellationToken cancellationToken = default) => Task.FromResult(Enabled.Contains(account));

    public Task<CalendarEnableResult> EnableAsync(AccountId account, Uri? userUrl, string? confirmedHost, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<CalendarDisableImpact> GetDisableImpactAsync(AccountId account, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task DisableAsync(AccountId account, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public void SyncNow(AccountId? account = null) => SyncNowCalls++;

    public void ViewOpened() => ViewOpenedCalls++;

    public void CalendarMailArrived(AccountId account)
    {
    }

    public void ConnectivityRestored()
    {
    }

    public IReadOnlyList<CalendarSyncStatus> GetStatuses() => [.. Statuses];
}

/// <summary>詳情的替身：依 <c>UID</c> 傳回預先放入的詳情。</summary>
internal sealed class FakeDetailsSource : ICalendarEventDetailsSource
{
    public Dictionary<string, CalendarEventDetails> ByUid { get; } = new(StringComparer.Ordinal);

    public Task<CalendarEventDetails?> GetAsync(CalendarOccurrence occurrence, CancellationToken cancellationToken = default) =>
        Task.FromResult(ByUid.GetValueOrDefault(occurrence.Uid));
}

/// <summary>測試資料：台北時區、兩個帳號的三個行事曆，事件以本機的牆上時間建立。</summary>
internal static class CalendarData
{
    public static readonly CalendarId Work = new(1);
    public static readonly CalendarId Team = new(2);
    public static readonly CalendarId Family = new(3);

    public static CalendarInfo WorkCalendar => new(Work, Mail.Work, "工作", "#C02A5B", false, false, CalendarOwnership.Mine);

    public static CalendarInfo TeamCalendar => new(Team, Mail.Work, "團隊", null, false, true, CalendarOwnership.Others);

    public static CalendarInfo FamilyCalendar => new(Family, Mail.Personal, "家庭", null, false, false, CalendarOwnership.Mine);

    private static int _uid;

    /// <summary>計時的事件：本機（台北）的牆上時間。</summary>
    public static CalendarOccurrence Timed(CalendarId calendar, string summary, DateTime start, DateTime end, string? uid = null)
    {
        DateTimeOffset startsAt = new(start, TimeSpan.FromHours(8));
        DateTimeOffset endsAt = new(end, TimeSpan.FromHours(8));
        return new CalendarOccurrence
        {
            Resource = new CalendarResourceId(Interlocked.Increment(ref _uid)),
            Calendar = calendar,
            Uid = uid ?? Guid.NewGuid().ToString("N"),
            Start = CalendarTime.At(startsAt),
            End = CalendarTime.At(endsAt),
            StartsAt = startsAt,
            EndsAt = endsAt,
            Summary = summary,
        };
    }

    /// <summary>全天的事件：<paramref name="days"/> 天（結束日不含）。</summary>
    public static CalendarOccurrence AllDay(CalendarId calendar, string summary, DateOnly day, int days = 1)
    {
        DateTimeOffset startsAt = new(day.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(8));
        return new CalendarOccurrence
        {
            Resource = new CalendarResourceId(Interlocked.Increment(ref _uid)),
            Calendar = calendar,
            Uid = Guid.NewGuid().ToString("N"),
            Start = CalendarTime.OnDate(day),
            End = CalendarTime.OnDate(day.AddDays(days)),
            StartsAt = startsAt,
            EndsAt = startsAt.AddDays(days),
            Summary = summary,
        };
    }

    public static InvitePerson Person(string name, string address) => new(name, address);
}

/// <summary>
/// 行事曆的測試環境：所有服務都是可以觀察的替身，介面執行緒的通知立即執行，介面文字是台灣繁體中文，
/// 現在是台北時間 2026 年 12 月 24 日（星期四）15:30，一週從星期日開始。
/// </summary>
internal sealed class CalendarHarness : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();

    public CalendarHarness(
        DayOfWeek firstDayOfWeek = DayOfWeek.Sunday,
        CalendarEventEditorFactory? editor = null,
        Func<CalendarServices, CalendarServices>? configure = null)
    {
        Directory.Calendars.AddRange([CalendarData.WorkCalendar, CalendarData.TeamCalendar, CalendarData.FamilyCalendar]);
        Sync.Enabled.Add(Mail.Work);
        Occurrences = new FakeOccurrenceQuery(Directory);
        configure ??= services => services;
        Calendar = new CalendarViewModel(configure(new CalendarServices(
            Occurrences,
            Directory,
            Directory,
            Sync,
            Details,
            Accounts,
            Workspace,
            Time,
            new InlineSynchronizationContext())
        {
            FirstDayOfWeek = firstDayOfWeek,
            OpenLink = address =>
            {
                Links.Add(address);
                return Task.CompletedTask;
            },
            OpenAccountSettings = SettingsOpened.Add,
            ShowNotice = Notices.Add,
            ReportFailure = Failures.Add,
            Editor = editor,
        }));
    }

    public FakeCalendarDirectory Directory { get; } = new();

    public FakeOccurrenceQuery Occurrences { get; }

    public FakeCalendarSync Sync { get; } = new();

    public FakeDetailsSource Details { get; } = new();

    public FakeDirectory Accounts { get; } = new();

    public WorkspaceContext Workspace { get; } = new(new MailboxView(MailboxViewKind.UnifiedInbox));

    public FixedTimeProvider Time { get; } = new(FixedTimeProvider.Thursday);

    public List<string> Links { get; } = [];

    public List<AccountId> SettingsOpened { get; } = [];

    public List<string> Notices { get; } = [];

    public List<Exception> Failures { get; } = [];

    public CalendarViewModel Calendar { get; }

    /// <summary>開始追蹤並開啟行事曆，等清單與查詢都完成。</summary>
    public async Task OpenAsync()
    {
        await Calendar.ActivateAsync(TestContext.Current.CancellationToken);
        await Calendar.CurrentCalendarsLoad;
        Calendar.Open();
        await SettleAsync();
    }

    /// <summary>等目前的清單讀取、查詢與詳情的讀取都完成。</summary>
    public async Task SettleAsync()
    {
        await Calendar.CurrentCalendarsLoad;
        await Calendar.CurrentLoad;
        await Calendar.CurrentDetailLoad;
    }

    public CalendarEventItemViewModel Item(string title) => Calendar.Items.Single(item => item.Title == title);

    public void Dispose()
    {
        Calendar.Dispose();
        _culture.Dispose();
    }
}
