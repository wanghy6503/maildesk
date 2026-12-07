using MailDesk.Core.Mailbox;
using MailDesk.Core.Restore;
using MailDesk.Infrastructure.Restore;
using MailDesk.Infrastructure.Tests.Sending;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Restore;

/// <summary>
/// 還原核對：摘要（暫停、待核對的待寄數、還沒送出的郵件操作數）；恢復時捨棄或保留郵件操作與解除暫停在同一個交易中，
/// 捨棄的操作的本機效果消失；寫入失敗時操作與暫停都不變。
/// </summary>
public sealed class RestoreReviewServiceTests : IDisposable
{
    private readonly RestoreFixture _fixture = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task The_summary_counts_the_held_submissions_and_the_unfinished_operations()
    {
        SendingFixture.Sent first = await _fixture.Sending.SubmitAsync();
        await _fixture.Sending.SubmitAsync(request => request with { Countdown = TimeSpan.FromSeconds(10) });
        (MessageId message, FolderId inbox, long uid) = await _fixture.InboxMessageAsync(first.Account, "<pending@example.com>");
        await _fixture.MarkReadAsync(first.Account, message, inbox, uid);
        long failed = await _fixture.MarkReadAsync(first.Account, message, inbox, uid);
        await _fixture.ExecuteAsync("UPDATE operation SET state = 'failed', finished_at = 1 WHERE id = @id", new { id = failed });
        _fixture.Apply();

        RestoreReviewService review = _fixture.Review(_fixture.LoadHold());
        RestoreReviewSummary summary = await review.ReadSummaryAsync(Token);

        Assert.True(summary.Hold.IsHeld);
        Assert.Equal(RestoreFixture.Origin, summary.Hold.Origin);
        Assert.Equal(2, summary.HeldSubmissions);
        Assert.Equal(1, summary.UnfinishedOperations);
    }

    [Fact]
    public async Task A_profile_that_was_not_restored_has_nothing_to_review_and_cannot_be_resumed()
    {
        RestoreReviewService review = _fixture.Review(_fixture.LoadHold());

        RestoreReviewSummary summary = await review.ReadSummaryAsync(Token);
        bool resumed = await review.ResumeAsync(RestoreOperationsChoice.Discard, Token);

        Assert.Equal(new RestoreReviewSummary(RestoreHoldState.NotRestored, 0, 0), summary);
        Assert.False(resumed);
        Assert.Null(await _fixture.HoldRowAsync());
    }

    [Fact]
    public async Task Discarding_cancels_the_unfinished_operations_with_the_release_and_the_display_returns_to_the_server_state()
    {
        AccountSetup setup = await SetupAsync();
        Assert.False(await _fixture.IsUnreadAsync(setup.Message));
        StoredRestoreHold hold = _fixture.LoadHold();
        RestoreReviewService review = _fixture.Review(hold);
        int changed = 0;
        review.Changed += (_, _) => Interlocked.Increment(ref changed);

        bool resumed = await review.ResumeAsync(RestoreOperationsChoice.Discard, Token);

        Assert.True(resumed);
        Assert.False(hold.IsHeld);
        Assert.NotNull((await _fixture.HoldRowAsync())?.Released);
        Assert.Equal("cancelled", await _fixture.OperationStateAsync(setup.Pending));
        Assert.Equal("failed", await _fixture.OperationStateAsync(setup.Failed));
        Assert.True(await _fixture.IsUnreadAsync(setup.Message));
        Assert.Equal(0, (await review.ReadSummaryAsync(Token)).UnfinishedOperations);
        Assert.True(changed > 0);
    }

    [Fact]
    public async Task Keeping_leaves_the_operations_waiting_to_be_sent_after_the_release()
    {
        AccountSetup setup = await SetupAsync();
        StoredRestoreHold hold = _fixture.LoadHold();
        RestoreReviewService review = _fixture.Review(hold);

        bool resumed = await review.ResumeAsync(RestoreOperationsChoice.Keep, Token);

        Assert.True(resumed);
        Assert.False(hold.IsHeld);
        Assert.Equal("pending", await _fixture.OperationStateAsync(setup.Pending));
        Assert.False(await _fixture.IsUnreadAsync(setup.Message));
        Assert.Equal(1, (await review.ReadSummaryAsync(Token)).UnfinishedOperations);
    }

    [Fact]
    public async Task Resuming_does_not_send_or_change_the_held_submissions()
    {
        SendingFixture.Sent queued = await _fixture.Sending.SubmitAsync();
        _fixture.Apply();
        RestoreReviewService review = _fixture.Review(_fixture.LoadHold());

        await review.ResumeAsync(RestoreOperationsChoice.Discard, Token);

        Assert.Equal(("attention", "restored", (long?)null), await _fixture.SubmissionAsync(queued.Submission));
        Assert.Equal(1, (await review.ReadSummaryAsync(Token)).HeldSubmissions);
    }

    [Fact]
    public async Task A_release_that_cannot_be_saved_discards_nothing_and_stays_held()
    {
        AccountSetup setup = await SetupAsync();
        StoredRestoreHold hold = _fixture.LoadHold();
        RestoreReviewService review = _fixture.Review(hold);
        await _fixture.ExecuteAsync(
            "CREATE TRIGGER fail_release BEFORE UPDATE ON restore_hold BEGIN SELECT RAISE(ABORT, 'release fails on purpose'); END;");

        await Assert.ThrowsAsync<SqliteException>(() => review.ResumeAsync(RestoreOperationsChoice.Discard, Token));

        Assert.True(hold.IsHeld);
        Assert.Equal("pending", await _fixture.OperationStateAsync(setup.Pending));
        Assert.False(await _fixture.IsUnreadAsync(setup.Message));
    }

    [Fact]
    public async Task Resuming_twice_releases_once()
    {
        await SetupAsync();
        StoredRestoreHold hold = _fixture.LoadHold();
        RestoreReviewService review = _fixture.Review(hold);
        await review.ResumeAsync(RestoreOperationsChoice.Keep, Token);
        long? releasedAt = (await _fixture.HoldRowAsync())?.Released;
        _fixture.Time.Advance(TimeSpan.FromMinutes(5));

        bool again = await review.ResumeAsync(RestoreOperationsChoice.Discard, Token);

        Assert.False(again);
        Assert.Equal(releasedAt, (await _fixture.HoldRowAsync())?.Released);
    }

    /// <summary>
    /// 備份之前的狀態：一封未讀郵件，一個等待中的「標為已讀」（本機已顯示為已讀）與一個失敗的操作，之後還原。
    /// </summary>
    private async Task<AccountSetup> SetupAsync()
    {
        AccountId account = await _fixture.Sending.AddAccountAsync();
        (MessageId message, FolderId inbox, long uid) = await _fixture.InboxMessageAsync(account, "<unread@example.com>");
        long pending = await _fixture.MarkReadAsync(account, message, inbox, uid);
        (MessageId other, _, long otherUid) = await _fixture.InboxMessageAsync(account, "<other@example.com>", uid: 2);
        long failed = await _fixture.MarkReadAsync(account, other, inbox, otherUid);
        await _fixture.ExecuteAsync("UPDATE operation SET state = 'failed', finished_at = 1 WHERE id = @id", new { id = failed });
        _fixture.Apply();
        return new AccountSetup(message, pending, failed);
    }

    private sealed record AccountSetup(MessageId Message, long Pending, long Failed);
}
