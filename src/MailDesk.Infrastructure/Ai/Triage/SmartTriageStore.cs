using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Ai.Gateway;
using MailDesk.Infrastructure.Storage;

namespace MailDesk.Infrastructure.Ai.Triage;

/// <summary>等待處理的一封郵件。</summary>
/// <param name="Message">郵件。</param>
/// <param name="Account">帳號。</param>
/// <param name="Thread">討論串。</param>
/// <param name="ArrivedAt">記為等待處理的時間。</param>
/// <param name="BodyReady">內文都已下載。</param>
internal sealed record SmartTriagePending(MessageId Message, AccountId Account, ThreadId Thread, DateTimeOffset ArrivedAt, bool BodyReady);

/// <summary>一個帳號一天的用量。</summary>
internal sealed record SmartTriageUsage(int Messages, decimal CostUsd, int UnknownCost, SmartTriageStop? Stopped);

/// <summary>
/// 智慧整理的資料表（<c>ai_triage</c> 與 <c>ai_triage_day</c>）的讀寫，同時是 <see cref="ISmartTriageResults"/>：清單與卡片只讀這裡，
/// 不執行任何 AI。寫入經由郵件資料庫的單一寫入者（背景優先級）。
/// </summary>
public sealed class SmartTriageStore : ISmartTriageResults
{
    private static readonly JsonSerializerOptions CardJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly IStorageWriter _writer;
    private readonly IStorageReader _reader;
    private readonly TimeProvider _time;

    /// <param name="writer">郵件資料庫的寫入者。</param>
    /// <param name="reader">郵件資料庫的讀取端。</param>
    /// <param name="time">當地日曆（每日用量的日期）。</param>
    public SmartTriageStore(IStorageWriter writer, IStorageReader reader, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(time);
        _writer = writer;
        _reader = reader;
        _time = time;
    }

    public event EventHandler<SmartTriageResultsChangedEventArgs>? ResultsChanged;

    /// <summary>
    /// 每個討論串最新一封有結果的郵件的結果。那封郵件之後討論串還有其他郵件（例如已經回覆）時，「可能需要處理」視為否。
    /// </summary>
    public Task<IReadOnlyDictionary<ThreadId, SmartTriageResult>> FindLatestAsync(IReadOnlyList<ThreadId> threads, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(threads);
        if (threads.Count == 0)
        {
            return Task.FromResult<IReadOnlyDictionary<ThreadId, SmartTriageResult>>(new Dictionary<ThreadId, SmartTriageResult>());
        }

        string ids = "[" + string.Join(',', threads.Select(t => t.Value.ToString(CultureInfo.InvariantCulture))) + "]";
        return _reader.ReadAsync<IReadOnlyDictionary<ThreadId, SmartTriageResult>>(
            (connection, transaction) =>
            {
                var latest = new Dictionary<ThreadId, SmartTriageResult>();
                foreach (ResultRow row in connection.Query<ResultRow>(
                    $"""
                    {ResultColumns},
                           (SELECT m2.id FROM message m2 WHERE m2.thread_id = m.thread_id AND m2.orphaned_at IS NULL
                            ORDER BY m2.received_at DESC, m2.id DESC LIMIT 1) AS LatestInThread
                    FROM ai_triage t JOIN message m ON m.id = t.message_id
                    WHERE m.thread_id IN (SELECT value FROM json_each(@ids)) AND t.state = 'done'
                    ORDER BY m.received_at DESC, m.id DESC
                    """,
                    new { ids },
                    transaction))
                {
                    var thread = new ThreadId(row.Thread);
                    if (latest.ContainsKey(thread))
                    {
                        continue;
                    }

                    SmartTriageResult result = row.ToResult();
                    latest[thread] = row.LatestInThread == row.Message || result.NeedsAction != AiNeedsAction.Yes
                        ? result
                        : result with { NeedsAction = AiNeedsAction.No };
                }

                return latest;
            },
            cancellationToken);
    }

