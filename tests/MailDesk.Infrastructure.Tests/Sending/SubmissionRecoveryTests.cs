using MailDesk.Core.Sending;

namespace MailDesk.Infrastructure.Tests.Sending;

/// <summary>
/// 啟動時的復原：上一次執行結束時仍在提交中的寄送改為結果待確認，記下應用程式在提交中結束，不自動重送；其他狀態不受影響。
/// </summary>
public sealed class SubmissionRecoveryTests : IDisposable
{
    private readonly SendingFixture _fixture = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Submissions_left_submitting_become_unknown_and_the_others_are_untouched()
    {
        // 三次新增帳號、三次凍結與一次開始提交各通知一次
        using var changes = new ChangeCounter(_fixture.Notifier);
        SendingFixture.Sent interrupted = await _fixture.SubmitAsync();
        await _fixture.StartAsync(interrupted.Submission);
        SendingFixture.Sent queued = await _fixture.SubmitAsync();
        SendingFixture.Sent scheduled = await _fixture.SubmitAsync(request => request with { Countdown = TimeSpan.FromSeconds(5) });
        await changes.WaitForCountAsync(7);

        int recovered = await _fixture.Service.RecoverInterruptedAsync(Token);

        Assert.Equal(1, recovered);
        await changes.WaitForCountAsync(8);
        OutboxEntry entry = (await _fixture.Outbox.GetAsync(interrupted.Submission, Token))!;
        Assert.Equal(SubmissionState.OutcomeUnknown, entry.State);
        Assert.Equal(SubmissionError.Interrupted, entry.LastError);
        Assert.Equal([SubmissionAction.Reconcile, SubmissionAction.ConfirmSent, SubmissionAction.Resend, SubmissionAction.ReturnToDraft], entry.Actions);
        Assert.Equal("queued", await _fixture.StateAsync(queued.Submission));
        Assert.Equal("scheduled", await _fixture.StateAsync(scheduled.Submission));
        Assert.Empty((await _fixture.Service.ReadStartableAsync(interrupted.Account, Token)).Ready);
    }

    [Fact]
    public async Task Recovery_without_interrupted_submissions_changes_nothing()
    {
        SendingFixture.Sent queued = await _fixture.SubmitAsync();

        Assert.Equal(0, await _fixture.Service.RecoverInterruptedAsync(Token));
        Assert.Equal("queued", await _fixture.StateAsync(queued.Submission));
    }
}
