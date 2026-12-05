using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Tests.Sending;

/// <summary>寄送的日誌只記錄識別碼、狀態、事件與原因，不記錄位址、主旨與伺服器回應。</summary>
public sealed class SubmissionLoggingTests : IDisposable
{
    private readonly RecordingLogger<SubmissionStore> _logger = new();
    private readonly SendingFixture _fixture;

    public SubmissionLoggingTests()
    {
        _fixture = new SendingFixture(_logger);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Transitions_are_logged_without_addresses_subjects_or_server_responses()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync(request => request with { Countdown = TimeSpan.FromSeconds(5) });
        await _fixture.FireScheduleAsync(sent.Submission);
        await _fixture.StartAsync(sent.Submission);
        await _fixture.Service.RecordResultAsync(
            sent.Submission,
            new SubmissionPermanentFailure(
                SubmissionAttentionReason.RecipientsRejected,
                new SubmissionError("Server", "RecipientRejected", "RCPT 550"),
                [new RejectedRecipient("bob@example.org", "550", "<bob@example.org> no such mailbox")],
                "550 <bob@example.org> no such mailbox"));
        await _fixture.Service.ReturnToDraftAsync(sent.Submission, Token);

        IReadOnlyList<LogEntry> entries = _logger.Entries;
        Assert.Contains(entries, entry => entry.Level == LogLevel.Information && entry.Message.Contains("RecipientsRejected", StringComparison.Ordinal));
        Assert.All(entries, entry =>
        {
            Assert.DoesNotContain("@", entry.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("Quarterly report", entry.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("no such mailbox", entry.Message, StringComparison.Ordinal);
        });
    }
}
