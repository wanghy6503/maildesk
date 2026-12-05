using Dapper;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Tests.Scheduling;

/// <summary>
/// 排程服務的時間推移：到期準時觸發、超過容許範圍才被看到是錯過、依到期順序、更早的排程重設計時器、取消與變更時間、
/// 啟動與睡眠恢復時的錯過判斷、處理常式失敗時一起回復並在一分鐘後再評估、沒有處理常式的種類、停止之後不再觸發。
/// </summary>
public sealed class ScheduleServiceTests : IDisposable
{
    private readonly SchedulingFixture _fixture = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task A_schedule_fires_exactly_at_its_due_time()
    {
        await _fixture.StartAsync();
        long schedule = await _fixture.CreateAsync(owner: 1, TimeSpan.FromSeconds(5));

        await _fixture.AdvanceAsync(TimeSpan.FromSeconds(5) - TimeSpan.FromMilliseconds(1));
        Assert.Empty(_fixture.Handler.Calls);
        Assert.Equal("pending", await _fixture.StateAsync(schedule));

        await _fixture.AdvanceAsync(TimeSpan.FromMilliseconds(1));
        Assert.Equal([new HandlerCall("fired", 1, "fired")], _fixture.Handler.Calls);
        Assert.Equal(("fired", SchedulingFixture.Ms(SchedulingFixture.Start.AddSeconds(5)), SchedulingFixture.Ms(SchedulingFixture.Start.AddSeconds(5))), await _fixture.RowAsync(schedule));
    }

    [Fact]
    public async Task A_schedule_seen_59_seconds_late_still_fires()
    {
        await _fixture.StartAsync();
        long schedule = await _fixture.CreateAsync(owner: 1, TimeSpan.FromSeconds(5));

        await _fixture.AdvanceAsync(TimeSpan.FromSeconds(5 + 59));

        Assert.Equal([new HandlerCall("fired", 1, "fired")], _fixture.Handler.Calls);
        Assert.Equal(SchedulingFixture.Ms(SchedulingFixture.Start.AddSeconds(64)), (await _fixture.RowAsync(schedule)).FiredAt);
    }

    [Fact]
    public async Task A_schedule_seen_61_seconds_late_is_missed()
    {
        await _fixture.StartAsync();
        long schedule = await _fixture.CreateAsync(owner: 1, TimeSpan.FromSeconds(5));

        await _fixture.AdvanceAsync(TimeSpan.FromSeconds(5 + 61));

        Assert.Equal([new HandlerCall("missed", 1, "missed")], _fixture.Handler.Calls);
        Assert.Equal(("missed", SchedulingFixture.Ms(SchedulingFixture.Start.AddSeconds(66)), SchedulingFixture.Ms(SchedulingFixture.Start.AddSeconds(5))), await _fixture.RowAsync(schedule));
    }

    [Fact]
    public async Task Schedules_fire_one_by_one_in_the_order_of_their_due_times()
    {
        await _fixture.StartAsync();
        await _fixture.CreateAsync(owner: 3, TimeSpan.FromSeconds(30));
        await _fixture.CreateAsync(owner: 1, TimeSpan.FromSeconds(10));
        await _fixture.CreateAsync(owner: 2, TimeSpan.FromSeconds(20));

        await _fixture.AdvanceAsync(TimeSpan.FromSeconds(10));
        Assert.Equal([1L], _fixture.Handler.Calls.Select(call => call.Owner));

        await _fixture.AdvanceAsync(TimeSpan.FromSeconds(10));
        Assert.Equal([1L, 2L], _fixture.Handler.Calls.Select(call => call.Owner));

        await _fixture.AdvanceAsync(TimeSpan.FromSeconds(10));
        Assert.Equal([1L, 2L, 3L], _fixture.Handler.Calls.Select(call => call.Owner));
        Assert.All(_fixture.Handler.Calls, call => Assert.Equal("fired", call.Call));
    }

