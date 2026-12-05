using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Sending.SentCopy;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Sending.SentCopy;

/// <summary>
/// 寄件副本的持久化轉換：每一步都以目前的寄件副本狀態為條件、只寫寄件副本的欄位，提交的狀態始終是已接受；
/// 明確失敗依次數重試再失敗、只有失敗的寄件副本可以重試副本；自己附加的副本記下重複副本的期限。
/// </summary>
public sealed class SentCopyStoreTests : IDisposable
{
    private readonly SendingFixture _fixture = new();
    private readonly SentCopyStore _store;

    public SentCopyStoreTests()
    {
        _store = new SentCopyStore(_fixture.Notifier, _fixture.Time, NullLogger<SentCopyStore>.Instance);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task A_sent_copy_found_by_the_check_is_done_without_a_duplicate_window()
    {
        (SubmissionId submission, FolderId sent) = await AcceptedAsync();

        Assert.True(await _fixture.WriteAsync(t => _store.BeginCheck(t, submission, SentCopyState.Pending)));
        Assert.True(await _fixture.WriteAsync(t => _store.RecordFound(t, submission, SentCopyState.Checking, new FoundSentCopy(sent, 9, 4))));

        Assert.Equal(("done", sent.Value, 9L, 4L, (long?)null), await CopyAsync(submission));
        Assert.Equal("accepted", await _fixture.StateAsync(submission));
    }

    [Fact]
    public async Task An_appended_copy_records_its_uid_and_the_ten_minute_duplicate_window()
    {
        (SubmissionId submission, FolderId sent) = await AcceptedAsync();
        await _fixture.WriteAsync(t => _store.BeginCheck(t, submission, SentCopyState.Pending));

        Assert.True(await _fixture.WriteAsync(t => _store.BeginAppend(t, submission, SentCopyState.Checking)));
        Assert.Equal("appending", (await CopyAsync(submission)).State);
        DateTimeOffset until = _fixture.Time.Now + SentCopyRules.DuplicateWindow;
        Assert.True(await _fixture.WriteAsync(t => _store.RecordAppended(t, submission, new FoundSentCopy(sent, 9, 5), until)));

        Assert.Equal(("done", sent.Value, 9L, 5L, (long?)until.ToUnixTimeMilliseconds()), await CopyAsync(submission));
        Assert.Equal("accepted", await _fixture.StateAsync(submission));
    }

    [Fact]
    public async Task A_lost_append_reply_becomes_unknown_and_is_checked_before_appending_again()
    {
        (SubmissionId submission, FolderId sent) = await AcceptedAsync();
        await _fixture.WriteAsync(t => _store.BeginCheck(t, submission, SentCopyState.Pending));
        await _fixture.WriteAsync(t => _store.BeginAppend(t, submission, SentCopyState.Checking));

        Assert.True(await _fixture.WriteAsync(t => _store.RecordAppendOutcomeUnknown(t, submission)));
        Assert.Equal("unknown", (await CopyAsync(submission)).State);

        // 結果不明不能直接再附加以外的事：不能重新等待、不能直接記為附加成功
        Assert.False(await _fixture.WriteAsync(t => _store.BeginCheck(t, submission, SentCopyState.OutcomeUnknown)));
        Assert.False(await _fixture.WriteAsync(t => _store.RecordAppended(t, submission, new FoundSentCopy(sent, 9, 6), null)));
        Assert.True(await _fixture.WriteAsync(t => _store.RecordFound(t, submission, SentCopyState.OutcomeUnknown, new FoundSentCopy(sent, 9, 6))));
        Assert.Equal("done", (await CopyAsync(submission)).State);
    }

    [Fact]
    public async Task Explicit_failures_retry_after_one_five_and_fifteen_minutes_and_the_fourth_fails_the_copy()
    {
        (SubmissionId submission, _) = await AcceptedAsync();
        var error = new SubmissionError("Server", "FolderMissing", null);
        long[] delays = [1, 5, 15];

        for (int failures = 0; failures < 3; failures++)
        {
            await _fixture.WriteAsync(t => _store.BeginCheck(t, submission, SentCopyState.Pending));
            int counted = failures;
            Assert.Equal(SentCopyState.Pending, await _fixture.WriteAsync(t => _store.RecordFailure(t, submission, SentCopyState.Checking, counted, error)));
            (long attempts, long? next) = (await _fixture.QueryAsync<(long, long?)>("SELECT copy_attempts, copy_next_attempt_at FROM submission")).Single();
            Assert.Equal(failures + 1, attempts);
            Assert.Equal((_fixture.Time.Now + TimeSpan.FromMinutes(delays[failures])).ToUnixTimeMilliseconds(), next);
        }

        await _fixture.WriteAsync(t => _store.BeginCheck(t, submission, SentCopyState.Pending));
        Assert.Equal(SentCopyState.Failed, await _fixture.WriteAsync(t => _store.RecordFailure(t, submission, SentCopyState.Checking, 3, error)));

        OutboxEntry entry = (await _fixture.Outbox.GetAsync(submission, Token))!;
        Assert.Equal(new SentCopyStatus(SentCopyPolicy.CheckThenAppend, SentCopyState.Failed, new SubmissionError("Server", "FolderMissing", null)), entry.Copy);
        Assert.Equal(SubmissionState.Accepted, entry.State);
        Assert.Equal([SubmissionAction.RetryCopy], entry.Actions);
    }

    [Fact]
    public async Task A_missing_sent_folder_fails_the_copy_at_once()
    {
        (SubmissionId submission, _) = await AcceptedAsync();

        Assert.True(await _fixture.WriteAsync(t => _store.RecordCannotSave(t, submission, SentCopyState.Pending, new SubmissionError(null, SentCopyReasons.NoSentFolder, null))));

        OutboxEntry entry = (await _fixture.Outbox.GetAsync(submission, Token))!;
        Assert.Equal(SentCopyState.Failed, entry.Copy.State);
        Assert.Equal(new SubmissionError(null, SentCopyReasons.NoSentFolder, null), entry.Copy.LastError);
    }

    [Fact]
    public async Task An_account_level_append_refusal_returns_to_waiting_without_counting()
    {
        (SubmissionId submission, _) = await AcceptedAsync();
        await _fixture.WriteAsync(t => _store.BeginCheck(t, submission, SentCopyState.Pending));
        await _fixture.WriteAsync(t => _store.BeginAppend(t, submission, SentCopyState.Checking));

        Assert.True(await _fixture.WriteAsync(t => _store.AbandonAppend(t, submission)));

        (string state, long attempts, long? next) = (await _fixture.QueryAsync<(string, long, long?)>("SELECT copy_state, copy_attempts, copy_next_attempt_at FROM submission")).Single();
        Assert.Equal(("pending", 0L, (long?)null), (state, attempts, next));
    }

    [Fact]
    public async Task A_transition_from_a_stale_state_writes_nothing()
    {
        (SubmissionId submission, FolderId sent) = await AcceptedAsync();

        Assert.False(await _fixture.WriteAsync(t => _store.BeginAppend(t, submission, SentCopyState.Pending)));
        Assert.False(await _fixture.WriteAsync(t => _store.RecordFound(t, submission, SentCopyState.Checking, new FoundSentCopy(sent, 1, 1))));
        Assert.False(await _fixture.WriteAsync(t => _store.AbandonAppend(t, submission)));
        Assert.Equal("pending", (await CopyAsync(submission)).State);
    }

    [Fact]
    public async Task A_sent_copy_never_moves_before_the_submission_is_accepted()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();

        Assert.False(await _fixture.WriteAsync(t => _store.BeginCheck(t, sent.Submission, SentCopyState.Pending)));
        Assert.False(await _fixture.WriteAsync(t => _store.BeginCheck(t, sent.Submission, SentCopyState.NotStarted)));
        Assert.Equal(("queued", "not_started"), (await _fixture.QueryAsync<(string, string)>("SELECT state, copy_state FROM submission")).Single());
    }

