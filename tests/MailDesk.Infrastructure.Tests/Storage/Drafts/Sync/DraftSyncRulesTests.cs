using MailDesk.Core.Accounts;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Drafts.Sync;

namespace MailDesk.Infrastructure.Tests.Storage.Drafts.Sync;

/// <summary>草稿同步的純規則：上傳的時機、失敗的分類與重試的間隔、伺服器上的變化的處理。</summary>
public sealed class DraftSyncRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 5)]
    [InlineData(3, 15)]
    [InlineData(4, 60)]
    [InlineData(12, 60)]
    public void Failures_are_retried_after_one_five_and_fifteen_minutes_and_then_every_hour(int attempts, int minutes) =>
        Assert.Equal(TimeSpan.FromMinutes(minutes), DraftSyncRules.RetryDelay(attempts));

    [Theory]
    [InlineData(MailErrorReason.ConnectionLost, DraftSyncFailureHandling.Account)]
    [InlineData(MailErrorReason.TimedOut, DraftSyncFailureHandling.Account)]
    [InlineData(MailErrorReason.ServerUnavailable, DraftSyncFailureHandling.Account)]
    [InlineData(MailErrorReason.TooManyConnections, DraftSyncFailureHandling.Account)]
    [InlineData(MailErrorReason.CredentialRejected, DraftSyncFailureHandling.Account)]
    [InlineData(MailErrorReason.ProtocolDisabled, DraftSyncFailureHandling.Account)]
    [InlineData(MailErrorReason.FolderMissing, DraftSyncFailureHandling.FolderMissing)]
    [InlineData(MailErrorReason.ServerFailure, DraftSyncFailureHandling.Retry)]
    [InlineData(MailErrorReason.AccessBlocked, DraftSyncFailureHandling.Retry)]
    [InlineData(MailErrorReason.CommandRejected, DraftSyncFailureHandling.Retry)]
    [InlineData(MailErrorReason.UnexpectedResponse, DraftSyncFailureHandling.Retry)]
    public void Network_and_authentication_failures_wait_for_the_account_and_other_failures_are_retried(MailErrorReason reason, DraftSyncFailureHandling expected) =>
        Assert.Equal(expected, DraftSyncRules.Classify(new MailError(reason, "TEST")));

    [Fact]
    public void A_closed_modified_draft_is_uploaded_at_once_and_an_open_one_after_thirty_quiet_seconds()
    {
        DraftSyncRow closed = Row() with { IsOpen = false, UpdatedAt = Now.ToUnixTimeMilliseconds() };
        DraftSyncRow open = Row() with { IsOpen = true, UpdatedAt = Now.ToUnixTimeMilliseconds() };

        Assert.True(DraftSyncRules.IsUploadDue(closed, Now));
        Assert.False(DraftSyncRules.IsUploadDue(open, Now));
        Assert.False(DraftSyncRules.IsUploadDue(open, Now + TimeSpan.FromSeconds(29)));
        Assert.True(DraftSyncRules.IsUploadDue(open, Now + DraftSyncRules.QuietPeriod));
    }

    [Fact]
    public void Pristine_synced_submitted_uploading_and_unsupported_drafts_are_not_uploaded()
    {
        Assert.False(DraftSyncRules.IsUploadDue(Row() with { Pristine = true }, Now));
        Assert.False(DraftSyncRules.IsUploadDue(Row() with { SyncedRevision = 4 }, Now));
        Assert.False(DraftSyncRules.IsUploadDue(Row() with { State = "submitted" }, Now));
        Assert.False(DraftSyncRules.IsUploadDue(Row() with { State = "discarded" }, Now));
        Assert.False(DraftSyncRules.IsUploadDue(Row() with { RemoteState = "uploading", UploadingRevision = 3 }, Now));
        Assert.False(DraftSyncRules.IsUploadDue(Row() with { RemoteState = "unsupported" }, Now));
        Assert.True(DraftSyncRules.IsUploadDue(Row() with { RemoteState = "synced", Record = new RecordedCopy(new FolderId(1), 1, 5, null) }, Now));
    }

    [Fact]
    public void A_failed_draft_is_uploaded_again_only_when_its_next_attempt_is_due()
    {
        DraftSyncRow failed = Row() with { RemoteState = "failed", Attempts = 1, NextAttemptAt = (Now + TimeSpan.FromMinutes(1)).ToUnixTimeMilliseconds() };

        Assert.False(DraftSyncRules.IsUploadDue(failed, Now));
        Assert.True(DraftSyncRules.IsUploadDue(failed, Now + TimeSpan.FromMinutes(1)));
    }

    [Theory]
    [InlineData(true, false, 1, RecordedCopyState.Present, ServerChangeAction.Adopt)]
    [InlineData(true, false, 2, RecordedCopyState.Gone, ServerChangeAction.Adopt)]
    [InlineData(false, false, 1, RecordedCopyState.Present, ServerChangeAction.Conflict)]
    [InlineData(true, true, 1, RecordedCopyState.Present, ServerChangeAction.Conflict)]
    [InlineData(false, true, 1, RecordedCopyState.Gone, ServerChangeAction.Conflict)]
    [InlineData(true, false, 0, RecordedCopyState.Gone, ServerChangeAction.DeleteLocal)]
    [InlineData(true, true, 0, RecordedCopyState.Gone, ServerChangeAction.ClearRecord)]
    [InlineData(false, false, 0, RecordedCopyState.Gone, ServerChangeAction.ClearRecord)]
    [InlineData(true, false, 0, RecordedCopyState.Invalid, ServerChangeAction.ClearRecord)]
    [InlineData(true, false, 0, RecordedCopyState.Present, ServerChangeAction.None)]
    [InlineData(true, false, 0, RecordedCopyState.Unknown, ServerChangeAction.None)]
    [InlineData(false, false, 0, RecordedCopyState.None, ServerChangeAction.None)]
    public void Another_clients_copy_is_adopted_only_by_a_synced_closed_draft_and_a_vanished_copy_deletes_only_a_synced_closed_draft(
        bool synced,
        bool open,
        int others,
        RecordedCopyState recorded,
        ServerChangeAction expected) =>
        Assert.Equal(expected, DraftSyncRules.Decide(synced, open, others, recorded));

    [Fact]
    public void A_copy_is_recorded_by_its_placement_or_by_its_gmail_message_id()
    {
        var copy = new ServerDraftCopy(new MessageId(1), new FolderId(4), 7, 21, null, 0);
        var gmail = new ServerDraftCopy(new MessageId(2), new FolderId(9), 1, 300, "1700000000000000001", 0);

        Assert.True(copy.IsRecordedBy(new RecordedCopy(new FolderId(4), 7, 21, null)));
        Assert.False(copy.IsRecordedBy(new RecordedCopy(new FolderId(4), 8, 21, null)));
        Assert.False(copy.IsRecordedBy(new RecordedCopy(new FolderId(4), 7, 22, null)));
        Assert.False(copy.IsRecordedBy(null));

        // 使用標籤的帳號：記錄可能來自草稿標籤的信箱（另一個 UID 空間），以 X-GM-MSGID 比對
        Assert.True(gmail.IsRecordedBy(new RecordedCopy(new FolderId(12), 5, 77, "1700000000000000001")));
        Assert.False(gmail.IsRecordedBy(new RecordedCopy(new FolderId(9), 1, 300, "1700000000000000002")));
    }

    private static DraftSyncRow Row() => new()
    {
        Id = new DraftId(1),
        Account = new AccountId(1),
        State = "editing",
        Header = "a@example.com",
        Revision = 4,
        SyncedRevision = 3,
        Pristine = false,
        IsOpen = false,
        UpdatedAt = Now.ToUnixTimeMilliseconds(),
        RemoteState = "local",
    };
}
