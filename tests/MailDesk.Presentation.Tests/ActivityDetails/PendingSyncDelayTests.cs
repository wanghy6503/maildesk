using MailDesk.Core.Sync;
using MailDesk.Presentation.ActivityDetails;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.ActivityDetails;

/// <summary>清單列的待同步圖示：變更建立後經過一段時間仍未送出才顯示，說明含帳號的狀態。</summary>
public sealed class PendingSyncDelayTests : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly FakeTime _time = new();
    private readonly WorkspaceContext _workspace = new(Inbox);
    private readonly FakeThreadSource _source = new();
    private readonly FakeMailSyncService _syncService = new();
    private readonly SyncStatusViewModel _sync;
    private readonly ThreadListViewModel _list;

    public PendingSyncDelayTests()
    {
        _sync = Mail.Sync(_syncService, new StatusBarService());
        _list = new ThreadListViewModel(_workspace, _source, new FakeDirectory(), _sync, _time, new InlineSynchronizationContext());
    }

    public void Dispose()
    {
        _list.Dispose();
        _sync.Dispose();
        _culture.Dispose();
    }

    [Fact]
    public async Task The_icon_appears_only_once_the_change_has_been_waiting_for_three_seconds()
    {
        _source.Data = _ => [Mail.Thread(1, pendingSync: true), Mail.Thread(2)];
        await _list.ActivateAsync(TestContext.Current.CancellationToken);
        ThreadRowViewModel row = _list.Rows[0];

        Assert.False(row.IsPendingSync);

        _time.Advance(TimeSpan.FromSeconds(2.9));
        Assert.False(row.IsPendingSync);

        _time.Advance(TimeSpan.FromSeconds(0.1));
        Assert.True(row.IsPendingSync);
        Assert.Contains("這個變更還沒有送到伺服器。", row.AutomationName, StringComparison.Ordinal);
        Assert.False(_list.Rows[1].IsPendingSync);
    }

    [Fact]
    public async Task A_change_sent_within_three_seconds_never_shows_the_icon()
    {
        _source.Data = _ => [Mail.Thread(1, pendingSync: true)];
        await _list.ActivateAsync(TestContext.Current.CancellationToken);

        _time.Advance(TimeSpan.FromSeconds(1));
        _source.Last.Emit(Ids(1), updated: [Mail.Thread(1)]);
        _time.Advance(TimeSpan.FromSeconds(5));

        Assert.False(_list.Rows[0].IsPendingSync);
        Assert.Equal(0, _time.ActiveTimers);
    }

    [Fact]
    public async Task Updating_or_rebuilding_a_row_does_not_restart_the_wait()
    {
        _source.Data = _ => [Mail.Thread(1, pendingSync: true), Mail.Thread(2)];
        await _list.ActivateAsync(TestContext.Current.CancellationToken);

        _time.Advance(TimeSpan.FromSeconds(2));
        _source.Last.Emit(Ids(1, 2), updated: [Mail.Thread(1, pendingSync: true, unread: true)]);
        _list.RefreshTimes();
        _time.Advance(TimeSpan.FromSeconds(1));

        Assert.True(_list.Rows[0].IsPendingSync);
    }

    [Fact]
    public async Task A_new_change_after_the_previous_one_was_sent_waits_again()
    {
        _source.Data = _ => [Mail.Thread(1, pendingSync: true)];
        await _list.ActivateAsync(TestContext.Current.CancellationToken);
        _time.Advance(TimeSpan.FromSeconds(3));
        Assert.True(_list.Rows[0].IsPendingSync);

        _source.Last.Emit(Ids(1), updated: [Mail.Thread(1)]);
        Assert.False(_list.Rows[0].IsPendingSync);

        _source.Last.Emit(Ids(1), updated: [Mail.Thread(1, pendingSync: true)]);
        Assert.False(_list.Rows[0].IsPendingSync);
        _time.Advance(TimeSpan.FromSeconds(3));
        Assert.True(_list.Rows[0].IsPendingSync);
    }

    [Fact]
    public async Task The_explanation_includes_the_account_status_and_follows_it()
    {
        _syncService.Publish(Mail.Work, AccountSyncState.Offline);
        _source.Data = _ => [Mail.Thread(1, account: Mail.Work, pendingSync: true)];
        await _list.ActivateAsync(TestContext.Current.CancellationToken);
        _time.Advance(PendingSyncTracker.Delay);
        ThreadRowViewModel row = _list.Rows[0];

        Assert.Equal("這個變更還沒有送到伺服器。目前沒有網路，連上網路後會自動繼續。", row.PendingSyncText);

        _syncService.Publish(Mail.Work, AccountSyncState.Disabled);

        Assert.Equal("這個變更還沒有送到伺服器。這個帳號已停用，不會收發郵件。", row.PendingSyncText);
        Assert.Contains(row.PendingSyncText, row.AutomationName, StringComparison.Ordinal);
    }

    [Fact]
    public void The_tracker_shows_nothing_for_a_thread_without_changes_and_needs_no_timer()
    {
        using var tracker = new PendingSyncTracker(_time, new InlineSynchronizationContext());

        Assert.False(tracker.IsVisible(T(1), isPendingSync: false));
        Assert.Equal(0, _time.ActiveTimers);

        Assert.False(tracker.IsVisible(T(1), isPendingSync: true));
        Assert.Equal(1, _time.ActiveTimers);

        tracker.Dispose();
        Assert.Equal(0, _time.ActiveTimers);
    }
}
