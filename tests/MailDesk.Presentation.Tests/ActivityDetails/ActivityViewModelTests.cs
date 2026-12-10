using System.Globalization;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sync;
using MailDesk.Presentation.ActivityDetails;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.ActivityDetails.Activities;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.ActivityDetails;

/// <summary>活動明細：分組、文字、重試的可用性、放棄、顯示郵件、需要處理與狀態列的等待送出。</summary>
public sealed class ActivityViewModelTests : IDisposable
{
    /// <summary>操作特有的失敗原因（帳號的錯誤分類中沒有的）。</summary>
    public static readonly TheoryData<string> OperationReasons =
        ["FolderRecreated", "UnknownResultAfterFolderRecreated", "FolderReadOnly", "OverQuota", "NotSupported"];

    private static readonly FolderId PersonalInbox = new(201);
    private static readonly FolderId Trash = new(208);
    private static readonly FolderId Junk = new(209);

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly ActivityHarness _harness = new();

    public static TheoryData<string> ActionNames =>
        [.. Enum.GetNames<MailActionKind>(), "EmptyFolder"];

    public static TheoryData<string> ErrorReasons => [.. Enum.GetNames<MailErrorReason>()];

    public void Dispose()
    {
        _harness.Dispose();
        _culture.Dispose();
    }

    [Fact]
    public async Task Rows_are_grouped_by_account_in_the_order_the_log_returns_them()
    {
        _harness.Log.Batches.AddRange(
        [
            Pending(1, Mail.Work, 11),
            Failed(2, Mail.Work, "FolderMissing", canRetry: false, threads: 12),
            Pending(3, Mail.Personal, 21, 22),
        ]);

        await _harness.ActivateAsync();

        Assert.True(_harness.ViewModel.HasItems);
        Assert.Equal([Mail.Work, Mail.Personal], _harness.ViewModel.Groups.Select(group => group.Account));
        Assert.Equal(["青嶼科技", "個人信箱"], _harness.ViewModel.Groups.Select(group => group.Name));
        Assert.Equal([1L, 2L], _harness.ViewModel.Groups[0].Items.Select(item => item.Batch));
        Assert.Equal([3L], _harness.ViewModel.Groups[1].Items.Select(item => item.Batch));
    }

    [Fact]
    public async Task A_row_says_the_action_the_thread_count_the_state_the_time_and_the_last_error()
    {
        _harness.Log.Batches.Add(new ActivityBatch(
            7,
            Mail.Work,
            nameof(MailActionKind.Archive),
            3,
            new DateTimeOffset(2026, 12, 24, 7, 5, 0, TimeSpan.Zero),
            ActivityBatchState.Pending,
            new ActivityError("Network", nameof(MailErrorReason.ConnectionLost), null),
            false,
            Threads(1, 2, 3)));

        await _harness.ActivateAsync();
        ActivityBatchViewModel row = Assert.Single(_harness.Rows);

        Assert.Equal("封存：3 個討論串", row.Description);
        Assert.Equal("等待送出", row.StateText);
        string created = "建立於 " + new DateTime(2026, 12, 24, 15, 5, 0).ToString("g", CultureInfo.CurrentCulture);
        Assert.Equal(created, row.CreatedText);
        Assert.Equal("連線中斷，連上線之後會自動送出。", row.ReasonText);
        Assert.Equal("封存：3 個討論串，等待送出，連線中斷，連上線之後會自動送出。，" + created, row.AutomationName);
        Assert.False(row.IsFailed);
        Assert.True(row.CanShowMessages);
    }

    [Theory]
    [MemberData(nameof(ActionNames))]
    public void Every_action_has_its_own_text_in_both_languages(string action)
    {
        foreach (Func<CultureScope> culture in new Func<CultureScope>[] { CultureScope.Chinese, CultureScope.English })
        {
            using CultureScope scope = culture();
            string text = ActivityText.Action(action);

            Assert.False(string.IsNullOrWhiteSpace(text));
            Assert.NotEqual(ActivityText.Action("SomethingNew"), text);
        }
    }