    [Fact]
    public async Task Replacing_a_deleted_duplicate_points_the_copy_to_the_one_that_remains_and_ends_the_window()
    {
        (SubmissionId submission, FolderId sent) = await AcceptedAsync();
        await _fixture.WriteAsync(t => _store.BeginCheck(t, submission, SentCopyState.Pending));
        await _fixture.WriteAsync(t => _store.BeginAppend(t, submission, SentCopyState.Checking));
        var own = new FoundSentCopy(sent, 9, 5);
        await _fixture.WriteAsync(t => _store.RecordAppended(t, submission, own, _fixture.Time.Now + SentCopyRules.DuplicateWindow));

        Assert.False(await _fixture.WriteAsync(t => _store.ReplaceDuplicate(t, submission, new FoundSentCopy(sent, 9, 99), new FoundSentCopy(sent, 9, 6))));
        Assert.True(await _fixture.WriteAsync(t => _store.ReplaceDuplicate(t, submission, own, new FoundSentCopy(sent, 9, 6))));

        Assert.Equal(("done", sent.Value, 9L, 6L, (long?)null), await CopyAsync(submission));
    }

    [Fact]
    public async Task Duplicate_candidates_are_own_copies_within_the_window_with_another_confirmed_copy_of_the_same_message()
    {
        (SubmissionId submission, FolderId sent) = await AcceptedAsync();
        await _fixture.WriteAsync(t => _store.BeginCheck(t, submission, SentCopyState.Pending));
        await _fixture.WriteAsync(t => _store.BeginAppend(t, submission, SentCopyState.Checking));
        var own = new FoundSentCopy(sent, 9, 5);
        await _fixture.WriteAsync(t => _store.RecordAppended(t, submission, own, _fixture.Time.Now + SentCopyRules.DuplicateWindow));
        AccountId account = await AccountOfAsync(submission);

        // 只有自己的那一份：不是候選
        await PlaceAsync(account, sent, 5);
        Assert.Empty(await CandidatesAsync(account));

        // 伺服器另外保存的一份出現了
        await PlaceAsync(account, sent, 7);
        AppendedSentCopy candidate = Assert.Single(await CandidatesAsync(account));
        Assert.Equal(new AppendedSentCopy(submission, "abcdefghijklmnopqrstuvwxyz@example.com", own), candidate);

        // 期限過了就不再找
        _fixture.Time.Advance(SentCopyRules.DuplicateWindow);
        Assert.Empty(await CandidatesAsync(account));
    }

