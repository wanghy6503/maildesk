using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Sending.Transport;
using MailDesk.Infrastructure.Tests.Sending.Transport;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Restore;

/// <summary>
/// 寄送的閘門：還原後的暫停中，待送出的寄送（例如暫停中使用者寄出的新郵件）不開始提交，傳輸一次也不被呼叫；
/// 解除時工作者被喚醒並提交。不是由還原建立的設定檔照常提交。
/// </summary>
public sealed class SendingWorkerRestoreGateTests : IAsyncDisposable
{
    private readonly WorkerFixture _fixture = new();
    private SendingWorker? _worker;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        if (_worker is not null)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _worker.StopAsync(timeout.Token);
            await _worker.DisposeAsync();
        }

        await _fixture.DisposeAsync();
    }

    [Fact]
    public async Task While_held_a_queued_submission_is_not_submitted_and_the_release_submits_it()
    {
        var hold = new TestRestoreHold();
        await StartWorkerAsync(hold);
        SubmissionId queued = await _fixture.SubmitAsync(await _fixture.AddAccountAsync("me@example.com"));

        await Eventually.Settle();
        Assert.Empty(_fixture.Transport.Calls);
        Assert.Equal("queued", await _fixture.StateAsync(queued));

        hold.Release(_fixture.Time.GetUtcNow());

        await _fixture.WaitForStateAsync(queued, "accepted");
        Assert.Single(_fixture.Transport.Calls);
    }

    [Fact]
    public async Task A_profile_that_was_not_restored_submits_as_before()
    {
        await StartWorkerAsync(new TestRestoreHold(held: false));
        SubmissionId queued = await _fixture.SubmitAsync(await _fixture.AddAccountAsync("me@example.com"));

        await _fixture.WaitForStateAsync(queued, "accepted");
        Assert.Single(_fixture.Transport.Calls);
    }

    [Fact]
    public async Task Stopping_the_worker_stops_listening_for_the_release()
    {
        var hold = new TestRestoreHold();
        await StartWorkerAsync(hold);
        Assert.Equal(1, hold.Subscribers);

        await _worker!.StopAsync(Token);

        Assert.Equal(0, hold.Subscribers);
    }

    private async Task StartWorkerAsync(TestRestoreHold hold)
    {
        _worker = new SendingWorker(
            _fixture.Service,
            _fixture.Notifier,
            _fixture.Transport,
            _fixture.Settings,
            _fixture.Reader,
            _fixture.Network,
            _fixture.Accounts,
            null,
            _fixture.Time,
            NullLogger<SendingWorker>.Instance,
            hold);
        await _worker.StartAsync(Token);
    }
}
