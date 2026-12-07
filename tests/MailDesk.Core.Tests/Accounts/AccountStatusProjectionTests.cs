using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;

namespace MailDesk.Core.Tests.Accounts;

public sealed class AccountStatusProjectionTests
{
    private static readonly AccountId Account = new(7);

    private static readonly DateTimeOffset At = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private static readonly ServerCertificateInfo Certificate = new(
        "CN=imap.example.com",
        "CN=imap.example.com",
        At.AddDays(-1),
        At.AddDays(30),
        new string('a', 64),
        CertificateProblems.ChainInvalid);

    /// <summary>每個狀態與原因的說明資源鍵與動作；原因為 <see langword="null"/> 表示狀態沒有附錯誤。</summary>
    public static TheoryData<AccountSyncState, MailErrorReason?, string, AccountAction[]> Table => new()
    {
        { AccountSyncState.Disabled, null, "AccountStatus_Disabled", [AccountAction.Enable] },
        { AccountSyncState.NeedsSetup, null, "AccountStatus_NeedsSetup_SettingsUnusable", [AccountAction.Reconfigure] },
        { AccountSyncState.NeedsSetup, MailErrorReason.SecretMissing, "AccountStatus_NeedsSetup_SecretMissing", [AccountAction.Reconfigure] },
        { AccountSyncState.NeedsSetup, MailErrorReason.ClientRegistrationInvalid, "AccountStatus_NeedsSetup_ClientRegistrationInvalid", [AccountAction.Reconfigure] },
        { AccountSyncState.NeedsSetup, MailErrorReason.ServerFailure, "AccountStatus_NeedsSetup", [AccountAction.Reconfigure] },
        { AccountSyncState.NeedsReauthorization, MailErrorReason.CredentialRejected, "AccountStatus_NeedsReauthorization_CredentialRejected", [AccountAction.SignInAgain] },
        { AccountSyncState.NeedsReauthorization, MailErrorReason.AuthorizationRevoked, "AccountStatus_NeedsReauthorization_AuthorizationRevoked", [AccountAction.SignInAgain] },
        { AccountSyncState.NeedsReauthorization, MailErrorReason.SecretUndecryptable, "AccountStatus_NeedsReauthorization_SecretUndecryptable", [AccountAction.SignInAgain] },
        { AccountSyncState.NeedsReauthorization, null, "AccountStatus_NeedsReauthorization", [AccountAction.SignInAgain] },
        { AccountSyncState.NeedsAttention, MailErrorReason.CertificateUntrusted, "AccountStatus_NeedsAttention_CertificateUntrusted", [AccountAction.ViewCertificate] },
        { AccountSyncState.NeedsAttention, MailErrorReason.ProtocolDisabled, "AccountStatus_NeedsAttention_ProtocolDisabled", [AccountAction.ShowHelp, AccountAction.Retry] },
        { AccountSyncState.NeedsAttention, MailErrorReason.AccessBlocked, "AccountStatus_NeedsAttention_AccessBlocked", [AccountAction.ShowHelp, AccountAction.Retry] },
        { AccountSyncState.NeedsAttention, MailErrorReason.AuthorizationDenied, "AccountStatus_NeedsAttention_AuthorizationDenied", [AccountAction.ShowHelp, AccountAction.Retry] },
        { AccountSyncState.NeedsAttention, MailErrorReason.AppPasswordRequired, "AccountStatus_NeedsAttention_AppPasswordRequired", [AccountAction.ShowHelp, AccountAction.SignInAgain] },
        { AccountSyncState.NeedsAttention, MailErrorReason.ScopeNotGranted, "AccountStatus_NeedsAttention_ScopeNotGranted", [AccountAction.ShowHelp, AccountAction.SignInAgain] },
        { AccountSyncState.NeedsAttention, MailErrorReason.ServerFailure, "AccountStatus_NeedsAttention", [AccountAction.Retry] },
        { AccountSyncState.NeedsAttention, MailErrorReason.UnexpectedResponse, "AccountStatus_NeedsAttention", [AccountAction.Retry] },
        { AccountSyncState.NeedsAttention, MailErrorReason.CommandRejected, "AccountStatus_NeedsAttention", [AccountAction.Retry] },
        { AccountSyncState.Connecting, null, "AccountStatus_Connecting", [] },
        { AccountSyncState.Syncing, null, "AccountStatus_Syncing", [] },
        { AccountSyncState.Synced, null, "AccountStatus_Synced", [AccountAction.SyncNow] },
        { AccountSyncState.Offline, MailErrorReason.Unreachable, "AccountStatus_Offline_ConnectionFailed", [AccountAction.Retry] },
        { AccountSyncState.Offline, MailErrorReason.ConnectionLost, "AccountStatus_Offline_ConnectionFailed", [AccountAction.Retry] },
        { AccountSyncState.Offline, MailErrorReason.TimedOut, "AccountStatus_Offline_ConnectionFailed", [AccountAction.Retry] },
        { AccountSyncState.Offline, MailErrorReason.ServerUnavailable, "AccountStatus_Offline_ServerUnavailable", [AccountAction.Retry] },
        { AccountSyncState.Offline, MailErrorReason.TooManyConnections, "AccountStatus_Offline_TooManyConnections", [AccountAction.Retry] },
        { AccountSyncState.Offline, MailErrorReason.CredentialRejected, "AccountStatus_Offline_CredentialRejected", [AccountAction.Retry] },
        { AccountSyncState.Offline, MailErrorReason.ServerFailure, "AccountStatus_Offline", [AccountAction.Retry] },
        { AccountSyncState.RestoreHeld, null, "AccountStatus_RestoreHeld", [] },
    };

