using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sync;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Folders;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Operations;
using MailDesk.Presentation.Tests.Operations;

namespace MailDesk.Presentation.Tests.Folders;

/// <summary>
/// 命令開啟的介面：名稱輸入（就地檢查、等待伺服器、失敗時保持開啟）、刪除與清空的確認（預設按鈕是取消、
/// 按鈕文字說明結果）、指定用途，以及全部標為已讀的回饋與復原。
/// </summary>
public sealed class FolderDialogTests : IDisposable
{
    private static readonly FolderTarget Trash = FolderTarget.ForCollection(Ops.Work, Ops.Trash);
    private static readonly FolderTarget Projects = FolderTarget.ForCollection(Ops.Work, Ops.Projects);
    private static readonly FolderTarget Receipts = FolderTarget.ForCollection(Ops.Work, Ops.Receipts);
    private static readonly FolderTarget Travel = FolderTarget.ForCollection(Ops.Personal, Ops.Travel);

    private readonly FolderHarness _harness = new();

    public FolderDialogTests() => _harness.Management
        .With(Trash, FakeFolderManagement.General(FolderRole.Trash))
        .With(Travel, FakeFolderManagement.General() with { IsLabel = true, UsesLabels = true });

    private static StringTable Text { get; } = StringTable.For<FolderManagementStrings>();

    private FolderNameViewModel Names => _harness.Names;

    /// <summary>垃圾桶在資料夾窗格中的名稱（角色的在地化名稱，隨介面文化）。</summary>
    private string TrashName => _harness.Harness.Node(Ops.Work, Ops.Trash).Name;

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task New_folder_opens_the_name_input_under_the_target_and_creates_it_when_submitted()
    {
        await StartAsync(Projects);

        await _harness.ExecuteAsync(CommandIds.FolderCreate);
        Assert.True(Names.IsOpen);
        Assert.Equal(Text["Create.Title"], Names.Title);
        Assert.Equal(Text["Create.Submit"], Names.SubmitText);
        Assert.Null(Names.NameError);

        Names.Name = "  2024  ";
        Names.Submit();
        await Names.CurrentWork;

        Assert.Equal(["create 1 16 2024"], _harness.Management.Calls);
        Assert.False(Names.IsOpen);
        Assert.Equal(Text.Format("Done.Create", "2024"), _harness.Message);
        Assert.Equal(_harness.Management.CreatedId, Names.Created);
    }

