using Dapper;
using MailDesk.Core.Scheduling;
using MailDesk.Infrastructure.Storage;

namespace MailDesk.Infrastructure.Tests.Scheduling;

/// <summary>
/// 排程的寫入、讀取與清理：寫入在呼叫端的交易中、只改變等待中的排程、每個交易通知一次；
/// 讀出某個擁有者的排程；結束的排程保留七天後刪除。
/// </summary>
public sealed class ScheduleStoreTests : IDisposable
{
    private readonly SchedulingFixture _fixture = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task The_reader_lists_the_schedules_of_one_owner_in_creation_order()
    {
        DateTimeOffset start = SchedulingFixture.Start;
        long first = await _fixture.Store.CreateAsync(SchedulingFixture.Kind, 7, start.AddHours(2), Token);
        await _fixture.Store.CreateAsync(SchedulingFixture.Kind, 8, start.AddHours(1), Token);
        await _fixture.Store.CreateAsync("other", 7, start.AddHours(1), Token);
        _fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        long second = await _fixture.Store.CreateAsync(SchedulingFixture.Kind, 7, start.AddHours(3), Token);

        IReadOnlyList<ScheduleEntry> entries = await _fixture.Schedules.ListAsync(SchedulingFixture.Kind, 7, Token);

        Assert.Equal(
            [
                new ScheduleEntry(first, SchedulingFixture.Kind, 7, start.AddHours(2), ScheduleState.Pending, start, null),
                new ScheduleEntry(second, SchedulingFixture.Kind, 7, start.AddHours(3), ScheduleState.Pending, start.AddMinutes(1), null),
            ],
            entries);
        Assert.Empty(await _fixture.Schedules.ListAsync(SchedulingFixture.Kind, 99, Token));
    }

    [Fact]
    public async Task The_reader_shows_when_a_schedule_fired_or_was_missed()
    {
        await _fixture.StartAsync();
        await _fixture.CreateAsync(owner: 1, TimeSpan.FromSeconds(5));
        await _fixture.CreateAsync(owner: 2, TimeSpan.FromMinutes(10));

        await _fixture.AdvanceAsync(TimeSpan.FromSeconds(5));
        _fixture.Clock.Jump(TimeSpan.FromMinutes(20));
        _fixture.Service.Reevaluate();
        await _fixture.IdleAsync();

        ScheduleEntry fired = Assert.Single(await _fixture.Schedules.ListAsync(SchedulingFixture.Kind, 1, Token));
        ScheduleEntry missed = Assert.Single(await _fixture.Schedules.ListAsync(SchedulingFixture.Kind, 2, Token));
        Assert.Equal((ScheduleState.Fired, SchedulingFixture.Start.AddSeconds(5)), (fired.State, fired.FiredAt));
        Assert.Equal((ScheduleState.Missed, SchedulingFixture.Start.AddMinutes(20).AddSeconds(5)), (missed.State, missed.FiredAt));
    }

    [Fact]
    public async Task Cancelling_and_rescheduling_only_change_pending_schedules()
    {
        long finished = await _fixture.Store.CreateAsync(SchedulingFixture.Kind, 1, SchedulingFixture.Start, Token);
        await _fixture.Writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t => t.Connection.Execute("UPDATE schedule SET state = 'fired', fired_at = 1 WHERE id = @id", new { id = finished }, t.Transaction),
            Token);
        long pending = await _fixture.Store.CreateAsync(SchedulingFixture.Kind, 1, SchedulingFixture.Start.AddHours(1), Token);

        Assert.Equal(1, await _fixture.Store.RescheduleAsync(SchedulingFixture.Kind, 1, SchedulingFixture.Start.AddHours(2), Token));
        Assert.Equal(1, await _fixture.Store.CancelAsync(SchedulingFixture.Kind, 1, Token));
        Assert.Equal(0, await _fixture.Store.CancelAsync(SchedulingFixture.Kind, 1, Token));
        Assert.Equal(0, await _fixture.Store.RescheduleAsync(SchedulingFixture.Kind, 1, SchedulingFixture.Start.AddHours(3), Token));

