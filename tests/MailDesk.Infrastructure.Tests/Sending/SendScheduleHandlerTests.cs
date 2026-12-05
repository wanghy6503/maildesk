using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Tests.Storage.Core;

namespace MailDesk.Infrastructure.Tests.Sending;

/// <summary>
/// 寄送排程的擁有者：排程觸發時排程中改為待送出、錯過時改為需要處理（排程已錯過）；
/// 排程已不是等待中、寄送已不是排程中或已不存在時不轉換，也不擲出例外。處理常式在排程服務的交易中被直接呼叫。
/// </summary>
public sealed class SendScheduleHandlerTests : IDisposable
{
    private readonly SendingFixture _fixture = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public void The_handler_owns_the_send_schedules()
    {
        Assert.Equal("send", _fixture.Handler.Kind);
        Assert.Equal(SendScheduleHandler.ScheduleKind, _fixture.Handler.Kind);
    }

    [Fact]
    public async Task A_fired_schedule_queues_the_scheduled_submission()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync(request => request with { Countdown = TimeSpan.FromSeconds(5) });

        Assert.True(await _fixture.FireScheduleAsync(sent.Submission));

        Assert.Equal("queued", await _fixture.StateAsync(sent.Submission));
        Assert.Equal("fired", Assert.Single(await _fixture.SchedulesAsync(sent.Submission)).State);
        Assert.Equal([sent.Submission], (await _fixture.Service.ReadStartableAsync(sent.Account, Token)).Ready);
    }

    [Fact]
    public async Task A_delayed_send_keeps_its_send_action_when_the_schedule_fires()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync(request => request with { SendAt = SendingFixture.Start.AddHours(2), Action = SendAction.SendAndArchive });

        await _fixture.FireScheduleAsync(sent.Submission);

        OutboxEntry entry = (await _fixture.Outbox.GetAsync(sent.Submission, Token))!;
        Assert.Equal(SubmissionState.Queued, entry.State);
        Assert.Equal(SendAction.SendAndArchive, entry.SendAction);
    }

    [Fact]
    public async Task A_missed_schedule_needs_attention_and_is_not_sent_automatically()
    {
        DateTimeOffset sendAt = SendingFixture.Start.AddHours(2);
        SendingFixture.Sent sent = await _fixture.SubmitAsync(request => request with { SendAt = sendAt });

        Assert.True(await _fixture.FireScheduleAsync(sent.Submission, missed: true));

        OutboxEntry entry = (await _fixture.Outbox.GetAsync(sent.Submission, Token))!;
        Assert.Equal(SubmissionState.NeedsAttention, entry.State);
        Assert.Equal(SubmissionAttentionReason.ScheduleMissed, entry.AttentionReason);
        Assert.Equal(new SubmissionSchedule(sendAt, IsDelayed: true), entry.Schedule);
        Assert.Equal([SubmissionAction.SendNow, SubmissionAction.ReturnToDraft], entry.Actions);
        Assert.Empty((await _fixture.Service.ReadStartableAsync(sent.Account, Token)).Ready);
    }

    [Fact]
    public async Task A_schedule_that_is_no_longer_pending_does_not_fire_after_send_now()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync(request => request with { Countdown = TimeSpan.FromSeconds(5) });
        await _fixture.Service.SendNowAsync(sent.Submission, Token);
        await _fixture.StartAsync(sent.Submission);

        Assert.False(await _fixture.FireScheduleAsync(sent.Submission));
        Assert.False(await _fixture.FireScheduleAsync(sent.Submission, missed: true));

        Assert.Equal("submitting", await _fixture.StateAsync(sent.Submission));
    }

    [Fact]
    public async Task The_handler_ignores_a_submission_that_is_no_longer_scheduled_without_failing_the_transaction()
    {
        SendingFixture.Sent queued = await _fixture.SubmitAsync();
        SendingFixture.Sent returned = await _fixture.SubmitAsync(request => request with { Countdown = TimeSpan.FromSeconds(5) });
        await _fixture.Service.ReturnToDraftAsync(returned.Submission, Token);

        await _fixture.WriteAsync(t =>
        {
            _fixture.Handler.OnFired(t, queued.Submission.Value);
            _fixture.Handler.OnMissed(t, queued.Submission.Value);
            _fixture.Handler.OnFired(t, returned.Submission.Value);
            _fixture.Handler.OnMissed(t, 999);
        });

        Assert.Equal("queued", await _fixture.StateAsync(queued.Submission));
        Assert.Null(await _fixture.StateAsync(returned.Submission));
        Assert.Equal(0L, await _fixture.ScalarAsync<long>("SELECT count(*) FROM submission WHERE state = 'attention'"));
    }

    [Fact]
    public async Task A_schedule_fired_in_the_schedule_services_transaction_notifies_only_after_that_transaction_commits()
    {
        // 建立時新增帳號與凍結各通知一次；等它們都到了再觀察排程的交易
        using var changes = new ChangeCounter(_fixture.Notifier);
        SendingFixture.Sent sent = await _fixture.SubmitAsync(request => request with { Countdown = TimeSpan.FromSeconds(5) });
        await changes.WaitForCountAsync(2);
        var gate = new Gate();
        var fired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task schedule = _fixture.WriteAsync(t =>
        {
            _fixture.Handler.OnFired(t, sent.Submission.Value);
            fired.SetResult();
            gate.Wait();
        });
        await fired.Task.WaitAsync(StorageScratch.Timeout, Token);
        await Task.Delay(TimeSpan.FromMilliseconds(200), Token);

        Assert.Equal(2, changes.Count);
        gate.Open();
        await schedule;
        await changes.WaitForCountAsync(3);
        Assert.Equal(SubmissionState.Queued, (await _fixture.Outbox.GetAsync(sent.Submission, Token))!.State);
    }
}
