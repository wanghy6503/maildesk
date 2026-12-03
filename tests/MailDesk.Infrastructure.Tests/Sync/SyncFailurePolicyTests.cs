using MailDesk.Core.Accounts;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Sync;

namespace MailDesk.Infrastructure.Tests.Sync;

/// <summary>錯誤的原因到處理方式與帳號狀態的轉換表：帳號層級與資料夾層級。</summary>
public sealed class SyncFailurePolicyTests
{
    /// <summary>每個原因在帳號層級的處理、重試中的狀態與重試用完之後的狀態。</summary>
    public static TheoryData<MailErrorReason, FailureHandling, AccountSyncState, AccountSyncState> AccountTable => new()
    {
        { MailErrorReason.CredentialRejected, FailureHandling.CredentialRetry, AccountSyncState.Offline, AccountSyncState.NeedsReauthorization },
        { MailErrorReason.AuthorizationRevoked, FailureHandling.NeedsReauthorization, AccountSyncState.NeedsReauthorization, AccountSyncState.NeedsReauthorization },
        { MailErrorReason.SecretUndecryptable, FailureHandling.NeedsReauthorization, AccountSyncState.NeedsReauthorization, AccountSyncState.NeedsReauthorization },
        { MailErrorReason.SecretMissing, FailureHandling.NeedsSetup, AccountSyncState.NeedsSetup, AccountSyncState.NeedsSetup },
        { MailErrorReason.ClientRegistrationInvalid, FailureHandling.NeedsSetup, AccountSyncState.NeedsSetup, AccountSyncState.NeedsSetup },
        { MailErrorReason.CertificateUntrusted, FailureHandling.NeedsAttention, AccountSyncState.NeedsAttention, AccountSyncState.NeedsAttention },
        { MailErrorReason.Unreachable, FailureHandling.Backoff, AccountSyncState.Offline, AccountSyncState.Offline },
        { MailErrorReason.ConnectionLost, FailureHandling.Backoff, AccountSyncState.Offline, AccountSyncState.Offline },
        { MailErrorReason.TimedOut, FailureHandling.Backoff, AccountSyncState.Offline, AccountSyncState.Offline },
        { MailErrorReason.ProtocolDisabled, FailureHandling.NeedsAttention, AccountSyncState.NeedsAttention, AccountSyncState.NeedsAttention },
        { MailErrorReason.AccessBlocked, FailureHandling.NeedsAttention, AccountSyncState.NeedsAttention, AccountSyncState.NeedsAttention },
        { MailErrorReason.AuthorizationDenied, FailureHandling.NeedsAttention, AccountSyncState.NeedsAttention, AccountSyncState.NeedsAttention },
        { MailErrorReason.AppPasswordRequired, FailureHandling.NeedsAttention, AccountSyncState.NeedsAttention, AccountSyncState.NeedsAttention },
        { MailErrorReason.ScopeNotGranted, FailureHandling.NeedsAttention, AccountSyncState.NeedsAttention, AccountSyncState.NeedsAttention },
        { MailErrorReason.ServerUnavailable, FailureHandling.Backoff, AccountSyncState.Offline, AccountSyncState.Offline },
        { MailErrorReason.TooManyConnections, FailureHandling.Backoff, AccountSyncState.Offline, AccountSyncState.Offline },
        { MailErrorReason.ServerFailure, FailureHandling.RetryWithBackoff, AccountSyncState.Offline, AccountSyncState.NeedsAttention },
        { MailErrorReason.UnexpectedResponse, FailureHandling.RetryOnNewConnection, AccountSyncState.Offline, AccountSyncState.NeedsAttention },
        { MailErrorReason.CommandRejected, FailureHandling.RetryOnNewConnection, AccountSyncState.Offline, AccountSyncState.NeedsAttention },
        { MailErrorReason.FolderMissing, FailureHandling.RetryWithBackoff, AccountSyncState.Offline, AccountSyncState.NeedsAttention },
        { MailErrorReason.MessageMissing, FailureHandling.RetryWithBackoff, AccountSyncState.Offline, AccountSyncState.NeedsAttention },
        { MailErrorReason.ContentInvalid, FailureHandling.RetryWithBackoff, AccountSyncState.Offline, AccountSyncState.NeedsAttention },
    };

    /// <summary>每個原因在資料夾層級（連線仍可用）的處理。</summary>
    public static TheoryData<MailErrorReason, FailureHandling> FolderTable => new()
    {
        { MailErrorReason.Unreachable, FailureHandling.Backoff },
        { MailErrorReason.ConnectionLost, FailureHandling.Backoff },
        { MailErrorReason.TimedOut, FailureHandling.Backoff },
        { MailErrorReason.ServerUnavailable, FailureHandling.Backoff },
        { MailErrorReason.TooManyConnections, FailureHandling.Backoff },
        { MailErrorReason.ServerFailure, FailureHandling.RetryWithBackoff },
        { MailErrorReason.UnexpectedResponse, FailureHandling.RetryOnNewConnection },
        { MailErrorReason.CommandRejected, FailureHandling.RetryOnNewConnection },
        { MailErrorReason.FolderMissing, FailureHandling.FolderBackoff },
        { MailErrorReason.MessageMissing, FailureHandling.FolderBackoff },
        { MailErrorReason.ContentInvalid, FailureHandling.FolderBackoff },
        { MailErrorReason.AccessBlocked, FailureHandling.FolderBackoff },
        { MailErrorReason.CredentialRejected, FailureHandling.FolderBackoff },
    };

    [Theory]
    [MemberData(nameof(AccountTable))]
    public void An_account_level_error_is_handled_and_moves_the_account_to_the_listed_states(
        MailErrorReason reason, FailureHandling handling, AccountSyncState whileRetrying, AccountSyncState afterRetries)
    {
        var error = new MailError(reason);

        Assert.Equal(handling, SyncFailurePolicy.Classify(error, FailureScope.Account));
        Assert.Equal(whileRetrying, SyncFailurePolicy.AccountStateFor(handling, retriesExhausted: false));
        Assert.Equal(afterRetries, SyncFailurePolicy.AccountStateFor(handling, retriesExhausted: true));
    }

    [Fact]
    public void The_account_table_covers_every_error_reason()
    {
        Assert.Equal(Enum.GetValues<MailErrorReason>().Order(), AccountTable.Select(row => row.Data.Item1).Order());
    }

    [Theory]
    [MemberData(nameof(FolderTable))]
    public void A_folder_level_error_only_affects_that_folder_unless_it_is_a_network_or_transient_server_error(MailErrorReason reason, FailureHandling handling)
    {
        Assert.Equal(handling, SyncFailurePolicy.Classify(new MailError(reason), FailureScope.Folder));
    }

    [Fact]
    public void A_folder_backoff_has_no_account_state()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SyncFailurePolicy.AccountStateFor(FailureHandling.FolderBackoff, retriesExhausted: true));
    }
}
