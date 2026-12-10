using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using Microsoft.Extensions.Logging;
using NodaTime;
using NodaTime.TimeZones;

namespace MailDesk.Infrastructure.Calendar.Reminders;

/// <summary>
/// <see cref="ICalendarReminders"/> 的實作：計算之後一段時間內的提醒的觸發時刻，在最近的一個叫醒；到了的提醒先記為已通知再引發
/// <see cref="Due"/>。
/// </summary>
/// <remarks>
/// <para>
/// 每次計算查詢自己的、沒有隱藏的行事曆中與「現在之前一天到現在之後 24 小時再加上四週」重疊的發生：提醒最早可以在開始之前四週，
/// 之後 24 小時內的每個觸發時刻都要找得到；之前一天涵蓋相對結束的提醒與剛結束的發生。排除已取消與我已拒絕的發生。
/// 提醒從資源的原文讀取，以資源的版本快取（版本改變才重新讀取）。
/// </para>
/// <para>
/// 到了（觸發時刻不晚於現在）而沒有記錄的提醒：觸發時刻在兩分鐘之內的是準時的，各自通知；更早的是錯過的（應用程式沒有執行、電腦睡眠，
/// 或計時器晚了）：那一次發生還沒結束的合併通知，已經結束的只記為已通知。以牆上時鐘判斷，不論是哪一個入口觸發這次計算。
/// 從關閉切到開啟時，關閉期間到了的提醒只記為已通知，不補通知。
/// </para>
/// <para>
/// 稍後提醒由記錄驅動：到期時以記錄中的開始時刻找回那一次發生（已經開始或結束也一樣）並通知一次；那一次發生已經不在
/// （被刪除、移動、取消、拒絕或行事曆被隱藏）時只記為已通知。
/// </para>
/// <para>
/// 行事曆改變（<see cref="ICalendarOccurrenceQuery.Changed"/>：資源、隱藏與擁有者）、設定改變、<see cref="Reevaluate"/>（睡眠恢復、時間或時區改變）
/// 與計時器都要求重新計算；計算一次只進行一個，期間的要求合併成之後的一次。計時器在下一個觸發時刻與 24 小時之後兩者中較早的時刻叫醒
/// （沒有提醒時也要定期往後看）。日誌只記錄數量與例外的種類。
/// </para>
/// </remarks>
public sealed partial class CalendarReminderScheduler : ICalendarReminders, IDisposable
{
    /// <summary>之後多久內的觸發時刻要排程（也是沒有提醒時重新計算的間隔）。</summary>
    public static readonly TimeSpan Horizon = TimeSpan.FromHours(24);

    /// <summary>提醒最早可以在開始之前多久（編輯器可以表示的最長提前時間）；更早的提醒在它的觸發時刻找不到那一次發生。</summary>
    public static readonly TimeSpan LongestLead = TimeSpan.FromDays(28);

    /// <summary>查詢的發生從現在之前多久開始：涵蓋相對結束的提醒與剛結束的發生。</summary>
    public static readonly TimeSpan Lookback = TimeSpan.FromDays(1);

    /// <summary>觸發時刻在現在之前多久以內算準時；更早的是錯過的。</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(2);

    /// <summary>記錄在那一次發生結束之後保留多久。</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    private readonly ICalendarOccurrenceQuery _occurrences;
    private readonly ICalendarDirectory _directory;
    private readonly ICalendarResourceSource _resources;
    private readonly CalendarAlarmStore _store;
    private readonly ICalendarReminderSettings _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<CalendarReminderScheduler> _logger;
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<CalendarResourceId, (string ETag, ResourceAlarms Alarms)> _alarms = [];
    private ITimer? _timer;
    private Task _idle = Task.CompletedTask;
    private bool _started;
    private bool _running;
    private bool _again;
    private bool _disposed;

    /// <summary>上一次計算時設定是關閉的：下一次開啟時之前到了的提醒只記錄、不通知。</summary>
    private bool _wasDisabled;

    public CalendarReminderScheduler(
        ICalendarOccurrenceQuery occurrences,
        ICalendarDirectory directory,
        ICalendarResourceSource resources,
        CalendarAlarmStore store,
        ICalendarReminderSettings settings,
        TimeProvider time,
        ILogger<CalendarReminderScheduler> logger)
    {
        ArgumentNullException.ThrowIfNull(occurrences);
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _occurrences = occurrences;
        _directory = directory;
        _resources = resources;
        _store = store;
        _settings = settings;
        _time = time;
        _logger = logger;
    }

