using System.Globalization;
using Dapper;
using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Calendar.Expansion;
using MailDesk.Infrastructure.Calendar.Reminders;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Tests.Calendar.Sync;
using MailDesk.Infrastructure.Tests.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Calendar.Reminders;

/// <summary>
/// 提醒測試的時間來源：<see cref="Advance"/> 讓牆上時鐘與計時器一起前進並在呼叫端的執行緒上觸發到期的計時器（應用程式正常執行）；
/// <see cref="Jump"/> 只移動牆上時鐘、不觸發計時器（電腦睡眠）。本機時區可以改變。只支援單次的計時器。
/// </summary>
internal sealed class ReminderClock(DateTimeOffset start, TimeZoneInfo zone) : TimeProvider
{
    private readonly Lock _gate = new();
    private readonly List<Timer> _timers = [];
    private DateTimeOffset _now = start;
    private long _ticks;

    public TimeZoneInfo Zone { get; set; } = zone;

    public override TimeZoneInfo LocalTimeZone => Zone;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <summary>排定中（還沒到期、也沒有釋放）的計時器數。</summary>
    public int ArmedTimers
    {
        get
        {
            lock (_gate)
            {
                return _timers.Count(timer => timer.DueAt != long.MaxValue);
            }
        }
    }

    /// <summary>最早到期的計時器還有多久到期；沒有排定的計時器時為 <see langword="null"/>。</summary>
    public TimeSpan? NextTimerIn
    {
        get
        {
            lock (_gate)
            {
                long[] due = [.. _timers.Where(timer => timer.DueAt != long.MaxValue).Select(timer => timer.DueAt)];
                return due.Length == 0 ? null : TimeSpan.FromTicks(Math.Max(0, due.Min() - _ticks));
            }
        }
    }

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _now;
        }
    }

    public override long GetTimestamp()
    {
        lock (_gate)
        {
            return _ticks;
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new Timer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    public void Advance(TimeSpan delta)
    {
        List<Timer> due;
        lock (_gate)
        {
            _now += delta;
            _ticks += delta.Ticks;
            due = [.. _timers.Where(timer => timer.DueAt <= _ticks)];
            foreach (Timer timer in due)
            {
                timer.DueAt = long.MaxValue;
            }
        }

        foreach (Timer timer in due)
        {
            timer.Fire();
        }
    }

    public void Jump(TimeSpan delta)
    {
        lock (_gate)
        {
            _now += delta;
        }
    }

    private sealed class Timer(ReminderClock owner, TimerCallback callback, object? state) : ITimer
    {
        public long DueAt { get; set; } = long.MaxValue;

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            if (period != Timeout.InfiniteTimeSpan)
            {
                throw new NotSupportedException("Periodic timers are not supported.");
            }

            lock (owner._gate)
            {
                DueAt = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : owner._ticks + dueTime.Ticks;
                if (!owner._timers.Contains(this))
                {
                    owner._timers.Add(this);
                }
            }

            return true;
        }

        public void Fire() => callback(state);

        public void Dispose()
        {
            lock (owner._gate)
            {
                owner._timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>由測試決定開關的提醒設定。</summary>
internal sealed class FakeReminderSettings : ICalendarReminderSettings
{
    private bool _enabled = true;

    public event EventHandler? Changed;

    public bool Enabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}

/// <summary>
/// 提醒的測試環境：記憶體中的資料庫（所有移轉）、一個帳號與它的行事曆（「Work」是自己的，「Shared」是別人的）、真正的儲存、展開與查詢，
/// 以及以 <see cref="ReminderClock"/> 計時的排程。<see cref="Restart"/> 以同一個資料庫建立新的排程（模擬重新啟動）。
/// </summary>
internal sealed class ReminderFixture : IAsyncDisposable
{
    public const string Work = "Work";

    public const string Shared = "Shared";

    private readonly Dictionary<string, CalendarId> _calendars = [];
    private int _etags;

    private ReminderFixture(DateTimeOffset now, TimeZoneInfo zone)
    {
        Clock = new ReminderClock(now, zone);
        Storage = new TestStorage();
        Account = CalendarTesting.AddAccount(Storage, CalendarTesting.Me);
        Store = new CalendarStore(Storage, Storage, new CalendarSeriesSpans(), Clock, NullLogger<CalendarStore>.Instance);
        Directory = new CalendarDirectory(Store, new MemorySettingsStore());
        Query = new CalendarOccurrenceQuery(Store, Directory, new CalendarExpansionCache(), Clock, NullLogger<CalendarOccurrenceQuery>.Instance);
        Alarms = new CalendarAlarmStore(Storage, Storage, Clock);
    }

    public ReminderClock Clock { get; }

    public TestStorage Storage { get; }

    public AccountId Account { get; }

    public CalendarStore Store { get; }

    public CalendarDirectory Directory { get; }

    public CalendarOccurrenceQuery Query { get; }

    public CalendarAlarmStore Alarms { get; }

    public FakeReminderSettings Settings { get; } = new();

    public CalendarReminderScheduler? Scheduler { get; private set; }

    /// <summary>每一次 <see cref="ICalendarReminders.Due"/>，依先後。</summary>
    public List<CalendarRemindersDueEventArgs> Raised { get; } = [];

    /// <summary>所有準時通知的提醒，依先後。</summary>
    public IEnumerable<CalendarReminder> Notified => Raised.SelectMany(raised => raised.Reminders);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>建立環境與兩個行事曆（還沒有建立排程）。</summary>
    public static async Task<ReminderFixture> CreateAsync(string now, string zone = "UTC")
    {
        var fixture = new ReminderFixture(DateTimeOffset.Parse(now, CultureInfo.InvariantCulture), TimeZoneInfo.FindSystemTimeZoneById(zone));
        await fixture.Store.EnableAsync(
            fixture.Account,
            new CalendarAccountSettings(true, new Uri("https://dav.example.com/"), null),
            [Listed(Work, CalendarOwnership.Mine), Listed(Shared, CalendarOwnership.Others)],
            Token);
        foreach (StoredCalendar calendar in await fixture.Store.GetCalendarsAsync(fixture.Account, Token))
        {
            fixture._calendars[calendar.Name] = calendar.Id;
        }

        return fixture;
    }

    public CalendarId Calendar(string name = Work) => _calendars[name];

    /// <summary>寫入（或取代）一個資源；有排程時等它的重新計算完成。</summary>
    public async Task PutAsync(string name, string text, string calendar = Work)
    {
        Uri href = new($"https://dav.example.com/u/me/{calendar.ToLowerInvariant()}/{name}.ics");
        string etag = "\"" + (++_etags).ToString(CultureInfo.InvariantCulture) + "\"";
        await Store.WriteServerResourcesAsync(Calendar(calendar), Account, [new ServerResource(href, etag, text)], Token);
        await IdleAsync();
    }

    /// <summary>建立並啟動排程，等第一次計算完成。</summary>
    public async Task<CalendarReminderScheduler> StartAsync()
    {
        Scheduler = new CalendarReminderScheduler(Query, Directory, Store, Alarms, Settings, Clock, NullLogger<CalendarReminderScheduler>.Instance);
        Scheduler.Due += (_, e) =>
        {
            lock (Raised)
            {
                Raised.Add(e);
            }
        };
        Scheduler.Start();
        await IdleAsync();
        return Scheduler;
    }

    /// <summary>釋放目前的排程，以同一個資料庫啟動新的一個（應用程式重新啟動）。</summary>
    public Task<CalendarReminderScheduler> Restart()
    {
        Scheduler?.Dispose();
        return StartAsync();
    }

    /// <summary>時間正常前進，等之後的計算完成。</summary>
    public async Task AdvanceAsync(TimeSpan by)
    {
        Clock.Advance(by);
        await IdleAsync();
    }

    /// <summary>
    /// 應用程式一直執行到 <paramref name="end"/>：每次前進到下一個計時器到期的時刻（計時器準時觸發），沒有計時器或超過時直接前進到結束。
    /// </summary>
    public async Task RunUntilAsync(string end)
    {
        DateTimeOffset until = ReminderSamples.At(end);
        for (int step = 0; step < 10_000; step++)
        {
            TimeSpan left = until - Clock.GetUtcNow();
            if (left <= TimeSpan.Zero)
            {
                return;
            }

            TimeSpan? next = Clock.NextTimerIn;
            await AdvanceAsync(next is { } due && due <= left ? due : left);
        }

        throw new InvalidOperationException("The scheduler kept waking up without reaching the end.");
    }

    public async Task IdleAsync()
    {
        if (Scheduler is { } scheduler)
        {
            await scheduler.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30), Token);
        }
    }

    public long Count(string sql = "SELECT count(*) FROM calendar_alarm") => Storage.Connection.ExecuteScalar<long>(sql);

    public ValueTask DisposeAsync()
    {
        Scheduler?.Dispose();
        Query.Dispose();
        Directory.Dispose();
        Storage.Dispose();
        return ValueTask.CompletedTask;
    }

    private static ListedCalendar Listed(string name, CalendarOwnership ownership) => new(
        new Uri($"https://dav.example.com/u/me/{name.ToLowerInvariant()}/"),
        name,
        string.Empty,
        null,
        false,
        ownership,
        [],
        null,
        CalendarCapabilities.Unknown(true),
        false);
}

/// <summary>提醒測試的行事曆檔（CRLF 換行；位址只用 example.com、example.org）。</summary>
internal static class ReminderSamples
{
    /// <summary>
    /// 一個事件：<paramref name="start"/> 與 <paramref name="end"/> 是完整的屬性行（例如 <c>DTSTART:20261210T100000Z</c>），
    /// <paramref name="body"/> 是其他屬性行與 <c>VALARM</c> 區塊。
    /// </summary>
    public static string Event(string uid, string start, string end, string body, string summary = "Review", string zones = "") =>
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//MailDesk//Tests//EN\r\n" + zones
        + "BEGIN:VEVENT\r\nUID:" + uid + "\r\nDTSTAMP:20261201T000000Z\r\n" + start + "\r\n" + end + "\r\nSUMMARY:" + summary + "\r\n"
        + body
        + "END:VEVENT\r\nEND:VCALENDAR\r\n";

    /// <summary>顯示的提醒區塊；<paramref name="trigger"/> 是完整的觸發行（例如 <c>TRIGGER:-PT15M</c>）。</summary>
    public static string Alarm(string trigger, string action = "DISPLAY", string extra = "") =>
        "BEGIN:VALARM\r\nACTION:" + action + "\r\nDESCRIPTION:Reminder\r\n" + trigger + "\r\n" + extra + "END:VALARM\r\n";

    public static DateTimeOffset At(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);
}
