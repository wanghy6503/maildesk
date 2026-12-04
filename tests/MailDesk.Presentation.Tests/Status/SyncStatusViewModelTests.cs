using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Status;

/// <summary>
/// 狀態列的摘要：同步中顯示工作與進度，離線或需要處理顯示該狀態，全部已同步時不顯示。
/// </summary>
public sealed class SyncStatusViewModelTests : IDisposable
{
    private static readonly AccountId Work = new(1);
    private static readonly AccountId Personal = new(2);

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly FakeMailSyncService _sync = new();
    private readonly StatusBarService _statusBar = new();
    private readonly SyncStatusViewModel _status;

    public SyncStatusViewModelTests() => _status = Mail.Sync(_sync, _statusBar);

    public void Dispose()
    {
        _status.Dispose();
        _culture.Dispose();
    }

    [Fact]
    public void A_syncing_account_is_a_task_on_the_status_bar_with_its_progress()
    {
        _sync.Publish(Work, AccountSyncState.Syncing, activity: Activity(processed: 20, estimatedTotal: 80));

        Assert.Equal(StatusKind.Busy, _statusBar.Kind);
        Activity task = Assert.Single(_statusBar.Activities);
        Assert.Equal("正在同步郵件", task.Description);
        Assert.Equal(0.25, task.Progress);
        Assert.Equal("正在同步郵件", _statusBar.StatusText);
    }

    [Fact]
    public void An_account_that_finished_syncing_leaves_no_task_behind()
    {
        _sync.Publish(Work, AccountSyncState.Syncing, activity: Activity(processed: 1, estimatedTotal: 2));
        _sync.Publish(Work, AccountSyncState.Synced);

        Assert.Empty(_statusBar.Activities);
        Assert.Equal(StatusKind.Idle, _statusBar.Kind);
        Assert.Null(_statusBar.ConnectionAlert);
    }

    [Fact]
    public void An_offline_account_shows_the_offline_state()
    {
        _sync.Publish(Work, AccountSyncState.Offline);

        Assert.Equal(StatusKind.Attention, _statusBar.Kind);
        Assert.Equal("目前離線", _statusBar.StatusText);
    }

    [Fact]
    public void An_account_that_needs_attention_shows_that_state()
    {
        _sync.Publish(Work, AccountSyncState.NeedsReauthorization);

        Assert.Equal(StatusKind.Attention, _statusBar.Kind);
        Assert.Equal("有帳號需要處理", _statusBar.StatusText);
    }

    [Fact]
    public void Being_offline_is_reported_before_another_account_needing_attention()
    {
        _sync.Publish(Work, AccountSyncState.NeedsSetup);
        _sync.Publish(Personal, AccountSyncState.Offline);

        Assert.Equal("目前離線", _statusBar.StatusText);
    }

    [Fact]
    public void Every_account_being_synced_leaves_the_status_bar_idle()
    {
        _sync.Publish(Work, AccountSyncState.Synced);
        _sync.Publish(Personal, AccountSyncState.Synced);

        Assert.Equal(StatusKind.Idle, _statusBar.Kind);
        Assert.Empty(_statusBar.Activities);
    }

    [Fact]
    public void The_first_full_round_is_the_initial_sync_until_a_round_completes()
    {
        _sync.Publish(Work, AccountSyncState.Syncing, activity: Activity(0, null));

        Assert.True(_status.IsInitialSync());
        Assert.True(_status.IsInitialSync(Work));
        Assert.False(_status.IsInitialSync(Personal));

        _sync.Publish(Work, AccountSyncState.Syncing, activity: Activity(0, null), lastFullRoundCompletedAt: DateTimeOffset.UnixEpoch);

        Assert.False(_status.IsInitialSync());
    }

    [Fact]
    public void Offline_is_reported_for_the_account_that_is_offline()
    {
        _sync.Publish(Work, AccountSyncState.Offline);
        _sync.Publish(Personal, AccountSyncState.Synced);

        Assert.True(_status.IsOffline());
        Assert.True(_status.IsOffline(Work));
        Assert.False(_status.IsOffline(Personal));
    }

    [Fact]
    public void An_account_node_sees_every_change_to_its_own_status()
    {
        AccountStatusViewModel account = _status.For(Work);
        var changes = new List<AccountStatusIcon>();
        account.PropertyChanged += (_, _) => changes.Add(account.Icon);

        _sync.Publish(Work, AccountSyncState.Connecting);
        _sync.Publish(Work, AccountSyncState.Syncing, activity: Activity(0, null));
        _sync.Publish(Work, AccountSyncState.Offline);
        _sync.Publish(Work, AccountSyncState.Synced);
        _sync.Publish(Personal, AccountSyncState.Offline);

        Assert.Equal(
            [AccountStatusIcon.Syncing, AccountStatusIcon.Syncing, AccountStatusIcon.Offline, AccountStatusIcon.None],
            changes);
        Assert.False(account.HasIcon);
        Assert.Equal("已是最新狀態。", account.Message);
    }

    [Fact]
    public void A_node_created_after_the_status_arrived_already_shows_it()
    {
        _sync.Publish(Work, AccountSyncState.NeedsSetup);

        AccountStatusViewModel account = _status.For(Work);

        Assert.Equal(AccountStatusIcon.NeedsAttention, account.Icon);
        Assert.Equal("找不到可用的連線設定，需要重新設定這個帳號。", account.Message);
        Assert.Equal(["重新設定"], account.Actions.Select(item => item.Label));
    }

    [Fact]
    public void Without_a_sync_service_no_account_has_a_status()
    {
        using SyncStatusViewModel status = Mail.NoSync();

        AccountStatusViewModel account = status.For(Work);

        Assert.Equal(0, status.KnownAccounts);
        Assert.Null(account.Status);
        Assert.False(account.HasIcon);
        Assert.Empty(account.Actions);
        Assert.Equal(string.Empty, account.Message);
    }

    private static SyncActivity Activity(long processed, long? estimatedTotal) =>
        new(SyncActivityKind.SyncingFolder, SyncPass.Full, new FolderId(1), SyncStepPurpose.NewMessages, processed, estimatedTotal);
}