    public Task<SmartTriageResult?> FindCardAsync(ThreadId thread, CancellationToken cancellationToken) =>
        _reader.ReadAsync(
            (connection, transaction) => connection.QueryFirstOrDefault<ResultRow>(
                $"""
                {ResultColumns}, t.message_id AS LatestInThread
                FROM ai_triage t JOIN message m ON m.id = t.message_id
                WHERE m.thread_id = @thread AND t.state = 'done' AND t.card IS NOT NULL
                ORDER BY m.received_at DESC, m.id DESC LIMIT 1
                """,
                new { thread = thread.Value },
                transaction)?.ToResult(),
            cancellationToken);

    public Task<IReadOnlyList<SmartTriageDay>> GetTodayAsync(CancellationToken cancellationToken)
    {
        (DateOnly day, DateTimeOffset start, DateTimeOffset end) = Today();
        return _reader.ReadAsync<IReadOnlyList<SmartTriageDay>>(
            (connection, transaction) =>
            {
                Dictionary<long, DayRow> days = connection.Query<DayRow>(
                        "SELECT account_id AS Account, messages AS Messages, cost_nanousd AS CostNano, unknown_cost AS UnknownCost, stopped AS Stopped FROM ai_triage_day WHERE day = @day",
                        new { day = DayKey(day) },
                        transaction)
                    .ToDictionary(row => row.Account);
                Dictionary<long, (long Failed, string? Blocked)> outcomes = connection.Query<(long Account, long Failed, string? Blocked)>(
                        """
                        SELECT account_id,
                               sum(CASE WHEN state = 'failed' THEN 1 ELSE 0 END),
                               (SELECT t2.reason FROM ai_triage t2 WHERE t2.account_id = t.account_id AND t2.state = 'skipped'
                                  AND t2.reason IN ('notConfigured', 'consent', 'eachSend') AND t2.processed_at >= @start AND t2.processed_at < @end
                                ORDER BY t2.processed_at DESC LIMIT 1)
                        FROM ai_triage t WHERE processed_at >= @start AND processed_at < @end
                        GROUP BY account_id
                        """,
                        new { start = start.ToUnixTimeMilliseconds(), end = end.ToUnixTimeMilliseconds() },
                        transaction)
                    .ToDictionary(row => row.Account, row => (row.Failed, row.Blocked));
                return [.. days.Keys.Union(outcomes.Keys).Order().Select(account =>
                {
                    DayRow? usage = days.GetValueOrDefault(account);
                    (long failed, string? blocked) = outcomes.GetValueOrDefault(account);
                    return new SmartTriageDay(
                        new AccountId(account),
                        day,
                        (int)(usage?.Messages ?? 0),
                        Nano(usage?.CostNano ?? 0),
                        (int)(usage?.UnknownCost ?? 0),
                        Stop(usage?.Stopped),
                        (int)failed,
                        blocked switch
                        {
                            "notConfigured" => SmartTriageBlock.NotConfigured,
                            "consent" => SmartTriageBlock.ConsentRequired,
                            "eachSend" => SmartTriageBlock.ConfirmEachSend,
                            _ => null,
                        });
                })];
            },
            cancellationToken);
    }

    /// <summary>
    /// 依到達的順序讀出現在可以處理的等待中郵件：內文都已下載的，以及內文等待期限已過的。最多 <paramref name="limit"/> 封。
    /// </summary>
    internal Task<IReadOnlyList<SmartTriagePending>> ReadReadyAsync(DateTimeOffset bodyDeadline, int limit, CancellationToken cancellationToken) =>
        _reader.ReadAsync<IReadOnlyList<SmartTriagePending>>(
            (connection, transaction) => [.. connection.Query<(long Message, long Account, long Thread, long ArrivedAt, long BodyReady)>(
                    """
                    SELECT t.message_id, t.account_id, m.thread_id, t.arrived_at,
                           NOT EXISTS (SELECT 1 FROM message_part p WHERE p.message_id = t.message_id AND p.role = 'body' AND p.content_hash IS NULL)
                    FROM ai_triage t JOIN message m ON m.id = t.message_id
                    WHERE t.state = 'pending'
                      AND (t.arrived_at <= @deadline
                           OR NOT EXISTS (SELECT 1 FROM message_part p WHERE p.message_id = t.message_id AND p.role = 'body' AND p.content_hash IS NULL))
                    ORDER BY t.arrived_at, t.message_id LIMIT @limit
                    """,
                    new { deadline = bodyDeadline.ToUnixTimeMilliseconds(), limit },
                    transaction)
                .Select(row => new SmartTriagePending(
                    new MessageId(row.Message),
                    new AccountId(row.Account),
                    new ThreadId(row.Thread),
                    DateTimeOffset.FromUnixTimeMilliseconds(row.ArrivedAt),
                    row.BodyReady != 0))],
            cancellationToken);