    /// <inheritdoc/>
    public event EventHandler<CalendarRemindersDueEventArgs>? Due;

    /// <inheritdoc/>
    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started)
            {
                return;
            }

            _started = true;
        }

        _occurrences.Changed += OnChanged;
        _settings.Changed += OnChanged;
        Request();
    }

    /// <inheritdoc/>
    public void Reevaluate() => Request();

    /// <inheritdoc/>
    public async Task SnoozeAsync(CalendarReminder reminder, DateTimeOffset until, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reminder);
        await _store.SnoozeAsync(RecordOf(reminder), until, cancellationToken).ConfigureAwait(false);
        Request();
    }

    /// <summary>等目前的計算（與期間要求的下一次）完成；沒有進行中的計算時立即完成。供測試與結束流程使用。</summary>
    public Task WhenIdleAsync()
    {
        lock (_gate)
        {
            return _idle;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _timer?.Dispose();
            _timer = null;
        }

        if (_started)
        {
            _occurrences.Changed -= OnChanged;
            _settings.Changed -= OnChanged;
        }

        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private static CalendarAlarmRecord RecordOf(CalendarReminder reminder) => new(
        reminder.Calendar,
        reminder.Uid,
        CalendarAlarmStore.OccurrenceKey(reminder.RecurrenceId),
        reminder.TriggerAt,
        reminder.StartsAt,
        reminder.EndsAt);

    private static bool Eligible(CalendarOccurrence occurrence) =>
        occurrence.Status != CalendarEventStatus.Cancelled && occurrence.MyParticipation != InviteParticipation.Declined;

    private static (CalendarId, string, string, long) KeyOf(CalendarId calendar, string uid, string occurrence, DateTimeOffset trigger) =>
        (calendar, uid, occurrence, trigger.ToUnixTimeMilliseconds());

    private static DateTimeOffset Milliseconds(DateTimeOffset value) => DateTimeOffset.FromUnixTimeMilliseconds(value.ToUnixTimeMilliseconds());

    private static CalendarReminder ReminderOf(CalendarOccurrence occurrence, DateTimeOffset trigger) => new()
    {
        Calendar = occurrence.Calendar,
        Resource = occurrence.Resource,
        Uid = occurrence.Uid,
        RecurrenceId = occurrence.RecurrenceId,
        TriggerAt = trigger,
        Start = occurrence.Start,
        End = occurrence.End,
        StartsAt = occurrence.StartsAt,
        EndsAt = occurrence.EndsAt,
        Summary = occurrence.Summary,
        Location = occurrence.Location,
    };

    private void OnChanged(object? sender, EventArgs e) => Request();

    /// <summary>要求重新計算；進行中時合併成之後的一次。</summary>
    private void Request()
    {
        lock (_gate)
        {
            if (_disposed || !_started)
            {
                return;
            }

            if (_running)
            {
                _again = true;
                return;
            }

            _running = true;
            _idle = Task.Run(LoopAsync);
        }
    }

    private async Task LoopAsync()
    {
        while (true)
        {
            lock (_gate)
            {
                _again = false;
            }

            try
            {
                await EvaluateAsync(_lifetime.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 結束中：不是錯誤
            }
            catch (ObjectDisposedException)
            {
                // 結束中：取消來源已經釋放
            }
#pragma warning disable CA1031 // 計算的失敗只記錄；下一次要求（行事曆改變、計時器）會再試
            catch (Exception exception)
#pragma warning restore CA1031
            {
                EvaluationFailed(_logger, exception.GetType().Name);
                Arm(_time.GetUtcNow() + Grace);
            }

            lock (_gate)
            {
                if (!_again || _disposed)
                {
                    _running = false;
                    return;
                }
            }
        }
    }

    private async Task EvaluateAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = _time.GetUtcNow();
        if (!_settings.Enabled)
        {
            _wasDisabled = true;
            Arm(null);
            return;
        }

        bool baseline = _wasDisabled;
        _wasDisabled = false;

        IReadOnlyList<CalendarInfo> calendars = await _directory.GetCalendarsAsync(cancellationToken).ConfigureAwait(false);
        CalendarId[] mine = [.. calendars.Where(calendar => calendar.Ownership == CalendarOwnership.Mine && !calendar.IsHidden).Select(calendar => calendar.Id)];
        IReadOnlyList<CalendarAlarmRecord> records = await _store.GetAsync(cancellationToken).ConfigureAwait(false);
        Dictionary<(CalendarId, string, string, long), CalendarAlarmRecord> recorded = records.ToDictionary(record => KeyOf(record.Calendar, record.Uid, record.Occurrence, record.TriggerAt));

        var window = new CalendarWindow(now - Lookback, now + Horizon + LongestLead);
        List<CalendarOccurrence> occurrences = [];
        Dictionary<CalendarResourceId, ResourceAlarms> alarms = [];
        if (mine.Length > 0)
        {
            var filter = new CalendarOccurrenceFilter(mine);
            occurrences.AddRange((await _occurrences.GetOccurrencesAsync(window, filter, cancellationToken).ConfigureAwait(false)).Where(Eligible));
            alarms = await AlarmsAsync(window, mine, cancellationToken).ConfigureAwait(false);
        }

        DateTimeZone local = BclDateTimeZone.FromTimeZoneInfo(_time.LocalTimeZone);
        DateTimeOffset next = now + Horizon;
        List<(CalendarReminder Reminder, CalendarAlarmRecord Record)> due = [];
        HashSet<(CalendarId, string, string, long)> seen = [];
        foreach (CalendarOccurrence occurrence in occurrences)
        {
            if (!alarms.TryGetValue(occurrence.Resource, out ResourceAlarms? resource) || resource.For(occurrence.Uid, occurrence.RecurrenceId) is not { } component)
            {
                continue;
            }

            string key = CalendarAlarmStore.OccurrenceKey(occurrence.RecurrenceId);
            foreach (AlarmTrigger trigger in component.Triggers)
            {
                if (ResourceAlarms.TriggerOf(trigger, component, occurrence, local) is not { } at)
                {
                    continue;
                }

                at = Milliseconds(at);
                var identity = KeyOf(occurrence.Calendar, occurrence.Uid, key, at);
                if (recorded.ContainsKey(identity) || !seen.Add(identity))
                {
                    continue;
                }

                if (at > now)
                {
                    next = at < next ? at : next;
                    continue;
                }

                CalendarReminder reminder = ReminderOf(occurrence, at);
                due.Add((reminder, RecordOf(reminder)));
            }
        }

        List<CalendarReminder> onTime = [];
        List<CalendarReminder> missed = [];
        List<CalendarAlarmRecord> fired = [];
        foreach ((CalendarReminder reminder, CalendarAlarmRecord record) in due.OrderBy(item => item.Reminder.TriggerAt))
        {
            fired.Add(record);
            if (baseline)
            {
                continue;
            }

            if (now - reminder.TriggerAt <= Grace)
            {
                onTime.Add(reminder);
            }
            else if (reminder.EndsAt > now)
            {
                missed.Add(reminder);
            }
        }

        foreach (CalendarAlarmRecord snooze in records.Where(record => record.SnoozedUntil is not null))
        {
            if (snooze.SnoozedUntil > now)
            {
                next = snooze.SnoozedUntil.Value < next ? snooze.SnoozedUntil.Value : next;
                continue;
            }

            fired.Add(snooze with { SnoozedUntil = null });
            if (await FindAsync(snooze, occurrences, mine, cancellationToken).ConfigureAwait(false) is { } occurrence)
            {
                onTime.Add(ReminderOf(occurrence, snooze.TriggerAt));
            }
        }

        await _store.RecordFiredAsync(fired, cancellationToken).ConfigureAwait(false);
        if (records.Any(record => record.EndsAt < now - Retention))
        {
            await _store.PurgeAsync(now - Retention, cancellationToken).ConfigureAwait(false);
        }

        Arm(next);
        if (fired.Count > 0)
        {
            RemindersRecorded(_logger, onTime.Count, missed.Count, fired.Count - onTime.Count - missed.Count);
        }

        if (onTime.Count > 0 || missed.Count > 0)
        {
            Due?.Invoke(this, new CalendarRemindersDueEventArgs([.. onTime.OrderBy(item => item.TriggerAt)], missed));
        }
    }

    /// <summary>視窗中的資源的提醒：版本沒有改變的沿用上一次讀出的結果；不在視窗中的資源從快取移除。</summary>
    private async Task<Dictionary<CalendarResourceId, ResourceAlarms>> AlarmsAsync(CalendarWindow window, CalendarId[] calendars, CancellationToken cancellationToken)
    {
        IReadOnlyList<CalendarResourceSnapshot> snapshots = await _resources.GetOverlappingAsync(window, calendars, cancellationToken).ConfigureAwait(false);
        Dictionary<CalendarResourceId, ResourceAlarms> result = [];
        foreach (CalendarResourceSnapshot snapshot in snapshots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ResourceAlarms? alarms;
            lock (_gate)
            {
                alarms = _alarms.TryGetValue(snapshot.Id, out (string ETag, ResourceAlarms Alarms) cached) && cached.ETag == snapshot.ETag ? cached.Alarms : null;
            }

            if (alarms is null)
            {
                try
                {
                    alarms = ResourceAlarms.Read(snapshot.Text);
                }
#pragma warning disable CA1031 // 一個資源讀不出提醒不影響其他資源；不記錄原文與例外的訊息（可能含有內容）
                catch (Exception exception)
#pragma warning restore CA1031
                {
                    AlarmsUnreadable(_logger, snapshot.Id.Value, exception.GetType().Name);
                    continue;
                }
            }

            result[snapshot.Id] = alarms;
        }

        lock (_gate)
        {
            _alarms.Clear();
            foreach (CalendarResourceSnapshot snapshot in snapshots)
            {
                if (result.TryGetValue(snapshot.Id, out ResourceAlarms? alarms))
                {
                    _alarms[snapshot.Id] = (snapshot.ETag, alarms);
                }
            }
        }

        return result;
    }

    /// <summary>
    /// 稍後提醒的那一次發生：先在這次查詢的發生中找，再以記錄的開始時刻查詢；找不到或已經不符合條件時為 <see langword="null"/>。
    /// </summary>
    private async Task<CalendarOccurrence?> FindAsync(CalendarAlarmRecord snooze, List<CalendarOccurrence> occurrences, CalendarId[] calendars, CancellationToken cancellationToken)
    {
        if (!calendars.Contains(snooze.Calendar))
        {
            return null;
        }

        bool Matches(CalendarOccurrence occurrence) =>
            occurrence.Calendar == snooze.Calendar
            && string.Equals(occurrence.Uid, snooze.Uid, StringComparison.Ordinal)
            && CalendarAlarmStore.OccurrenceKey(occurrence.RecurrenceId) == snooze.Occurrence;

        if (occurrences.FirstOrDefault(Matches) is { } found)
        {
            return found;
        }

        var slot = new CalendarWindow(snooze.StartsAt, snooze.StartsAt + TimeSpan.FromMilliseconds(1));
        IReadOnlyList<CalendarOccurrence> candidates = await _occurrences.GetOccurrencesAsync(slot, new CalendarOccurrenceFilter([snooze.Calendar]), cancellationToken).ConfigureAwait(false);
        return candidates.FirstOrDefault(candidate => Matches(candidate) && Eligible(candidate));
    }

    /// <summary>在 <paramref name="at"/> 叫醒（已過時立即）；<see langword="null"/> 時停止計時器。</summary>
    private void Arm(DateTimeOffset? at)
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
            if (_disposed || at is not { } wake)
            {
                return;
            }

            TimeSpan delay = wake - _time.GetUtcNow();
            _timer = _time.CreateTimer(_ => Request(), null, delay < TimeSpan.Zero ? TimeSpan.Zero : delay, Timeout.InfiniteTimeSpan);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Calendar reminders could not be evaluated ({Failure}); trying again later")]
    private static partial void EvaluationFailed(ILogger logger, string failure);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The reminders of calendar resource {Resource} could not be read ({Failure}); it is left out")]
    private static partial void AlarmsUnreadable(ILogger logger, long resource, string failure);

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendar reminders recorded: {OnTime} on time, {Missed} missed, {Silent} recorded without a notification")]
    private static partial void RemindersRecorded(ILogger logger, int onTime, int missed, int silent);
}
