using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Presentation.Attention;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Shell;

namespace MailDesk.Presentation.Tests.Attention;

public sealed class AccountAttentionSourceTests : IDisposable
{
    private readonly InMemorySettingsStore _settings = new();
    private readonly FakeMailSyncService _sync = new();
    private readonly FakeDirectory _directory = new();
    private readonly TestClock _clock = new();
    private readonly List<(AccountId Account, AccountAction Action)> _executed = [];
    private readonly List<Exception> _failures = [];
    private AttentionService _attention;
    private AccountAttentionSource _source;

    public AccountAttentionSourceTests()
    {
        _attention = new AttentionService(_settings, _clock);
        _source = Create();
    }

    public void Dispose() => _source.Dispose();

    [Fact]
    public void An_account_that_needs_signing_in_again_is_an_item_whose_action_signs_in()
    {
        using var culture = CultureScope.English();
        _sync.Publish(Mail.Work, AccountSyncState.NeedsReauthorization, new MailError(MailErrorReason.CredentialRejected));
        _source.Start();

        AttentionItem item = Assert.Single(_attention.Items);
        Assert.Equal("account.sync:1", item.Key);
        Assert.Equal("青嶼科技", item.Title);
        Assert.Equal(AttentionPriority.AccountCannotSync, item.Priority);
        Assert.False(item.CanDismiss);
        Assert.Equal("Sign in again", item.PrimaryAction.Label);

        _attention.Invoke(item.PrimaryAction);
        Assert.Equal([(Mail.Work, AccountAction.SignInAgain)], _executed);
    }

    [Fact]
    public void An_untrusted_certificate_is_an_item_whose_action_shows_the_certificate()
    {
        _source.Start();
        _sync.Publish(Mail.Personal, AccountSyncState.NeedsAttention, new MailError(MailErrorReason.CertificateUntrusted));

        AttentionItem item = Assert.Single(_attention.Items);
        Assert.Equal("account.sync:2", item.Key);
        _attention.Invoke(item.PrimaryAction);
        Assert.Equal([(Mail.Personal, AccountAction.ViewCertificate)], _executed);
    }

    [Fact]
    public void The_item_disappears_when_the_account_syncs_again()
    {
        _source.Start();
        _sync.Publish(Mail.Work, AccountSyncState.NeedsSetup);
        Assert.Equal(1, _attention.Count);

        _sync.Publish(Mail.Work, AccountSyncState.Synced);

        Assert.Equal(0, _attention.Count);
    }

    [Fact]
    public void Progress_while_syncing_does_not_republish_the_items()
    {
        _source.Start();
        _sync.Publish(Mail.Work, AccountSyncState.Syncing);
        int changes = 0;
        _attention.ItemsChanged += (_, _) => changes++;

        _sync.Publish(Mail.Work, AccountSyncState.Syncing, activity: new SyncActivity(SyncActivityKind.SyncingFolder, SyncPass.Full, new FolderId(1), null, 10, 100));

        Assert.Equal(0, changes);
    }

    [Fact]
    public void A_connection_error_becomes_an_item_only_after_thirty_minutes_including_retries()
    {
        using var culture = CultureScope.English();
        _source.Start();
        _sync.Publish(Mail.Work, AccountSyncState.Offline, new MailError(MailErrorReason.Unreachable));
        _clock.Advance(TimeSpan.FromMinutes(20));

        // 重試：連線中又離線，算同一段
        _sync.Publish(Mail.Work, AccountSyncState.Connecting);
        _sync.Publish(Mail.Work, AccountSyncState.Offline, new MailError(MailErrorReason.Unreachable));
        Assert.Equal(0, _attention.Count);

        _clock.Advance(TimeSpan.FromMinutes(10));

        AttentionItem item = Assert.Single(_attention.Items);
        Assert.Equal("account.offline:1", item.Key);
        Assert.StartsWith("Couldn't connect for more than 30 minutes.", item.Description, StringComparison.Ordinal);
        Assert.Equal(AttentionPriority.AccountCannotSync, item.Priority);
        Assert.True(item.CanDismiss);
        Assert.Equal(_clock.Now.AddMinutes(-30), item.OccurredAt);
        _attention.Invoke(item.PrimaryAction);
        Assert.Equal([(Mail.Work, AccountAction.Retry)], _executed);
    }

    [Fact]
    public void A_dismissed_connection_error_stays_hidden_across_retries_and_returns_after_the_account_reconnects_and_fails_again()
    {
        _source.Start();
        GoOfflineForThirtyMinutes();
        Assert.True(_attention.Dismiss("account.offline:1"));

        _sync.Publish(Mail.Work, AccountSyncState.Connecting);
        _sync.Publish(Mail.Work, AccountSyncState.Offline, new MailError(MailErrorReason.Unreachable));
        Assert.Equal(0, _attention.Count);

        _sync.Publish(Mail.Work, AccountSyncState.Synced);
        GoOfflineForThirtyMinutes();

        Assert.Equal(1, _attention.Count);
    }

    [Fact]
    public void A_dismissed_connection_error_stays_hidden_after_a_restart_while_the_account_is_still_offline()
    {
        _source.Start();
        GoOfflineForThirtyMinutes();
        _attention.Dismiss("account.offline:1");
        Restart();

        _sync.Publish(Mail.Work, AccountSyncState.Connecting);
        _source.Start();
        GoOfflineForThirtyMinutes();

        Assert.Equal(0, _attention.Count);
    }

    [Fact]
    public void Restarting_with_the_same_problem_does_not_duplicate_the_item()
    {
        _sync.Publish(Mail.Work, AccountSyncState.NeedsReauthorization);
        _source.Start();
        Restart();
        _source.Start();
        _directory.Change(_directory.Value);

        Assert.Equal(["account.sync:1"], _attention.Items.Select(item => item.Key));
    }

    [Fact]
    public void Disabled_accounts_and_accounts_on_hold_after_a_restore_are_not_items_here()
    {
        _sync.Publish(Mail.Work, AccountSyncState.Disabled);
        _sync.Publish(Mail.Personal, AccountSyncState.RestoreHeld);

        _source.Start();

        Assert.Empty(_attention.Items);
    }

    [Fact]
    public void An_account_without_a_name_uses_its_address()
    {
        _directory.Value = Mail.Directory(new Account(Mail.Work, " ", "me@example.com", 1));
        _sync.Publish(Mail.Work, AccountSyncState.NeedsSetup);

        _source.Start();

        Assert.Equal("me@example.com", Assert.Single(_attention.Items).Title);
    }

    private void GoOfflineForThirtyMinutes()
    {
        _sync.Publish(Mail.Work, AccountSyncState.Offline, new MailError(MailErrorReason.Unreachable));
        _clock.Advance(AccountAttentionSource.OfflineThreshold);
    }

    /// <summary>像重新啟動：服務與來源重新建立，設定檔沿用。</summary>
    private void Restart()
    {
        _source.Dispose();
        _attention = new AttentionService(_settings, _clock);
        _source = Create();
    }

    private AccountAttentionSource Create() => new(
        _attention,
        _sync,
        _directory,
        (account, action) => _executed.Add((account, action)),
        _clock,
        new InlineSynchronizationContext(),
        _failures.Add);
}