    /// <summary>帳號今天的用量；還沒有任何用量時是零。</summary>
    internal Task<SmartTriageUsage> UsageTodayAsync(AccountId account, CancellationToken cancellationToken)
    {
        string day = DayKey(Today().Day);
        return _reader.ReadAsync(
            (connection, transaction) => connection.QuerySingleOrDefault<DayRow>(
                "SELECT account_id AS Account, messages AS Messages, cost_nanousd AS CostNano, unknown_cost AS UnknownCost, stopped AS Stopped FROM ai_triage_day WHERE account_id = @account AND day = @day",
                new { account = account.Value, day },
                transaction) is { } row
                ? new SmartTriageUsage((int)row.Messages, Nano(row.CostNano), (int)row.UnknownCost, Stop(row.Stopped))
                : new SmartTriageUsage(0, 0m, 0, null),
            cancellationToken);
    }

    /// <summary>記下今天停止處理的原因（已經停止時不改變）。</summary>
    internal Task StopTodayAsync(AccountId account, SmartTriageStop stop) =>
        _writer.ExecuteAsync(
            WritePriority.Background,
            ChangeOrigin.LocalAction,
            t => t.Connection.Execute(
                """
                INSERT INTO ai_triage_day (account_id, day, stopped, stopped_at) VALUES (@account, @day, @stopped, @now)
                ON CONFLICT (account_id, day) DO UPDATE SET stopped = coalesce(stopped, excluded.stopped), stopped_at = coalesce(stopped_at, excluded.stopped_at)
                """,
                new { account = account.Value, day = DayKey(Today().Day), stopped = StopCode(stop), now = _time.GetUtcNow().ToUnixTimeMilliseconds() },
                t.Transaction),
            CancellationToken.None);

    /// <summary>結束一封郵件：沒有處理（略過）或失敗，帶原因代碼。</summary>
    internal Task FinishAsync(MessageId message, string state, string reason) =>
        _writer.ExecuteAsync(
            WritePriority.Background,
            ChangeOrigin.LocalAction,
            t => t.Connection.Execute(
                "UPDATE ai_triage SET state = @state, reason = @reason, processed_at = @now WHERE message_id = @message AND state = 'pending'",
                new { message = message.Value, state, reason, now = _time.GetUtcNow().ToUnixTimeMilliseconds() },
                t.Transaction),
            CancellationToken.None);

    /// <summary>以結構化標記的卡片結束一封郵件（沒有呼叫模型，不計入用量）。</summary>
    internal async Task CompleteFromMarkupAsync(MessageId message, ThreadId thread, SmartTriageCard card)
    {
        int written = await _writer.ExecuteAsync(
            WritePriority.Background,
            ChangeOrigin.LocalAction,
            t => t.Connection.Execute(
                """
                UPDATE ai_triage SET state = 'done', origin = 'markup', needs_action = 'no', card = @card, processed_at = @now
                WHERE message_id = @message AND state = 'pending'
                """,
                new { message = message.Value, card = SerializeCard(card), now = _time.GetUtcNow().ToUnixTimeMilliseconds() },
                t.Transaction),
            CancellationToken.None).ConfigureAwait(false);
        if (written > 0)
        {
            ResultsChanged?.Invoke(this, new SmartTriageResultsChangedEventArgs([thread]));
        }
    }

