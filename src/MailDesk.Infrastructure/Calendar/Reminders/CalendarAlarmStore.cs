using System.Globalization;
using Dapper;
using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Storage;

namespace MailDesk.Infrastructure.Calendar.Reminders;

/// <summary>一筆提醒的記錄：哪一次發生的哪一個觸發時間已經通知，或稍後提醒到什麼時候。</summary>
/// <param name="Calendar">行事曆。</param>
/// <param name="Uid">事件的 <c>UID</c>。</param>
/// <param name="Occurrence">那一次發生的識別（<see cref="CalendarAlarmStore.OccurrenceKey"/>）；不重複的事件是空字串。</param>
/// <param name="TriggerAt">觸發時刻。</param>
/// <param name="StartsAt">那一次發生的開始。</param>
/// <param name="EndsAt">那一次發生的結束。</param>
/// <param name="SnoozedUntil">稍後提醒的時刻；已通知而沒有稍後提醒時為 <see langword="null"/>。</param>
public sealed record CalendarAlarmRecord(
    CalendarId Calendar,
    string Uid,
    string Occurrence,
    DateTimeOffset TriggerAt,
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    DateTimeOffset? SnoozedUntil = null);

/// <summary>
/// 行事曆提醒的記錄（資料表 <c>calendar_alarm</c>）：已通知的觸發時間與稍後提醒。同一次發生的同一個觸發時間只有一列。
/// 行事曆刪除時記錄跟著刪除；記錄在那一次發生結束一段時間之後清除。
/// </summary>
/// <remarks>時刻以毫秒保存；只記錄識別碼與時間，不記錄標題、地點或原文。</remarks>
public sealed class CalendarAlarmStore
{
    private readonly IStorageWriter _writer;
    private readonly IStorageReader _reader;
    private readonly TimeProvider _time;

    public CalendarAlarmStore(IStorageWriter writer, IStorageReader reader, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(time);
        _writer = writer;
        _reader = reader;
        _time = time;
    }

    /// <summary>
    /// 那一次發生在記錄中的識別：確切的時刻以 UTC 表示（同一個時刻不因時區的寫法不同而不同）、全天是日期、浮動是牆上時間；
    /// 不重複的事件是空字串。
    /// </summary>
    public static string OccurrenceKey(CalendarTime? recurrenceId) => recurrenceId switch
    {
        null => string.Empty,
        { Kind: CalendarTimeKind.Instant } id => "I:" + id.Instant!.Value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
        { Kind: CalendarTimeKind.Date } id => "D:" + id.Date!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        { } id => "F:" + id.Floating!.Value.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
    };

    /// <summary>所有的記錄（數量受清除的限制）。</summary>
    public Task<IReadOnlyList<CalendarAlarmRecord>> GetAsync(CancellationToken cancellationToken = default) =>
        _reader.ReadAsync<IReadOnlyList<CalendarAlarmRecord>>(
            (connection, transaction) => [.. connection.Query<Row>(
                "SELECT calendar_id AS Calendar, uid AS Uid, occurrence AS Occurrence, trigger_at AS TriggerAt, starts_at AS StartsAt, ends_at AS EndsAt, snoozed_until AS SnoozedUntil FROM calendar_alarm",
                transaction: transaction).Select(row => row.ToRecord())],
            cancellationToken);

    /// <summary>
    /// 在一個交易中把這些提醒記為已通知（已有的記錄改為已通知、去掉稍後提醒）。行事曆已經不存在的略過。
    /// </summary>
    public Task RecordFiredAsync(IReadOnlyCollection<CalendarAlarmRecord> records, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (records.Count == 0)
        {
            return Task.CompletedTask;
        }

        long now = _time.GetUtcNow().ToUnixTimeMilliseconds();
        return _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                foreach (CalendarAlarmRecord record in records)
                {
                    Upsert(transaction, record, null, now);
                }

                return 0;
            },
            cancellationToken);
    }

    /// <summary>稍後提醒：到 <paramref name="until"/> 時再通知一次。行事曆已經不存在時不做任何事。</summary>
    public Task SnoozeAsync(CalendarAlarmRecord record, DateTimeOffset until, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        long now = _time.GetUtcNow().ToUnixTimeMilliseconds();
        return _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                Upsert(transaction, record, until.ToUnixTimeMilliseconds(), now);
                return 0;
            },
            cancellationToken);
    }

    /// <summary>清除那一次發生在 <paramref name="endedBefore"/> 之前結束、而且沒有等待中的稍後提醒的記錄。</summary>
    /// <returns>清除的筆數。</returns>
    public Task<int> PurgeAsync(DateTimeOffset endedBefore, CancellationToken cancellationToken = default)
    {
        long cutoff = endedBefore.ToUnixTimeMilliseconds();
        return _writer.ExecuteAsync(
            WritePriority.Background,
            ChangeOrigin.Maintenance,
            transaction => transaction.Connection.Execute(
                "DELETE FROM calendar_alarm WHERE ends_at < @Cutoff AND (snoozed_until IS NULL OR snoozed_until < @Cutoff)",
                new { Cutoff = cutoff },
                transaction.Transaction),
            cancellationToken);
    }

    private static void Upsert(IWriteTransaction transaction, CalendarAlarmRecord record, long? snoozedUntil, long now) =>
        transaction.Connection.Execute(
            """
            INSERT INTO calendar_alarm (calendar_id, uid, occurrence, trigger_at, state, snoozed_until, starts_at, ends_at, updated_at)
            SELECT @Calendar, @Uid, @Occurrence, @TriggerAt, @State, @SnoozedUntil, @StartsAt, @EndsAt, @Now
            WHERE EXISTS (SELECT 1 FROM calendar WHERE id = @Calendar)
            ON CONFLICT (calendar_id, uid, occurrence, trigger_at) DO UPDATE SET
                state = excluded.state, snoozed_until = excluded.snoozed_until,
                starts_at = excluded.starts_at, ends_at = excluded.ends_at, updated_at = excluded.updated_at
            """,
            new
            {
                Calendar = record.Calendar.Value,
                record.Uid,
                record.Occurrence,
                TriggerAt = record.TriggerAt.ToUnixTimeMilliseconds(),
                State = snoozedUntil is null ? "fired" : "snoozed",
                SnoozedUntil = snoozedUntil,
                StartsAt = record.StartsAt.ToUnixTimeMilliseconds(),
                EndsAt = Math.Max(record.EndsAt.ToUnixTimeMilliseconds(), record.StartsAt.ToUnixTimeMilliseconds()),
                Now = now,
            },
            transaction.Transaction);

    // 以屬性對應欄位：可以為 NULL 的欄位在沒有任何一列時回報的型別與建構函式的參數不符
#pragma warning disable CA1812 // 由 Dapper 以反射建立
    private sealed class Row
    {
        public long Calendar { get; init; }

        public string Uid { get; init; } = string.Empty;

        public string Occurrence { get; init; } = string.Empty;

        public long TriggerAt { get; init; }

        public long StartsAt { get; init; }

        public long EndsAt { get; init; }

        public long? SnoozedUntil { get; init; }

        public CalendarAlarmRecord ToRecord() => new(
            new CalendarId(Calendar),
            Uid,
            Occurrence,
            DateTimeOffset.FromUnixTimeMilliseconds(TriggerAt),
            DateTimeOffset.FromUnixTimeMilliseconds(StartsAt),
            DateTimeOffset.FromUnixTimeMilliseconds(EndsAt),
            SnoozedUntil is { } until ? DateTimeOffset.FromUnixTimeMilliseconds(until) : null);
    }
#pragma warning restore CA1812
}