        Assert.Equal(("fired", 1L, SchedulingFixture.Ms(SchedulingFixture.Start)), await _fixture.RowAsync(finished));
        Assert.Equal(("cancelled", null, SchedulingFixture.Ms(SchedulingFixture.Start.AddHours(2))), await _fixture.RowAsync(pending));
    }

    [Fact]
    public async Task Writes_happen_in_the_callers_transaction_and_notify_once_per_transaction()
    {
        int written = 0;
        _fixture.Store.Written += (_, _) => Interlocked.Increment(ref written);

        await _fixture.Writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                _fixture.Store.Create(t, SchedulingFixture.Kind, 1, SchedulingFixture.Start.AddHours(1));
                _fixture.Store.Create(t, SchedulingFixture.Kind, 2, SchedulingFixture.Start.AddHours(1));
                _fixture.Store.Reschedule(t, SchedulingFixture.Kind, 1, SchedulingFixture.Start.AddHours(2));
                _fixture.Store.Cancel(t, SchedulingFixture.Kind, 2);
            },
            Token);
        Assert.Equal(1, written);

        // 沒有改變任何排程的取消與變更時間不通知
        Assert.Equal(0, await _fixture.Store.CancelAsync(SchedulingFixture.Kind, 99, Token));
        Assert.Equal(0, await _fixture.Store.RescheduleAsync(SchedulingFixture.Kind, 99, SchedulingFixture.Start, Token));
        Assert.Equal(1, written);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _fixture.Writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                _fixture.Store.Create(t, SchedulingFixture.Kind, 3, SchedulingFixture.Start.AddHours(1));
                throw new InvalidOperationException("The caller's transaction failed.");
            },
            Token));
        Assert.Empty(await _fixture.Schedules.ListAsync(SchedulingFixture.Kind, 3, Token));
        Assert.Equal(2, await _fixture.CountAsync("SELECT count(*) FROM schedule"));
    }

    [Fact]
    public async Task An_empty_kind_is_rejected()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _fixture.Store.CreateAsync(string.Empty, 1, SchedulingFixture.Start, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => _fixture.Schedules.ListAsync(string.Empty, 1, Token));
    }

    [Fact]
    public async Task Finished_schedules_are_deleted_after_seven_days_and_pending_ones_are_kept()
    {
        long now = SchedulingFixture.Ms(SchedulingFixture.Start);
        long eightDaysAgo = SchedulingFixture.Ms(SchedulingFixture.Start.AddDays(-8));
        long sixDaysAgo = SchedulingFixture.Ms(SchedulingFixture.Start.AddDays(-6));
        await _fixture.Writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t => t.Connection.Execute(
                """
                INSERT INTO schedule (kind, owner_id, due_at, state, created_at, fired_at) VALUES
                    ('test', 1, @old, 'fired', @old, @old),
                    ('test', 2, @old, 'missed', @old, @old),
                    ('test', 3, @old, 'cancelled', @old, NULL),
                    ('test', 4, @old, 'missed', @old, @recent),
                    ('test', 5, @now, 'cancelled', @recent, NULL),
                    ('test', 6, @old, 'pending', @old, NULL),
                    ('test', 7, @now, 'fired', @recent, @recent)
                """,
                new { old = eightDaysAgo, recent = sixDaysAgo, now },
                t.Transaction),
            Token);
        _fixture.CreateService();

        Assert.Equal(3, await _fixture.Service.PurgeFinishedAsync(Token));

        Assert.Equal(
            [4L, 5L, 6L, 7L],
            await _fixture.Reader.ReadAsync((connection, transaction) => connection.Query<long>("SELECT owner_id FROM schedule ORDER BY owner_id", transaction: transaction).AsList(), Token));
        Assert.Equal(0, await _fixture.Service.PurgeFinishedAsync(Token));
    }
}