    /// <summary>
    /// 記下一封送給模型處理的郵件的用量，並以結果（有的話）結束它；同一個交易。結果的快取列取自任務的紀錄，
    /// 快取被清除時結果一併清除。<paramref name="output"/> 為 <see langword="null"/> 時以 <paramref name="state"/> 與 <paramref name="reason"/> 結束。
    /// </summary>
    internal async Task CompleteFromModelAsync(
        MessageId message,
        ThreadId thread,
        AccountId account,
        long task,
        decimal? cost,
        SmartTriageOutput? output,
        string state,
        string? reason)
    {
        long now = _time.GetUtcNow().ToUnixTimeMilliseconds();
        string day = DayKey(Today().Day);
        int written = await _writer.ExecuteAsync(
            WritePriority.Background,
            ChangeOrigin.LocalAction,
            t =>
            {
                t.Connection.Execute(
                    """
                    INSERT INTO ai_triage_day (account_id, day, messages, cost_nanousd, unknown_cost) VALUES (@account, @day, 1, @cost, @unknown)
                    ON CONFLICT (account_id, day) DO UPDATE SET messages = messages + 1, cost_nanousd = cost_nanousd + excluded.cost_nanousd,
                        unknown_cost = unknown_cost + excluded.unknown_cost
                    """,
                    new { account = account.Value, day, cost = AiCost.ToNano(cost) ?? 0, unknown = cost is null ? 1 : 0 },
                    t.Transaction);
                if (output is null)
                {
                    return t.Connection.Execute(
                        "UPDATE ai_triage SET state = @state, reason = @reason, processed_at = @now WHERE message_id = @message AND state = 'pending'",
                        new { message = message.Value, state, reason, now },
                        t.Transaction);
                }

                return t.Connection.Execute(
                    """
                    UPDATE ai_triage SET state = 'done', origin = 'model', gist = @gist, needs_action = @needs, card = @card, processed_at = @now,
                        result_id = (SELECT r.id FROM ai_task k JOIN ai_result r ON r.id = k.result_id WHERE k.id = @task)
                    WHERE message_id = @message AND state = 'pending'
                    """,
                    new
                    {
                        message = message.Value,
                        gist = output.Gist,
                        needs = NeedsCode(output.NeedsAction),
                        card = output.Card is null ? null : SerializeCard(output.Card),
                        now,
                        task,
                    },
                    t.Transaction);
            },
            CancellationToken.None).ConfigureAwait(false);
        if (written > 0 && output is not null)
        {
            ResultsChanged?.Invoke(this, new SmartTriageResultsChangedEventArgs([thread]));
        }
    }

    /// <summary>今天（當地日曆）的重點：最新的在前，最多 <paramref name="limit"/> 則。</summary>
    internal Task<IReadOnlyList<(MessageId Message, string Gist, AiNeedsAction NeedsAction, DateTimeOffset ProcessedAt)>> HighlightsTodayAsync(int limit, CancellationToken cancellationToken)
    {
        (_, DateTimeOffset start, DateTimeOffset end) = Today();
        return _reader.ReadAsync<IReadOnlyList<(MessageId, string, AiNeedsAction, DateTimeOffset)>>(
            (connection, transaction) => [.. connection.Query<(long Message, string Gist, string? Needs, long ProcessedAt)>(
                    """
                    SELECT message_id, gist, needs_action, processed_at FROM ai_triage
                    WHERE state = 'done' AND gist IS NOT NULL AND processed_at >= @start AND processed_at < @end
                    ORDER BY processed_at DESC, message_id DESC LIMIT @limit
                    """,
                    new { start = start.ToUnixTimeMilliseconds(), end = end.ToUnixTimeMilliseconds(), limit },
                    transaction)
                .Select(row => (new MessageId(row.Message), row.Gist, Needs(row.Needs), DateTimeOffset.FromUnixTimeMilliseconds(row.ProcessedAt)))],
            cancellationToken);
    }

    /// <summary>今天的當地日期與它在 UTC 的開始與結束。</summary>
    internal (DateOnly Day, DateTimeOffset Start, DateTimeOffset End) Today()
    {
        TimeZoneInfo zone = _time.LocalTimeZone;
        DateTimeOffset local = TimeZoneInfo.ConvertTime(_time.GetUtcNow(), zone);
        var day = DateOnly.FromDateTime(local.DateTime);
        DateTime midnight = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        DateTimeOffset start = new(midnight, zone.GetUtcOffset(midnight));
        DateTime next = midnight.AddDays(1);
        DateTimeOffset end = new(next, zone.GetUtcOffset(next));
        return (day, start, end);
    }