    [Theory]
    [MemberData(nameof(ErrorReasons))]
    [MemberData(nameof(OperationReasons))]
    public void Every_known_failure_reason_has_its_own_explanation_in_both_languages(string reason)
    {
        foreach (Func<CultureScope> culture in new Func<CultureScope>[] { CultureScope.Chinese, CultureScope.English })
        {
            using CultureScope scope = culture();
            string? text = ActivityText.Reason(new ActivityError("Data", reason, null));

            Assert.False(string.IsNullOrWhiteSpace(text));
            Assert.NotEqual(ActivityText.Reason(new ActivityError("Data", "SomethingNew", null)), text);
        }
    }

    [Fact]
    public void Unknown_actions_and_reasons_use_the_general_wording()
    {
        Assert.Equal("變更", ActivityText.Action("SomethingNew"));
        Assert.Equal("無法送出這個變更。", ActivityText.Reason(new ActivityError("Data", "SomethingNew", "WHATEVER")));
        Assert.Null(ActivityText.Reason(null));
    }

    [Fact]
    public async Task Operation_specific_reasons_explain_what_happened_on_the_server()
    {
        _harness.Log.Batches.AddRange(
        [
            Failed(1, Mail.Work, "FolderMissing", canRetry: false, threads: 1),
            Failed(2, Mail.Work, "FolderRecreated", canRetry: true, threads: 2),
            Failed(3, Mail.Work, "NotSupported", canRetry: false, threads: 3),
            Failed(4, Mail.Work, "OverQuota", canRetry: true, threads: 4),
            Failed(5, Mail.Work, "FolderReadOnly", canRetry: true, threads: 5),
            Failed(6, Mail.Work, "UnknownResultAfterFolderRecreated", canRetry: true, threads: 6),
        ]);

        await _harness.ActivateAsync();

        Assert.Equal(
            [
                "資料夾在伺服器上已經不存在。",
                "資料夾在伺服器上被重建，原本的郵件已經找不到。",
                "伺服器沒有安全完成這個變更所需的功能。",
                "信箱的空間不足。",
                "這個資料夾是唯讀的，或沒有寫入的權限。",
                "資料夾在伺服器上被重建，無法確認這個變更是否完成。",
            ],
            _harness.Rows.Select(row => row.ReasonText));
        Assert.All(_harness.Rows, row => Assert.Equal("失敗", row.StateText));
    }

    [Fact]
    public async Task A_failure_that_cannot_be_retried_keeps_retry_reachable_but_only_explains_why()
    {
        _harness.Log.Batches.Add(Failed(4, Mail.Work, "FolderMissing", canRetry: false, threads: 1));
        await _harness.ActivateAsync();
        ActivityBatchViewModel row = Assert.Single(_harness.Rows);

        Assert.True(row.IsFailed);
        Assert.Equal("這個變更不能重試；放棄它，或在伺服器上處理之後重做一次。", row.RetryUnavailableReason);
        Assert.True(row.RetryCommand.CanExecute(null));

        await row.RetryCommand.ExecuteAsync(null);

        Assert.Empty(_harness.Log.Retried);
        Assert.Equal([ActivityText.RetryUnavailable], _harness.Reasons);
    }

    [Fact]
    public async Task Retrying_a_failure_that_can_be_retried_asks_the_log_to_retry_the_whole_batch()
    {
        _harness.Log.Batches.Add(Failed(4, Mail.Work, "ServerFailure", canRetry: true, threads: 1));
        await _harness.ActivateAsync();
        ActivityBatchViewModel row = Assert.Single(_harness.Rows);

        Assert.Null(row.RetryUnavailableReason);
        await row.RetryCommand.ExecuteAsync(null);

        Assert.Equal([4L], _harness.Log.Retried);
        Assert.Empty(_harness.Reasons);
    }

    [Fact]
    public async Task Abandoning_a_failure_removes_it_from_the_details_and_from_needs_attention()
    {
        _harness.Log.Batches.Add(Failed(4, Mail.Work, "FolderMissing", canRetry: false, threads: 1));
        await _harness.ActivateAsync();
        Assert.Equal(1, _harness.Attention.Count);

        await _harness.Rows[0].AbandonCommand.ExecuteAsync(null);
        await _harness.ViewModel.CurrentLoad;

        Assert.Equal([4L], _harness.Log.Abandoned);
        Assert.False(_harness.ViewModel.HasItems);
        Assert.Equal(0, _harness.Attention.Count);
    }

