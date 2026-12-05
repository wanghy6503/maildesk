using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Tests.Storage.Core;

namespace MailDesk.Infrastructure.Tests.Sending;

/// <summary>
/// 兩個要求同時到達時先完成的轉換勝出：以閘門讓寫入者停住，兩個平行的寫入在它忙碌時排入，放行後依排入的順序執行，
/// 兩種順序都只有一個成功，另一個得到「目前狀態」。
/// </summary>
public sealed class SubmissionRaceTests : IDisposable
{
    private readonly SendingFixture _fixture = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task When_send_now_is_queued_first_the_schedule_no_longer_fires()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync(request => request with { Countdown = TimeSpan.FromSeconds(5) });
        var gate = new Gate();
        Task held = await gate.HoldAsync(_fixture.Writer);

        Task<SubmissionCommandResult> sendNow = _fixture.Service.SendNowAsync(sent.Submission, Token).AsTask();
        Task<bool> fire = _fixture.FireScheduleAsync(sent.Submission);
        gate.Open();
        await held;

        Assert.True((await sendNow).Succeeded);
        Assert.False(await fire);
        Assert.Equal("queued", await _fixture.StateAsync(sent.Submission));
        Assert.Equal("cancelled", Assert.Single(await _fixture.SchedulesAsync(sent.Submission)).State);
    }

    [Fact]
    public async Task When_the_schedule_fires_first_send_now_reports_that_the_submission_is_already_queued()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync(request => request with { Countdown = TimeSpan.FromSeconds(5) });
        var gate = new Gate();
        Task held = await gate.HoldAsync(_fixture.Writer);

        Task<bool> fire = _fixture.FireScheduleAsync(sent.Submission);
        Task<SubmissionCommandResult> sendNow = _fixture.Service.SendNowAsync(sent.Submission, Token).AsTask();
        gate.Open();
        await held;

        Assert.True(await fire);
        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.NotAllowed, SubmissionState.Queued), await sendNow);
        Assert.Equal("fired", Assert.Single(await _fixture.SchedulesAsync(sent.Submission)).State);
    }

    [Fact]
    public async Task When_returning_to_the_draft_is_queued_first_the_submission_never_starts()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        var gate = new Gate();
        Task held = await gate.HoldAsync(_fixture.Writer);

        Task<SubmissionCommandResult> returned = _fixture.Service.ReturnToDraftAsync(sent.Submission, Token).AsTask();
        Task<SubmissionStart> started = _fixture.Service.BeginAsync(sent.Submission, Token).AsTask();
        gate.Open();
        await held;

        Assert.True((await returned).Succeeded);
        Assert.Equal(new SubmissionNotStartable(null), await started);
        Assert.Null(await _fixture.StateAsync(sent.Submission));
    }

    [Fact]
    public async Task When_the_submission_starts_first_returning_to_the_draft_reports_that_it_is_already_sending()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        var gate = new Gate();
        Task held = await gate.HoldAsync(_fixture.Writer);

        Task<SubmissionStart> started = _fixture.Service.BeginAsync(sent.Submission, Token).AsTask();
        Task<SubmissionCommandResult> returned = _fixture.Service.ReturnToDraftAsync(sent.Submission, Token).AsTask();
        gate.Open();
        await held;

        Assert.IsType<SubmissionStarted>(await started);
        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.NotAllowed, SubmissionState.Submitting), await returned);
        Assert.Equal("submitting", await _fixture.StateAsync(sent.Submission));
        Assert.Equal(["MarkSubmitted"], _fixture.Drafts.Calls.Select(call => call.Call));
    }

    [Fact]
    public async Task Cancelling_at_the_end_of_the_countdown_succeeds_until_the_submission_starts()
    {
        SendingFixture.Sent cancelledInTime = await _fixture.SubmitAsync(request => request with { Countdown = TimeSpan.FromSeconds(5) });
        SendingFixture.Sent cancelledLate = await _fixture.SubmitAsync(request => request with { Countdown = TimeSpan.FromSeconds(5) });
        await _fixture.FireScheduleAsync(cancelledInTime.Submission);
        await _fixture.FireScheduleAsync(cancelledLate.Submission);
        await _fixture.StartAsync(cancelledLate.Submission);

        Assert.True((await _fixture.Service.ReturnToDraftAsync(cancelledInTime.Submission, Token)).Succeeded);
        Assert.Equal(
            new SubmissionCommandResult(SubmissionCommandStatus.NotAllowed, SubmissionState.Submitting),
            await _fixture.Service.ReturnToDraftAsync(cancelledLate.Submission, Token));
    }

    [Fact]
    public async Task Many_parallel_requests_change_a_scheduled_submission_exactly_once()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync(request => request with { Countdown = TimeSpan.FromSeconds(5) });

        Task<SubmissionCommandResult>[] sendNow = [.. Enumerable.Range(0, 8).Select(_ => Task.Run(() => _fixture.Service.SendNowAsync(sent.Submission, Token).AsTask(), Token))];
        Task<bool>[] fire = [.. Enumerable.Range(0, 8).Select(_ => Task.Run(() => _fixture.FireScheduleAsync(sent.Submission), Token))];
        SubmissionCommandResult[] commands = await Task.WhenAll(sendNow);
        bool[] fired = await Task.WhenAll(fire);

        Assert.Equal(1, commands.Count(result => result.Succeeded) + fired.Count(result => result));
        Assert.All(commands.Where(result => !result.Succeeded), result => Assert.Equal(SubmissionState.Queued, result.State));
        Assert.Equal("queued", await _fixture.StateAsync(sent.Submission));
    }
}
