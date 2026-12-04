using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Sync;

namespace MailDesk.Infrastructure.Tests.Sync;

/// <summary>郵件操作的失敗分類：每一類錯誤在操作上得到的處理（維持等待、退避重試、換連線重試或失敗）。</summary>
public sealed class OperationFailurePolicyTests
{
    /// <summary>網路、伺服器暫時無法服務與連線數上限不計入操作的失敗，意圖留在日誌中等帳號恢復。</summary>
    public static TheoryData<MailErrorReason> LeftPending =>
    [
        MailErrorReason.Unreachable,
        MailErrorReason.ConnectionLost,
        MailErrorReason.TimedOut,
        MailErrorReason.ServerUnavailable,
        MailErrorReason.TooManyConnections,
    ];

    /// <summary>驗證、政策與憑證類的錯誤同樣不計入操作的失敗，由帳號的狀態處理。</summary>
    public static TheoryData<MailErrorReason> AccountLevel =>
    [
        MailErrorReason.CredentialRejected,
        MailErrorReason.AuthorizationRevoked,
        MailErrorReason.AuthorizationDenied,
        MailErrorReason.SecretUndecryptable,
        MailErrorReason.SecretMissing,
        MailErrorReason.ClientRegistrationInvalid,
        MailErrorReason.CertificateUntrusted,
        MailErrorReason.ProtocolDisabled,
        MailErrorReason.AppPasswordRequired,
        MailErrorReason.ScopeNotGranted,
    ];

    [Theory]
    [MemberData(nameof(LeftPending))]
    [MemberData(nameof(AccountLevel))]
    public void A_network_or_account_error_leaves_the_operation_pending_however_many_attempts_it_has_made(MailErrorReason reason)
    {
        Assert.Equal(OperationFailureAction.LeavePending, OperationFailurePolicy.Decide(new MailError(reason, "x"), 0).Action);
        Assert.Equal(OperationFailureAction.LeavePending, OperationFailurePolicy.Decide(new MailError(reason, "x"), 9).Action);
    }

    [Fact]
    public void A_server_bug_is_retried_three_times_with_a_backoff_and_then_fails()
    {
        MailError error = ImapErrorClassifier.ClassifyResponse(ImapOperation.Store, bad: false, ["SERVERBUG"]);

        Assert.Equal(OperationFailureAction.RetryWithBackoff, OperationFailurePolicy.Decide(error, 0).Action);
        Assert.Equal(OperationFailureAction.RetryWithBackoff, OperationFailurePolicy.Decide(error, 2).Action);
        OperationFailureDecision exhausted = OperationFailurePolicy.Decide(error, 3);
        Assert.Equal(OperationFailureAction.Fail, exhausted.Action);
        Assert.Equal(nameof(MailErrorReason.ServerFailure), exhausted.Failure.Reason);
    }

    [Fact]
    public void A_protocol_error_is_retried_once_on_a_new_connection_and_then_fails()
    {
        MailError error = ImapErrorClassifier.ClassifyResponse(ImapOperation.Move, bad: true, []);

        Assert.Equal(OperationFailureAction.RetryOnNewConnection, OperationFailurePolicy.Decide(error, 0).Action);
        Assert.Equal(OperationFailureAction.Fail, OperationFailurePolicy.Decide(error, 1).Action);
    }

    [Fact]
    public void A_missing_folder_fails_the_operation_and_schedules_a_folder_listing()
    {
        OperationFailureDecision decision = OperationFailurePolicy.Decide(
            ImapErrorClassifier.ClassifyResponse(ImapOperation.Move, bad: false, ["TRYCREATE"]),
            0);

        Assert.Equal(OperationFailureAction.Fail, decision.Action);
        Assert.True(decision.ListFolders);
        Assert.Equal(nameof(MailErrorReason.FolderMissing), decision.Failure.Reason);
    }

    [Fact]
    public void No_permission_or_a_read_only_folder_fails_the_operation_without_a_retry()
    {
        OperationFailureDecision denied = OperationFailurePolicy.Decide(
            ImapErrorClassifier.ClassifyResponse(ImapOperation.Store, bad: false, ["NOPERM"]),
            0);
        OperationFailureDecision readOnly = OperationFailurePolicy.Decide(new MailError(MailErrorReason.AccessBlocked, "SELECT [READ-ONLY]"), 0);

        Assert.Equal(OperationFailureAction.Fail, denied.Action);
        Assert.Equal(OperationReasons.FolderReadOnly, denied.Failure.Reason);
        Assert.Equal(OperationFailureAction.Fail, readOnly.Action);
        Assert.Equal(OperationReasons.FolderReadOnly, readOnly.Failure.Reason);
        Assert.False(denied.ListFolders);
    }

    [Fact]
    public void Running_out_of_space_fails_the_operation_without_a_retry()
    {
        OperationFailureDecision decision = OperationFailurePolicy.Decide(
            ImapErrorClassifier.ClassifyResponse(ImapOperation.Copy, bad: false, ["OVERQUOTA"]),
            0);

        Assert.Equal(OperationFailureAction.Fail, decision.Action);
        Assert.Equal(OperationReasons.OverQuota, decision.Failure.Reason);
    }

    [Fact]
    public void A_recreated_folder_and_a_server_without_the_needed_extension_fail_the_operation()
    {
        Assert.Equal(OperationFailureAction.Fail, OperationFailurePolicy.FolderRecreated.Action);
        Assert.Equal(OperationReasons.FolderRecreated, OperationFailurePolicy.FolderRecreated.Failure.Reason);
        Assert.Equal(OperationReasons.UnknownResultAfterFolderRecreated, OperationFailurePolicy.UnknownResultAfterFolderRecreated.Failure.Reason);

        OperationFailureDecision unsupported = OperationFailurePolicy.NotSupported("MOVE or UIDPLUS");
        Assert.Equal(OperationFailureAction.Fail, unsupported.Action);
        Assert.Equal(OperationReasons.NotSupported, unsupported.Failure.Reason);
        Assert.Equal("MOVE or UIDPLUS", unsupported.Failure.Code);
    }
}