    [Fact]
    public async Task A_row_still_waiting_to_be_sent_offers_no_retry_or_abandon()
    {
        _harness.Log.Batches.Add(Pending(1, Mail.Work, 11));
        await _harness.ActivateAsync();
        ActivityBatchViewModel row = Assert.Single(_harness.Rows);

        Assert.False(row.IsFailed);
        Assert.Null(row.RetryUnavailableReason);
        await row.RetryCommand.ExecuteAsync(null);
        Assert.Empty(_harness.Log.Retried);
    }

    [Fact]
    public async Task Showing_the_mail_closes_the_details_opens_all_mail_of_the_account_and_selects_the_threads()
    {
        var workspace = new WorkspaceContext(Inbox);
        var source = new FakeThreadSource
        {
            Data = view => view.Kind == MailboxViewKind.AllMail && view.Account == Mail.Personal
                ? Mail.Threads(5, Mail.Personal)
                : [],
        };
        using var list = new ThreadListViewModel(
            workspace, source, _harness.Directory, Mail.NoSync(), _harness.Time, new InlineSynchronizationContext());
        await list.ActivateAsync(TestContext.Current.CancellationToken);
        List<FocusTarget> focus = workspace.FollowFocus();
        var navigation = new ActivityNavigation(workspace, list);
        _harness.ViewModel.ShowThreads = navigation.ShowAsync;
        _harness.Log.Batches.Add(Failed(4, Mail.Personal, "FolderMissing", canRetry: false, threads: [2, 4, 99]));
        await _harness.ActivateAsync();
        _harness.ViewModel.Open();

        await _harness.Rows[0].ShowMessagesCommand.ExecuteAsync(null);

        Assert.False(_harness.ViewModel.IsOpen);
        Assert.Equal(new MailboxView(MailboxViewKind.AllMail, Mail.Personal), workspace.CurrentView);
        Assert.Equal(Ids(2, 4), workspace.SelectedThreads.OrderBy(thread => thread.Value));
        Assert.Equal(FocusRegion.List, focus[^1].Region);
    }

    [Fact]
    public async Task Showing_mail_that_is_only_in_the_trash_opens_the_trash_and_selects_the_threads()
    {
        UseFoldersOfThePersonalAccount();
        _harness.ThreadReader.Threads[new ThreadId(2)] = ThreadIn(2, Trash, onlyDiscarded: true);
        _harness.ThreadReader.Threads[new ThreadId(4)] = ThreadIn(4, Trash, onlyDiscarded: true);
        (WorkspaceContext workspace, ThreadListViewModel list) = await ShowingAsync(view => view.Folder == Trash ? [Mail.Thread(2, account: Mail.Personal), Mail.Thread(4, account: Mail.Personal)] : []);
        using (list)
        {
            _harness.Log.Batches.Add(Failed(4, Mail.Personal, "FolderMissing", canRetry: false, threads: [2, 4, 99]));
            await _harness.ActivateAsync();

            await _harness.Rows[0].ShowMessagesCommand.ExecuteAsync(null);

            Assert.Equal(new MailboxView(MailboxViewKind.Folder, Mail.Personal, Trash), workspace.CurrentView);
            Assert.Equal(Ids(2, 4), workspace.SelectedThreads.OrderBy(thread => thread.Value));
        }
    }