    /// <summary>
    /// 送出按鈕的可用性隨輸入改變：輸入一個合法的名稱就可以按，清空就不能按。名稱一直沒有問題時
    /// （錯誤訊息始終為空），按鈕也要知道它的可用性改變了，否則滑鼠使用者按不到。
    /// </summary>
    [Fact]
    public async Task Typing_a_valid_name_enables_the_submit_button_and_clearing_it_disables_it_again()
    {
        await StartAsync(Projects);
        await _harness.ExecuteAsync(CommandIds.FolderCreate);
        await Names.CurrentWork;
        var changes = new List<bool>();
        Names.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FolderNameViewModel.CanSubmit))
            {
                changes.Add(Names.CanSubmit);
            }
        };

        Names.Name = "2024";
        Assert.True(Assert.Single(changes));

        changes.Clear();
        Names.Name = string.Empty;
        Assert.NotEmpty(changes);
        Assert.All(changes, Assert.False);
    }

    public static TheoryData<string, string> BadNames => new()
    {
        { "   ", "Name.Empty" },
        { "a/b", "Name.ContainsSeparator" },
        { "work", "Name.Duplicate" },
    };

    /// <summary>名稱的問題就地顯示在輸入框旁，送出不做任何事。</summary>
    [Theory]
    [MemberData(nameof(BadNames))]
    public async Task A_name_that_breaks_the_rules_is_explained_beside_the_input_and_not_sent(string name, string key)
    {
        await StartAsync(Projects);
        await _harness.ExecuteAsync(CommandIds.FolderCreate);

        Names.Name = name;
        Names.Submit();
        await Names.CurrentWork;

        Assert.Equal(key == "Name.ContainsSeparator" ? Text.Format(key, "/") : Text[key], Names.NameError);
        Assert.False(Names.CanSubmit);
        Assert.True(Names.IsOpen);
        Assert.Empty(_harness.Management.Calls);
    }

    [Fact]
    public async Task Submitting_without_typing_explains_that_a_name_is_needed()
    {
        await StartAsync(Projects);
        await _harness.ExecuteAsync(CommandIds.FolderCreate);

        Names.Submit();

        Assert.Equal(Text["Name.Empty"], Names.NameError);
        Assert.Empty(_harness.Management.Calls);
    }

    /// <summary>伺服器拒絕時原因顯示在對話框中並被朗讀，對話框保持開啟；改了名稱就清除原因，可以重試。</summary>
    [Fact]
    public async Task A_server_failure_is_shown_in_the_dialog_which_stays_open_for_another_try()
    {
        await StartAsync(Projects);
        await _harness.ExecuteAsync(CommandIds.FolderCreate);
        _harness.Management.Failure = FolderCommandFailure.NameRejected;

        Names.Name = "Reserved";
        Names.Submit();
        await Names.CurrentWork;

        Assert.True(Names.IsOpen);
        Assert.Equal(Text["Failure.NameRejected"], Names.ServerError);
        Assert.Contains(Text["Failure.NameRejected"], _harness.Harness.Announcer.Announcements);
        Assert.Null(_harness.Message);

        Names.Name = "Allowed";
        Assert.Null(Names.ServerError);
        _harness.Management.Failure = null;
        Names.Submit();
        await Names.CurrentWork;

        Assert.False(Names.IsOpen);
        Assert.Equal(["create 1 16 Reserved", "create 1 16 Allowed"], _harness.Management.Calls);
    }

    [Fact]
    public async Task While_waiting_for_the_server_the_dialog_shows_progress_and_cannot_be_sent_again()
    {
        await StartAsync(Projects);
        await _harness.ExecuteAsync(CommandIds.FolderCreate);
        _harness.Management.Gate = new TaskCompletionSource();

        Names.Name = "Slow";
        Names.Submit();

        Assert.True(Names.IsBusy);
        Assert.False(Names.CanSubmit);
        Assert.Contains(Names.BusyText, _harness.Harness.Announcer.Announcements);
        Names.Submit();
        _harness.Management.Gate.SetResult();
        await Names.CurrentWork;

        Assert.Single(_harness.Management.Calls);
        Assert.False(Names.IsBusy);
    }

    /// <summary>帳號沒有連線的失敗以帳號目前的狀態說明。</summary>
    [Fact]
    public async Task Losing_the_account_while_the_dialog_is_open_is_explained_with_the_account_state()
    {
        await StartAsync(Projects);
        await _harness.ExecuteAsync(CommandIds.FolderCreate);
        _harness.SyncService.Publish(Ops.Work, AccountSyncState.Offline);
        _harness.Management.Failure = FolderCommandFailure.NotConnected;

        Names.Name = "Later";
        Names.Submit();
        await Names.CurrentWork;

        Assert.Equal(_harness.Status.For(Ops.Work).Message, Names.ServerError);
    }

    [Fact]
    public async Task Rename_starts_from_the_current_name_and_does_not_count_it_as_a_duplicate()
    {
        await StartAsync(Receipts);
        _harness.Management.Rules = new FolderNamingRules('/', ["收據"], "Projects");

        await _harness.ExecuteAsync(CommandIds.FolderRename);
        await Names.CurrentWork;

        Assert.Equal(FolderNameMode.Rename, Names.Mode);
        Assert.Equal("收據", Names.Name);
        Assert.Null(Names.NameError);
        Assert.Equal(Text["Rename.Submit"], Names.SubmitText);

        Names.Name = "發票";
        Names.Submit();
        await Names.CurrentWork;

        Assert.Equal(["rename 17 發票"], _harness.Management.Calls);
        Assert.Equal(Text.Format("Done.Rename", "發票"), _harness.Message);
    }

    [Fact]
    public async Task Renaming_to_the_same_name_just_closes()
    {
        await StartAsync(Receipts);
        await _harness.ExecuteAsync(CommandIds.FolderRename);

        Names.Submit();
        await Names.CurrentWork;

        Assert.False(Names.IsOpen);
        Assert.Empty(_harness.Management.Calls);
    }

    [Fact]
    public async Task A_label_account_creates_and_renames_labels()
    {
        await StartAsync(Travel);

        await _harness.ExecuteAsync(CommandIds.FolderCreate);

        Assert.Equal(Text["Create.LabelTitle"], Names.Title);
    }

    /// <summary>確認的預設按鈕是取消，按鈕文字說明結果；取消就什麼都不做。</summary>
    [Fact]
    public async Task Deleting_asks_first_with_cancel_as_the_default_and_a_button_that_says_what_happens()
    {
        await StartAsync(Projects);

        Task executing = _harness.ExecuteAsync(CommandIds.FolderDelete);
        ConfirmationDialog dialog = _harness.Harness.Confirmation.Shown.Single().Dialog;

        Assert.Equal(ConfirmationChoice.Cancel, dialog.DefaultChoice);
        Assert.True(dialog.IsDestructive);
        Assert.Equal(Text.Format("Confirm.DeleteTitle", "專案"), dialog.Title);
        Assert.Equal(Text["Confirm.DeleteMessage"], dialog.Message);
        Assert.Equal(Text["Confirm.DeletePrimary"], dialog.PrimaryText);

        _harness.Harness.Confirmation.Shown[0].Result.SetResult(ConfirmationResult.Cancelled);
        await executing;
        Assert.Empty(_harness.Management.Calls);
    }

    [Fact]
    public async Task Deleting_a_label_explains_that_the_mail_only_loses_the_label()
    {
        await StartAsync(Travel);

        Task executing = _harness.ExecuteAsync(CommandIds.FolderDelete);
        ConfirmationDialog dialog = _harness.Harness.Confirmation.Shown.Single().Dialog;
        _harness.Harness.Confirmation.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await executing;

        Assert.Equal(Text["Confirm.DeleteLabelMessage"], dialog.Message);
        Assert.Equal(Text["Confirm.DeleteLabelPrimary"], dialog.PrimaryText);
        Assert.Equal(["delete 26"], _harness.Management.Calls);
        Assert.Equal(Text.Format("Done.DeleteLabel", "旅行"), _harness.Message);
    }

    /// <summary>刪除被伺服器拒絕時，原因就地顯示在對話框中並可以重試，不只靠短暫通知。</summary>
    [Fact]
    public async Task A_failed_delete_asks_again_with_the_reason_and_can_be_retried()
    {
        await StartAsync(Projects);
        _harness.Management.Failure = FolderCommandFailure.Rejected;

        Task executing = _harness.ExecuteAsync(CommandIds.FolderDelete);
        _harness.Harness.Confirmation.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await WaitForDialogsAsync(2);
        ConfirmationDialog retry = _harness.Harness.Confirmation.Shown[1].Dialog;

        Assert.Equal(Text.Format("Confirm.DeleteFailedTitle", "專案"), retry.Title);
        Assert.Equal(Text["Failure.Rejected"], retry.Message);
        Assert.Equal(Text["Confirm.Retry"], retry.PrimaryText);
        Assert.Equal(ConfirmationChoice.Cancel, retry.DefaultChoice);

        _harness.Management.Failure = null;
        _harness.Harness.Confirmation.Shown[1].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await executing;

        Assert.Equal(["delete 16", "delete 16"], _harness.Management.Calls);
        Assert.Equal(Text.Format("Done.Delete", "專案"), _harness.Message);
    }

    [Fact]
    public async Task Emptying_asks_first_and_cannot_be_undone()
    {
        await StartAsync(Trash);

        Task executing = _harness.ExecuteAsync(CommandIds.FolderEmpty);
        ConfirmationDialog dialog = _harness.Harness.Confirmation.Shown.Single().Dialog;
        _harness.Harness.Confirmation.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await executing;

        Assert.Equal(ConfirmationChoice.Cancel, dialog.DefaultChoice);
        Assert.Equal(Text.Format("Confirm.EmptyPrimary", TrashName), dialog.PrimaryText);
        Assert.Equal(["empty 12"], _harness.Management.Calls);
        Assert.Equal(Text.Format("Done.Empty", TrashName), _harness.Message);
        Assert.Empty(_harness.Harness.Undo.Pushed);
        Assert.Null(_harness.Harness.ActionLabel);
    }

    [Fact]
    public async Task Assigning_a_role_highlights_the_current_role_and_writes_the_choice()
    {
        await StartAsync(Trash);

        await _harness.ExecuteAsync(CommandIds.FolderAssignRole);
        FolderRoleViewModel roles = _harness.Roles;

        Assert.True(roles.IsOpen);
        Assert.Equal(FolderRole.Trash, roles.Highlighted?.Role);
        Assert.True(roles.Highlighted?.IsCurrent);
        Assert.Equal(
            [FolderRole.Sent, FolderRole.Drafts, FolderRole.Archive, FolderRole.Junk, FolderRole.Trash, FolderRole.General],
            roles.Items.Select(item => item.Role));

        roles.MoveHighlight(1);
        roles.ChooseHighlighted();
        await roles.CurrentWork;

        Assert.False(roles.IsOpen);
        Assert.Equal(["role 12 General"], _harness.Management.Calls);
        Assert.Equal(Text.Format("Done.UnassignRole", TrashName), _harness.Message);
    }

    [Fact]
    public async Task Choosing_the_current_role_changes_nothing()
    {
        await StartAsync(Trash);
        await _harness.ExecuteAsync(CommandIds.FolderAssignRole);

        _harness.Roles.ChooseHighlighted();
        await _harness.Roles.CurrentWork;

        Assert.Empty(_harness.Management.Calls);
    }

    /// <summary>全部標為已讀是一個可以復原的批次，回饋與郵件操作相同。</summary>
    [Fact]
    public async Task Marking_everything_read_can_be_undone_from_the_toast()
    {
        await StartAsync(Projects);

        await _harness.ExecuteAsync(CommandIds.FolderMarkAllRead);

        (MailActionKind requested, OperationOutcome outcome) = Assert.Single(_harness.Harness.Undo.Pushed);
        Assert.Equal(MailActionKind.MarkRead, requested);
        Assert.Equal(7, outcome.Batch);
        Assert.Equal(MailOperationText.Completed(MailActionKind.MarkRead, outcome), _harness.Message);
        Assert.Equal(MailOperationText.UndoLabel, _harness.Harness.ActionLabel);

        await _harness.Harness.Toasts.InvokeActionAsync();
        Assert.Equal([7L], _harness.Harness.Undo.Undone);
    }

    [Fact]
    public async Task Marking_a_folder_without_unread_mail_says_so_and_adds_nothing_to_undo()
    {
        await StartAsync(Projects);
        _harness.Management.MarkAllReadOutcome = new OperationOutcome(null, [], [], [], CanUndo: false);

        await _harness.ExecuteAsync(CommandIds.FolderMarkAllRead);

        Assert.Equal(Text["Done.NothingUnread"], _harness.Message);
        Assert.Empty(_harness.Harness.Undo.Pushed);
    }

    private async Task StartAsync(FolderTarget target)
    {
        await _harness.LoadAsync();
        _harness.Focus(target);
        await _harness.FolderStatus.CurrentLoad;
    }

    private async Task WaitForDialogsAsync(int count)
    {
        for (int i = 0; i < 100 && _harness.Harness.Confirmation.Shown.Count < count; i++)
        {
            await Task.Yield();
        }

        Assert.Equal(count, _harness.Harness.Confirmation.Shown.Count);
    }
}