    [Fact]
    public async Task Schedules_that_became_due_together_are_handled_in_due_order()
    {
        await _fixture.StartAsync();
        await _fixture.CreateAsync(owner: 3, TimeSpan.FromSeconds(30));
        await _fixture.CreateAsync(owner: 1, TimeSpan.FromSeconds(10));
        await _fixture.CreateAsync(owner: 2, TimeSpan.FromSeconds(20));

        await _fixture.AdvanceAsync(TimeSpan.FromSeconds(30));

        Assert.Equal([new HandlerCall("fired", 1, "fired"), new HandlerCall("fired", 2, "fired"), new HandlerCall("fired", 3, "fired")], _fixture.Handler.Calls);
    }

    [Fact]
    public async Task An_earlier_schedule_resets_the_timer()
    {
        await _fixture.StartAsync();
        long later = await _fixture.CreateAsync(owner: 1, TimeSpan.FromMinutes(10));
        await _fixture.CreateAsync(owner: 2, TimeSpan.FromMinutes(1));

        await _fixture.AdvanceAsync(TimeSpan.FromMinutes(1));

        Assert.Equal([new HandlerCall("fired", 2, "fired")], _fixture.Handler.Calls);
        Assert.Equal("pending", await _fixture.StateAsync(later));

        await _fixture.AdvanceAsync(TimeSpan.FromMinutes(9));
        Assert.Equal([2L, 1L], _fixture.Handler.Calls.Select(call => call.Owner));
    }

    [Fact]
    public async Task A_cancelled_schedule_does_not_fire()
    {
        await _fixture.StartAsync();
        long schedule = await _fixture.CreateAsync(owner: 1, TimeSpan.FromSeconds(5));

        Assert.Equal(1, await _fixture.Store.CancelAsync(SchedulingFixture.Kind, 1, Token));
        await _fixture.IdleAsync();
        await _fixture.AdvanceAsync(TimeSpan.FromMinutes(5));

        Assert.Empty(_fixture.Handler.Calls);
        Assert.Equal(("cancelled", null, SchedulingFixture.Ms(SchedulingFixture.Start.AddSeconds(5))), await _fixture.RowAsync(schedule));
    }

    [Fact]
    public async Task Rescheduling_to_a_later_time_moves_the_firing()
    {
        await _fixture.StartAsync();
        long schedule = await _fixture.CreateAsync(owner: 1, TimeSpan.FromSeconds(5));

        Assert.Equal(1, await _fixture.Store.RescheduleAsync(SchedulingFixture.Kind, 1, SchedulingFixture.Start.AddMinutes(1), Token));
        await _fixture.IdleAsync();

        await _fixture.AdvanceAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(_fixture.Handler.Calls);

        await _fixture.AdvanceAsync(TimeSpan.FromSeconds(55));
        Assert.Equal([new HandlerCall("fired", 1, "fired")], _fixture.Handler.Calls);
        Assert.Equal(SchedulingFixture.Ms(SchedulingFixture.Start.AddMinutes(1)), (await _fixture.RowAsync(schedule)).FiredAt);
    }

    [Fact]
    public async Task Rescheduling_to_an_earlier_time_resets_the_timer()
    {
        await _fixture.StartAsync();
        await _fixture.CreateAsync(owner: 1, TimeSpan.FromHours(3));

        Assert.Equal(1, await _fixture.Store.RescheduleAsync(SchedulingFixture.Kind, 1, SchedulingFixture.Start.AddSeconds(10), Token));
        await _fixture.IdleAsync();
        await _fixture.AdvanceAsync(TimeSpan.FromSeconds(10));

        Assert.Equal([new HandlerCall("fired", 1, "fired")], _fixture.Handler.Calls);
    }