    /// <summary>一般 IMAP 帳號的一筆已接受寄送（寄件副本等待中）與帳號的寄件備份資料夾。</summary>
    private async Task<(SubmissionId Submission, FolderId Sent)> AcceptedAsync()
    {
        SendingFixture.Sent sent = await _fixture.SubmitAsync();
        FolderId folder = await _fixture.WriteAsync(t => _fixture.Mail.UpsertCollection(t, sent.Account, CollectionKind.Folder, "Sent", "/", CollectionRole.Sent));
        await _fixture.StartAsync(sent.Submission);
        await _fixture.Service.RecordResultAsync(sent.Submission, new SubmissionAccepted(null));
        return (sent.Submission, folder);
    }

    private async Task<AccountId> AccountOfAsync(SubmissionId submission) =>
        new(await _fixture.ScalarAsync<long>("SELECT account_id FROM submission WHERE id = @id", new { id = submission.Value }));

    /// <summary>同步在寄件備份看到快照的 Message-ID 的一份副本。</summary>
    private Task PlaceAsync(AccountId account, FolderId folder, uint uid) =>
        _fixture.WriteAsync(t =>
        {
            StoredMessage stored = _fixture.Mail.WriteMessage(t, account, TestMail.Message("<abcdefghijklmnopqrstuvwxyz@example.com>", from: "me@example.com"));
            _fixture.Mail.UpsertPlacement(t, stored.Id, folder, 9, uid, PlacementFlagSet.Seen);
        });

    private Task<IReadOnlyList<AppendedSentCopy>> CandidatesAsync(AccountId account) =>
        _fixture.Reader.ReadAsync((connection, transaction) => SentCopyStore.ReadDuplicateCandidates(connection, transaction, account, _fixture.Time.Now), Token);

    private async Task<(string State, long? Folder, long? Epoch, long? Uid, long? DedupeUntil)> CopyAsync(SubmissionId submission) =>
        (await _fixture.QueryAsync<(string, long?, long?, long?, long?)>(
            "SELECT copy_state, copy_folder_id, copy_uid_validity, copy_uid, copy_dedupe_until FROM submission WHERE id = @id",
            new { id = submission.Value })).Single();
}