    private const string ResultColumns =
        """
        SELECT t.message_id AS Message, m.thread_id AS Thread, t.origin AS Origin, t.gist AS Gist, t.needs_action AS Needs, t.card AS Card,
               t.processed_at AS ProcessedAt
        """;

    private static string DayKey(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static decimal Nano(long value) => AiCost.FromNano(value) ?? 0m;

    private static SmartTriageStop? Stop(string? code) => code switch
    {
        "messages" => SmartTriageStop.MessageLimit,
        "cost" => SmartTriageStop.CostLimit,
        "budget" => SmartTriageStop.Budget,
        _ => null,
    };

    private static string StopCode(SmartTriageStop stop) => stop switch
    {
        SmartTriageStop.MessageLimit => "messages",
        SmartTriageStop.CostLimit => "cost",
        _ => "budget",
    };

    private static string NeedsCode(AiNeedsAction needs) => needs switch
    {
        AiNeedsAction.Yes => "yes",
        AiNeedsAction.No => "no",
        _ => "unclear",
    };

    private static AiNeedsAction Needs(string? code) => code switch
    {
        "yes" => AiNeedsAction.Yes,
        "no" => AiNeedsAction.No,
        _ => AiNeedsAction.Unclear,
    };

    private static string SerializeCard(SmartTriageCard card) => JsonSerializer.Serialize(CardRecord.From(card), CardJson);

    private static SmartTriageCard? DeserializeCard(string? json)
    {
        if (json is null)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<CardRecord>(json, CardJson)?.ToCard();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed class DayRow
    {
        public long Account { get; init; }

        public long Messages { get; init; }

        public long CostNano { get; init; }

        public long UnknownCost { get; init; }

        public string? Stopped { get; init; }
    }

    private sealed class ResultRow
    {
        public long Message { get; init; }

        public long Thread { get; init; }

        public string? Origin { get; init; }

        public string? Gist { get; init; }

        public string? Needs { get; init; }

        public string? Card { get; init; }

        public long ProcessedAt { get; init; }

        public long? LatestInThread { get; init; }

        public SmartTriageResult ToResult() => new(
            new MessageId(Message),
            new ThreadId(Thread),
            Origin == "markup" ? SmartTriageOrigin.Markup : SmartTriageOrigin.Model,
            Gist,
            SmartTriageStore.Needs(Needs),
            DeserializeCard(Card),
            DateTimeOffset.FromUnixTimeMilliseconds(ProcessedAt));
    }

    /// <summary>卡片在資料庫中的形式：以自己的型別保存，格式不隨 Core 的型別改變。</summary>
    private sealed record CardRecord
    {
        public string? Kind { get; init; }

        public string? Carrier { get; init; }

        public string? TrackingNumber { get; init; }

        public DateOnly? ExpectedDelivery { get; init; }

        public string? Merchant { get; init; }

        public string? Amount { get; init; }

        public DateOnly? Date { get; init; }

        public string? ReservationType { get; init; }

        public string? Time { get; init; }

        public string? Location { get; init; }

        public static CardRecord From(SmartTriageCard card) => new()
        {
            Kind = card.Kind switch
            {
                SmartTriageCardKind.Parcel => "parcel",
                SmartTriageCardKind.Receipt => "receipt",
                _ => "reservation",
            },
            Carrier = card.Carrier,
            TrackingNumber = card.TrackingNumber,
            ExpectedDelivery = card.ExpectedDelivery,
            Merchant = card.Merchant,
            Amount = card.Amount,
            Date = card.Date,
            ReservationType = card.ReservationType,
            Time = card.Time,
            Location = card.Location,
        };

        public SmartTriageCard? ToCard() => Kind switch
        {
            "parcel" => new SmartTriageCard(SmartTriageCardKind.Parcel) { Carrier = Carrier, TrackingNumber = TrackingNumber, ExpectedDelivery = ExpectedDelivery },
            "receipt" => new SmartTriageCard(SmartTriageCardKind.Receipt) { Merchant = Merchant, Amount = Amount, Date = Date },
            "reservation" => new SmartTriageCard(SmartTriageCardKind.Reservation) { ReservationType = ReservationType, Date = Date, Time = Time, Location = Location },
            _ => null,
        };
    }
}