    [Fact]
    public async Task Startup_marks_schedules_overdue_by_more_than_the_tolerance_as_missed_and_keeps_the_rest()
    {
        DateTimeOffset start = SchedulingFixture.Start;
        long overdue = await _fixture.InsertAsync(owner: 1, start.AddSeconds(-61));
        long recent = await _fixture.InsertAsync(owner: 2, start.AddSeconds(-59));
        long future = await _fixture.InsertAsync(owner: 3, start.AddSeconds(10));
        long longAgo = await _fixture.InsertAsync(owner: 4, start.AddDays(-2));

        await _fixture.StartAsync();

        Assert.Equal(
            [new HandlerCall("missed", 4, "missed"), new HandlerCall("missed", 1, "missed"), new HandlerCall("fired", 2, "fired")],
            _fixture.Handler.Calls);
        Assert.Equal("missed", await _fixture.StateAsync(overdue));
        Assert.Equal("missed", await _fixture.StateAsync(longAgo));
        Assert.Equal("fired", await _fixture.StateAsync(recent));
        Assert.Equal("pending", await _fixture.StateAsync(future));

        await _fixture.AdvanceAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(new HandlerCall("fired", 3, "fired"), _fixture.Handler.Calls[^1]);
    }

    [Fact]
    public async Task Nothing_fires_before_the_service_is_started()
    {
        _fixture.CreateService();
        long schedule = await _fixture.CreateAsync(owner: 1, TimeSpan.FromSeconds(5));
        _fixture.Service.Reevaluate();

        await _fixture.AdvanceAsync(TimeSpan.FromSeconds(10));

        Assert.Empty(_fixture.Handler.Calls);
        Assert.Equal("pending", await _fixture.StateAsync(schedule));
    }

    [Fact]
    public async Task Reevaluating_after_sleeping_past_the_tolerance_marks_the_schedule_missed_at_once()
    {
        await _fixture.StartAsync();
        long schedule = await _fixture.CreateAsync(owner: 1, TimeSpan.FromMinutes(10));

        // 睡眠期間計時器沒有到期，只有牆上時鐘前進
        _fixture.Clock.Jump(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(61));
        Assert.Empty(_fixture.Handler.Calls);

        _fixture.Service.Reevaluate();
        await _fixture.IdleAsync();

        Assert.Equal([new HandlerCall("missed", 1, "missed")], _fixture.Handler.Calls);
        Assert.Equal("missed", await _fixture.StateAsync(schedule));
    }

    [Fact]
    public async Task Reevaluating_after_a_clock_change_fires_a_schedule_that_became_due()
    {
        await _fixture.StartAsync();
        await _fixture.CreateAsync(owner: 1, TimeSpan.FromHours(1));

        _fixture.Clock.Jump(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(30));
        _fixture.Service.Reevaluate();
        await _fixture.IdleAsync();

        Assert.Equal([new HandlerCall("fired", 1, "fired")], _fixture.Handler.Calls);
    }

    [Fact]
    public async Task Reevaluating_picks_up_a_schedule_written_directly_without_the_store()
    {
        await _fixture.StartAsync();
        await _fixture.InsertAsync(owner: 1, SchedulingFixture.Start.AddSeconds(5));

        _fixture.Service.Reevaluate();
        await _fixture.IdleAsync();
        await _fixture.AdvanceAsync(TimeSpan.FromSeconds(5));

        Assert.Equal([new HandlerCall("fired", 1, "fired")], _fixture.Handler.Calls);
    }

    [Fact]
    public async Task A_throwing_handler_rolls_back_its_writes_together_with_the_fired_state()
    {
        _fixture.Handler.OnCall = (transaction, owner) =>
        {
            transaction.Connection.Execute(
                "INSERT INTO schedule (kind, owner_id, due_at, created_at) VALUES ('probe', @owner, 0, 0)",
                new { owner },
                transaction.Transaction);
            throw new InvalidOperationException("The owner refused the transition.");
        };
        await _fixture.StartAsync();
        long schedule = await _fixture.CreateAsync(owner: 1, TimeSpan.FromSeconds(5));

        await _fixture.AdvanceAsync(TimeSpan.FromSeconds(5));

        // 處理常式在交易中看到已觸發，交易回復後排程仍是等待中，它的寫入也不存在
        Assert.Equal([new HandlerCall("fired", 1, "fired")], _fixture.Handler.Calls);
        Assert.Equal(("pending", null, SchedulingFixture.Ms(SchedulingFixture.Start.AddSeconds(5))), await _fixture.RowAsync(schedule));
        Assert.Equal(0, await _fixture.CountAsync("SELECT count(*) FROM schedule WHERE kind = 'probe'"));
        LogEntry failure = Assert.Single(_fixture.Log.Entries, entry => entry.EventName == "HandlerFailed");
        Assert.Equal(LogLevel.Error, failure.Level);
        Assert.IsType<InvalidOperationException>(failure.Exception);
    }

