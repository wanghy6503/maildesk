using MailDesk.Core.Compose;
using MailDesk.Core.Reminders;
using MailDesk.Core.Sending.Freezing;
using MailDesk.Infrastructure.Tests.Compose;
using MailDesk.Infrastructure.Tests.Sending.Freezing;

namespace MailDesk.Infrastructure.Tests.Reminders;

/// <summary>凍結在同一個交易中記錄撰寫時的提醒：寄出的郵件的 Message-ID 與期限的指定，還沒有生效。</summary>
public sealed class ReminderFreezeTests : IAsyncDisposable
{
    private readonly FreezeFixture _fixture = new();

    private static CancellationToken Token => ComposeFixture.Token;

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    [Fact]
    public async Task Freezing_with_a_reminder_records_the_request_for_the_new_submission()
    {
        ComposeAccount account = await _fixture.Compose.AccountAsync();
        DraftId draft = await _fixture.DraftAsync(account.Identity, "Proposal");

        SendFreezeResult result = await _fixture.Freezer.FreezeAsync(
            new SendFreezeRequest(draft, 2) { Countdown = TimeSpan.FromSeconds(5), Reminder = ReminderRequest.After(TimeSpan.FromDays(3)) },
            Token);

        Assert.True(result.Succeeded);
        RequestRow row = Assert.Single(_fixture.Compose.Query<RequestRow>(
            "SELECT submission_id AS Submission, header_message_id AS MessageId, delay_ms AS DelayMs, due_at AS DueAt, accepted_at AS AcceptedAt FROM reminder_request"));
        Assert.Equal(result.Submission!.Value.Value, row.Submission);
        Assert.Equal(_fixture.Submission(result.Submission.Value).HeaderMessageId, row.MessageId);
        Assert.Equal((long)TimeSpan.FromDays(3).TotalMilliseconds, row.DelayMs);
        Assert.Null(row.DueAt);
        Assert.Null(row.AcceptedAt);
    }

    [Fact]
    public async Task Freezing_without_a_reminder_records_nothing()
    {
        ComposeAccount account = await _fixture.Compose.AccountAsync();
        DraftId draft = await _fixture.DraftAsync(account.Identity, "Proposal");

        Assert.True((await _fixture.Freezer.FreezeAsync(new SendFreezeRequest(draft, 2), Token)).Succeeded);

        Assert.Equal(0L, _fixture.Compose.Scalar<long>("SELECT count(*) FROM reminder_request"));
    }

#pragma warning disable CA1812 // 由 Dapper 以反射建立
    private sealed record RequestRow
    {
        public long Submission { get; init; }

        public string MessageId { get; init; } = string.Empty;

        public long? DelayMs { get; init; }

        public long? DueAt { get; init; }

        public long? AcceptedAt { get; init; }
    }
#pragma warning restore CA1812
}
