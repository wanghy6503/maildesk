using MailDesk.Core.Ai.Reading;
using MailDesk.Infrastructure.Ai.Triage;
using MailDesk.Infrastructure.Tests.Ai.Triage;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Restore;

/// <summary>
/// 智慧整理（背景 AI）的閘門：還原後的暫停中等待的郵件不送給模型、留在等待中；解除時背景的處理被喚醒並處理它們。
/// </summary>
public sealed class SmartTriageRestoreGateTests : IDisposable
{
    private readonly SmartTriageFixture _triage = new();

    private static CancellationToken Token => SmartTriageFixture.Token;

    public void Dispose() => _triage.Dispose();

    [Fact]
    public async Task While_held_no_message_is_sent_to_the_model_and_the_release_processes_the_waiting_ones()
    {
        _triage.AddLocalModel();
        TriageMailbox mailbox = await _triage.MailboxAsync();
        _triage.Enable(mailbox);
        _triage.Adapter.Default = SmartTriageFixture.Triaged("Alice asks for the budget review");
        TriageMessage message = await _triage.DeliverAsync(mailbox, "Budget review", "Could you review the budget?");
        var hold = new TestRestoreHold();
        using SmartTriageWorker worker = Worker(hold);

        Assert.Equal(0, await worker.ProcessPendingAsync(Token));
        await worker.StartAsync(Token);
        await Task.Delay(300, Token);

        Assert.Empty(_triage.Adapter.Calls);
        Assert.Equal("pending", _triage.Row(message)?.State);

        hold.Release(_triage.Clock.GetUtcNow());

        DateTime deadline = DateTime.UtcNow + StorageScratch.Timeout;
        while (_triage.Row(message)?.State != "done")
        {
            Assert.True(DateTime.UtcNow < deadline, "Smart triage did not run after the release.");
            await Task.Delay(20, Token);
        }

        Assert.Single(_triage.Adapter.Calls);
        await worker.StopAsync(Token);
    }

    private SmartTriageWorker Worker(TestRestoreHold hold) => new(
        _triage.Gateway,
        _triage.TriageSettings,
        _triage.Triage,
        _triage.Recorder,
        _triage.Writer,
        _triage.Content,
        _triage.Inputs,
        () => AiOutputLanguage.English,
        _triage.Clock,
        NullLogger<SmartTriageWorker>.Instance,
        hold);
}