    [Fact]
    public async Task A_failed_schedule_is_evaluated_again_after_one_minute_and_not_sooner()
    {
        int calls = 0;
        _fixture.Handler.OnCall = (_, _) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                throw new InvalidOperationException("Temporary failure.");
            }
        };
        await _fixture.StartAsync();
        long schedule = await _fixture.CreateAsync(owner: 1, TimeSpan.FromSeconds(5));

        await _fixture.AdvanceAsync(TimeSpan.FromSeconds(5));
        Assert.Single(_fixture.Handler.Calls);

        // 其他事件引起的評估也不會提早重試
        await _fixture.AdvanceAsync(TimeSpan.FromSeconds(30));
        _fixture.Service.Reevaluate();
        await _fixture.IdleAsync();
        await _fixture.AdvanceAsync(TimeSpan.FromSeconds(29));
        Assert.Single(_fixture.Handler.Calls);
        Assert.Equal("pending", await _fixture.StateAsync(schedule));

        // 重試的時間正好是到期時間加容許範圍，所以仍是已觸發
        await _fixture.AdvanceAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(2, _fixture.Handler.Calls.Count);
        Assert.Equal(("fired", SchedulingFixture.Ms(SchedulingFixture.Start.AddSeconds(65)), SchedulingFixture.Ms(SchedulingFixture.Start.AddSeconds(5))), await _fixture.RowAsync(schedule));
    }

    [Fact]
    public async Task A_schedule_whose_handler_keeps_failing_does_not_hold_back_the_others()
    {
        _fixture.Handler.OnCall = (_, owner) =>
        {
            if (owner == 1)
            {
                throw new InvalidOperationException("Always fails.");
            }
        };
        await _fixture.StartAsync();
        long failing = await _fixture.CreateAsync(owner: 1, TimeSpan.FromSeconds(5));
        long other = await _fixture.CreateAsync(owner: 2, TimeSpan.FromSeconds(6));

        await _fixture.AdvanceAsync(TimeSpan.FromSeconds(6));

        Assert.Equal("pending", await _fixture.StateAsync(failing));
        Assert.Equal("fired", await _fixture.StateAsync(other));

        // 一分鐘後再試一次（之後超過容許範圍是錯過，仍然失敗所以維持等待中），不會無限快速重試
        await _fixture.AdvanceAsync(TimeSpan.FromMinutes(1));
        Assert.Equal(2, _fixture.Handler.Calls.Count(call => call.Owner == 1));
        Assert.Equal("pending", await _fixture.StateAsync(failing));
    }

    [Fact]
    public async Task A_kind_without_a_handler_logs_one_error_and_stays_pending()
    {
        await _fixture.StartAsync();
        long orphan = await _fixture.CreateAsync(owner: 1, TimeSpan.FromSeconds(5), kind: "unknown");
        long handled = await _fixture.CreateAsync(owner: 2, TimeSpan.FromSeconds(6));

        await _fixture.AdvanceAsync(TimeSpan.FromSeconds(10));
        _fixture.Service.Reevaluate();
        await _fixture.IdleAsync();
        await _fixture.AdvanceAsync(TimeSpan.FromMinutes(5));

        Assert.Equal("pending", await _fixture.StateAsync(orphan));
        Assert.Equal("fired", await _fixture.StateAsync(handled));
        LogEntry error = Assert.Single(_fixture.Log.Entries, entry => entry.EventName == "NoHandler");
        Assert.Equal(LogLevel.Error, error.Level);
        Assert.Contains("unknown", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Registering_two_handlers_for_one_kind_fails_and_names_the_kind()
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => _fixture.CreateService(new RecordingScheduleHandler("send"), new RecordingScheduleHandler("later"), new RecordingScheduleHandler("send")));

        Assert.Contains("'send'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stopped_service_no_longer_fires()
    {
        await _fixture.StartAsync();
        long schedule = await _fixture.CreateAsync(owner: 1, TimeSpan.FromSeconds(5));

        await _fixture.Service.StopAsync(Token);
        await _fixture.AdvanceAsync(TimeSpan.FromSeconds(10));
        _fixture.Service.Reevaluate();
        await _fixture.Store.CreateAsync(SchedulingFixture.Kind, 2, SchedulingFixture.Start, Token);
        await _fixture.IdleAsync();

        Assert.Empty(_fixture.Handler.Calls);
        Assert.Equal("pending", await _fixture.StateAsync(schedule));
    }

    [Fact]
    public async Task A_cancel_after_the_firing_fails_and_a_cancelled_schedule_is_not_fired_later()
    {
        await _fixture.StartAsync();
        long fired = await _fixture.CreateAsync(owner: 1, TimeSpan.FromSeconds(5));
        long cancelled = await _fixture.CreateAsync(owner: 2, TimeSpan.FromSeconds(5));

        Assert.Equal(1, await _fixture.Store.CancelAsync(SchedulingFixture.Kind, 2, Token));
        await _fixture.IdleAsync();
        await _fixture.AdvanceAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, await _fixture.Store.CancelAsync(SchedulingFixture.Kind, 1, Token));

        Assert.Equal([new HandlerCall("fired", 1, "fired")], _fixture.Handler.Calls);
        Assert.Equal("fired", await _fixture.StateAsync(fired));
        Assert.Equal("cancelled", await _fixture.StateAsync(cancelled));
    }

    [Fact]
    public async Task When_a_firing_and_a_cancel_are_queued_together_exactly_one_of_them_succeeds()
    {
        const int Owners = 20;
        await _fixture.StartAsync();
        for (long owner = 1; owner <= Owners; owner++)
        {
            await _fixture.CreateAsync(owner, TimeSpan.FromSeconds(5));
        }

        // 寫入者被擋住：計時器到期引起的評估與各個取消都排在佇列中。一半的取消用背景優先級，通常落在評估之後；
        // 哪一個先執行都可以，只要求每個排程恰好是其中一個成功
        var gate = new Gate();
        Task held = await gate.HoldAsync(_fixture.Writer);
        _fixture.Clock.Advance(TimeSpan.FromSeconds(5));
        var cancellations = new List<Task<int>>();
        for (long owner = 1; owner <= Owners; owner++)
        {
            long target = owner;
            cancellations.Add(_fixture.Writer.ExecuteAsync(
                owner % 2 == 0 ? WritePriority.Background : WritePriority.Interactive,
                ChangeOrigin.LocalAction,
                t => _fixture.Store.Cancel(t, SchedulingFixture.Kind, target),
                Token));
        }

        gate.Open();
        await held;
        int[] cancelled = await Task.WhenAll(cancellations);
        await _fixture.IdleAsync();

        for (long owner = 1; owner <= Owners; owner++)
        {
            int handled = _fixture.Handler.Calls.Count(call => call.Owner == owner);
            string state = await _fixture.Reader.ReadAsync(
                (connection, transaction) => connection.ExecuteScalar<string>("SELECT state FROM schedule WHERE owner_id = @owner", new { owner }, transaction)!,
                Token);
            Assert.Equal(1, handled + cancelled[owner - 1]);
            Assert.Equal(handled == 1 ? "fired" : "cancelled", state);
        }
    }
}