    [Theory]
    [MemberData(nameof(Table))]
    public void Each_state_and_reason_maps_to_its_message_key_and_actions(AccountSyncState state, MailErrorReason? reason, string messageKey, AccountAction[] actions)
    {
        var status = new AccountSyncStatus
        {
            Account = Account,
            State = state,
            Error = reason is { } r ? new MailError(r, "diagnostic-code") : null,
            NextAttemptAt = state == AccountSyncState.Offline ? At : null,
        };

        AccountStatusView view = AccountStatusProjection.Project(status);

        Assert.Equal(Account, view.Account);
        Assert.Equal(state, view.State);
        Assert.Equal(messageKey, view.MessageKey);
        Assert.Equal(actions, view.Actions);
        Assert.Equal(reason, view.Reason);
        Assert.Equal(reason is null ? null : "diagnostic-code", view.Diagnostic);
    }

    [Fact]
    public void Every_state_has_a_projection_without_an_error()
    {
        foreach (AccountSyncState state in Enum.GetValues<AccountSyncState>())
        {
            AccountStatusView view = AccountStatusProjection.Project(new AccountSyncStatus { Account = Account, State = state });
            Assert.StartsWith("AccountStatus_" + state, view.MessageKey, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Offline_without_an_error_or_a_retry_time_is_waiting_for_the_network()
    {
        AccountStatusView waiting = AccountStatusProjection.Project(new AccountSyncStatus { Account = Account, State = AccountSyncState.Offline });
        AccountStatusView restarting = AccountStatusProjection.Project(new AccountSyncStatus { Account = Account, State = AccountSyncState.Offline, NextAttemptAt = At });

        Assert.Equal("AccountStatus_Offline_NoNetwork", waiting.MessageKey);
        Assert.Null(waiting.NextAttemptAt);
        Assert.Equal("AccountStatus_Offline", restarting.MessageKey);
        Assert.Equal(At, restarting.NextAttemptAt);
        Assert.Equal([AccountAction.Retry], waiting.Actions);
    }

    [Fact]
    public void An_untrusted_certificate_carries_the_certificate_for_review()
    {
        var status = new AccountSyncStatus
        {
            Account = Account,
            State = AccountSyncState.NeedsAttention,
            Error = new MailError(MailErrorReason.CertificateUntrusted) { Certificate = Certificate },
        };

        AccountStatusView view = AccountStatusProjection.Project(status);

        Assert.Same(Certificate, view.Certificate);
        Assert.Equal([AccountAction.ViewCertificate], view.Actions);
    }

    [Fact]
    public void Only_the_view_certificate_action_exposes_a_certificate()
    {
        // 憑證只在使用者要檢視它時呈現；錯誤上意外附帶的憑證不外流到其他狀態的投影
        var status = new AccountSyncStatus
        {
            Account = Account,
            State = AccountSyncState.Offline,
            Error = new MailError(MailErrorReason.ConnectionLost) { Certificate = Certificate },
            NextAttemptAt = At,
        };

        Assert.Null(AccountStatusProjection.Project(status).Certificate);
    }

    [Fact]
    public void Progress_and_failing_folders_are_carried_for_the_status_bar_and_folder_pane()
    {
        var activity = new SyncActivity(SyncActivityKind.SyncingFolder, SyncPass.Full, new FolderId(3), null, 120, 400);
        FolderId[] failing = [new FolderId(4), new FolderId(5)];

        AccountStatusView syncing = AccountStatusProjection.Project(new AccountSyncStatus
        {
            Account = Account,
            State = AccountSyncState.Syncing,
            Activity = activity,
            LastFullRoundCompletedAt = At,
            FailingFolders = failing,
        });
        AccountStatusView synced = AccountStatusProjection.Project(new AccountSyncStatus
        {
            Account = Account,
            State = AccountSyncState.Synced,
            Activity = activity,
            NextAttemptAt = At,
            FailingFolders = failing,
        });

        Assert.Same(activity, syncing.Activity);
        Assert.Equal(At, syncing.LastFullRoundCompletedAt);
        Assert.Equal(failing, syncing.FailingFolders);
        Assert.Null(synced.Activity);
        Assert.Null(synced.NextAttemptAt);
        Assert.Equal(failing, synced.FailingFolders);
    }

    [Fact]
    public void An_undefined_state_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AccountStatusProjection.Project(new AccountSyncStatus { Account = Account, State = (AccountSyncState)99 }));
    }
}