    [Fact]
    public async Task Showing_mail_that_is_only_in_the_junk_folder_opens_the_junk_folder()
    {
        UseFoldersOfThePersonalAccount();
        _harness.ThreadReader.Threads[new ThreadId(3)] = ThreadIn(3, Junk, onlyDiscarded: true);
        (WorkspaceContext workspace, ThreadListViewModel list) = await ShowingAsync(view => view.Folder == Junk ? [Mail.Thread(3, account: Mail.Personal)] : []);
        using (list)
        {
            _harness.Log.Batches.Add(Failed(4, Mail.Personal, "FolderMissing", canRetry: false, threads: [3]));
            await _harness.ActivateAsync();

            await _harness.Rows[0].ShowMessagesCommand.ExecuteAsync(null);

            Assert.Equal(new MailboxView(MailboxViewKind.Folder, Mail.Personal, Junk), workspace.CurrentView);
            Assert.Equal(Ids(3), workspace.SelectedThreads);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Showing_mail_that_all_mail_can_show_or_that_is_split_between_trash_and_junk_opens_all_mail(bool splitBetweenTrashAndJunk)
    {
        UseFoldersOfThePersonalAccount();
        _harness.ThreadReader.Threads[new ThreadId(2)] = ThreadIn(2, Trash, onlyDiscarded: true);
        _harness.ThreadReader.Threads[new ThreadId(4)] = splitBetweenTrashAndJunk ? ThreadIn(4, Junk, onlyDiscarded: true) : ThreadIn(4, PersonalInbox, onlyDiscarded: false);
        (WorkspaceContext workspace, ThreadListViewModel list) = await ShowingAsync(_ => []);
        using (list)
        {
            _harness.Log.Batches.Add(Failed(4, Mail.Personal, "FolderMissing", canRetry: false, threads: [2, 4]));
            await _harness.ActivateAsync();

            await _harness.Rows[0].ShowMessagesCommand.ExecuteAsync(null);

            Assert.Equal(new MailboxView(MailboxViewKind.AllMail, Mail.Personal), workspace.CurrentView);
        }
    }

    [Fact]
    public async Task Each_failed_batch_is_one_needs_attention_item_even_when_it_spans_accounts()
    {
        await _harness.ActivateAsync();

        await _harness.SetAsync(
            Failed(4, Mail.Work, "FolderMissing", canRetry: false, threads: 1),
            Failed(4, Mail.Personal, "FolderMissing", canRetry: false, threads: 21),
            Failed(5, Mail.Work, "OverQuota", canRetry: true, threads: 2),
            Pending(6, Mail.Work, 3));

        Assert.Equal(2, _harness.Attention.Count);

        await _harness.SetAsync(Failed(5, Mail.Work, "OverQuota", canRetry: true, threads: 2));
        Assert.Equal(1, _harness.Attention.Count);

        await _harness.SetAsync();
        Assert.Equal(0, _harness.Attention.Count);
        Assert.False(_harness.Attention.IsVisible);
    }

    [Fact]
    public async Task Failures_in_a_disabled_account_are_listed_but_do_not_count_as_needing_attention()
    {
        await _harness.PublishAsync(Mail.Work, AccountSyncState.Disabled);
        _harness.Log.Batches.Add(Failed(4, Mail.Work, "FolderMissing", canRetry: false, threads: 1));

        await _harness.ActivateAsync();

        Assert.True(_harness.ViewModel.HasItems);
        Assert.Equal(0, _harness.Attention.Count);

        await _harness.PublishAsync(Mail.Work, AccountSyncState.Offline);
        Assert.Equal(1, _harness.Attention.Count);
    }

    [Fact]
    public async Task Disposing_removes_every_item_it_registered_and_clears_the_status_bar()
    {
        _harness.Log.Batches.Add(Failed(4, Mail.Work, "FolderMissing", canRetry: false, threads: 1));
        _harness.Log.Unfinished[Mail.Work] = 2;
        await _harness.PublishAsync(Mail.Work, AccountSyncState.Offline);
        await _harness.ActivateAsync();

        _harness.ViewModel.Dispose();

        Assert.Equal(0, _harness.Attention.Count);
        Assert.Null(_harness.StatusBar.PendingChanges);
    }

    [Fact]
    public async Task The_status_bar_shows_the_changes_waiting_while_the_account_is_offline_and_not_while_it_syncs()
    {
        _harness.Log.Unfinished[Mail.Work] = 3;
        await _harness.PublishAsync(Mail.Work, AccountSyncState.Offline);
        await _harness.PublishAsync(Mail.Personal, AccountSyncState.Synced);
        await _harness.ActivateAsync();

        Assert.Equal("3 個變更等待送出", _harness.StatusBar.PendingChanges);
        Assert.Equal("3 個變更等待送出", _harness.StatusBar.StatusText);

        await _harness.PublishAsync(Mail.Work, AccountSyncState.Syncing);
        Assert.Null(_harness.StatusBar.PendingChanges);

        await _harness.PublishAsync(Mail.Work, AccountSyncState.Synced);
        Assert.Null(_harness.StatusBar.PendingChanges);

        await _harness.PublishAsync(Mail.Work, AccountSyncState.NeedsReauthorization);
        Assert.Equal("3 個變更等待送出", _harness.StatusBar.PendingChanges);
    }

    [Fact]
    public async Task The_status_bar_adds_up_the_accounts_that_are_not_sending_and_clears_once_everything_is_sent()
    {
        _harness.Log.Unfinished[Mail.Work] = 2;
        _harness.Log.Unfinished[Mail.Personal] = 1;
        await _harness.PublishAsync(Mail.Work, AccountSyncState.Offline);
        await _harness.PublishAsync(Mail.Personal, AccountSyncState.Connecting);
        await _harness.ActivateAsync();

        Assert.Equal("3 個變更等待送出", _harness.StatusBar.PendingChanges);

        _harness.Log.Unfinished.Clear();
        _harness.Log.Raise();
        await _harness.ViewModel.CurrentLoad;

        Assert.Null(_harness.StatusBar.PendingChanges);
    }

    [Fact]
    public async Task Sync_progress_that_does_not_change_an_account_state_does_not_read_the_log_again()
    {
        await _harness.PublishAsync(Mail.Work, AccountSyncState.Syncing);
        await _harness.ActivateAsync();
        int reads = _harness.Log.Reads;

        _harness.SyncService.Publish(Mail.Work, AccountSyncState.Syncing, activity: new SyncActivity(SyncActivityKind.ListingFolders, SyncPass.Quick, null, null, 1, 10));
        Assert.Equal(reads, _harness.Log.Reads);

        _harness.SyncService.Publish(Mail.Work, AccountSyncState.Offline);
        await _harness.ViewModel.CurrentLoad;
        Assert.Equal(reads + 1, _harness.Log.Reads);
    }

    [Fact]
    public async Task Without_an_operations_log_there_is_nothing_to_list_count_or_attend_to()
    {
        using var harness = new ActivityHarness(withLog: false);
        await harness.PublishAsync(Mail.Work, AccountSyncState.Offline);

        await harness.ActivateAsync();

        Assert.False(harness.ViewModel.HasItems);
        Assert.Null(harness.StatusBar.PendingChanges);
        Assert.Equal(0, harness.Attention.Count);
        Assert.Equal("沒有等待送出或失敗的變更。", harness.ViewModel.ChangesEmptyText);
    }

    [Fact]
    public async Task The_details_open_from_needs_attention_and_close_from_the_status_bar()
    {
        await _harness.ActivateAsync();

        _harness.ViewModel.Open();
        Assert.True(_harness.ViewModel.IsOpen);

        _harness.ViewModel.IsOpen = false;
        Assert.False(_harness.ViewModel.IsOpen);
    }

    /// <summary>個人帳號有收件匣、垃圾桶與垃圾郵件三個資料夾。</summary>
    private void UseFoldersOfThePersonalAccount() =>
        _harness.Directory.Value = new MailboxDirectory(
            [
                new AccountFolders(Mail.WorkAccount, []),
                new AccountFolders(
                    Mail.PersonalAccount,
                    [
                        new MailFolder(PersonalInbox, "收件匣", FolderRole.Inbox, IsLabel: false, default, []),
                        new MailFolder(Trash, "垃圾桶", FolderRole.Trash, IsLabel: false, default, []),
                        new MailFolder(Junk, "垃圾郵件", FolderRole.Junk, IsLabel: false, default, []),
                    ]),
            ],
            new Dictionary<MailboxViewKind, FolderCounts>());

    /// <summary>一封郵件的討論串，郵件在指定的資料夾。</summary>
    private static ThreadContent ThreadIn(long id, FolderId folder, bool onlyDiscarded) => new(
        new ThreadId(id),
        Mail.Personal,
        "主旨",
        [
            new ThreadMessage(
                new MessageId(id * 10),
                new EmailAddress(null, "sender@example.com"),
                [],
                [],
                FixedTimeProvider.Thursday,
                IsUnread: false,
                IsDraft: false,
                [],
                BodyAvailability.Available)
            {
                OnlyInJunkOrTrash = onlyDiscarded,
                Collections = [folder],
            },
        ]);

    /// <summary>以指定的資料決定每個檢視的內容，接好「顯示郵件」的清單與工作脈絡。</summary>
    private async Task<(WorkspaceContext Workspace, ThreadListViewModel List)> ShowingAsync(Func<MailboxView, IReadOnlyList<ThreadSummary>> data)
    {
        var workspace = new WorkspaceContext(Inbox);
        var source = new FakeThreadSource { Data = data };
        var list = new ThreadListViewModel(workspace, source, _harness.Directory, Mail.NoSync(), _harness.Time, new InlineSynchronizationContext());
        await list.ActivateAsync(TestContext.Current.CancellationToken);
        _harness.ViewModel.ShowThreads = new ActivityNavigation(workspace, list).ShowAsync;
        return (workspace, list);
    }
}
