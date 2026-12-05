using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;

namespace MailDesk.Core.Tests.Operations;

/// <summary>
/// 資料夾與標籤管理的命令在每種資料夾窗格項目與帳號狀態下適用與否、可用與否，以及不可用的原因。
/// </summary>
public sealed class FolderCommandAvailabilityTests
{
    /// <summary>一般資料夾，帳號已連線、可以操作、有操作日誌，而且資料夾有檢查點與郵件。</summary>
    private static FolderCommandFacts General => new()
    {
        Target = FolderTargetKind.Collection,
        CanOperate = true,
        IsConnected = true,
        HasOperationLog = true,
        Role = FolderRole.General,
        HasCheckpoint = true,
        HasMessages = true,
    };

    public static TheoryData<FolderCommandKind, FolderTargetKind, bool> AppliesRows => new()
    {
        { FolderCommandKind.Create, FolderTargetKind.Account, true },
        { FolderCommandKind.Rename, FolderTargetKind.Account, false },
        { FolderCommandKind.Delete, FolderTargetKind.Account, false },
        { FolderCommandKind.Empty, FolderTargetKind.Account, false },
        { FolderCommandKind.AssignRole, FolderTargetKind.Account, false },
        { FolderCommandKind.MarkAllRead, FolderTargetKind.Account, false },
        { FolderCommandKind.MarkAllRead, FolderTargetKind.CrossAccountView, true },
        { FolderCommandKind.Create, FolderTargetKind.CrossAccountView, false },
        { FolderCommandKind.Rename, FolderTargetKind.CrossAccountView, false },
        { FolderCommandKind.Delete, FolderTargetKind.CrossAccountView, false },
        { FolderCommandKind.Empty, FolderTargetKind.CrossAccountView, false },
        { FolderCommandKind.AssignRole, FolderTargetKind.CrossAccountView, false },
        { FolderCommandKind.Create, FolderTargetKind.Collection, true },
        { FolderCommandKind.Rename, FolderTargetKind.Collection, true },
        { FolderCommandKind.Delete, FolderTargetKind.Collection, true },
        { FolderCommandKind.Empty, FolderTargetKind.Collection, true },
        { FolderCommandKind.AssignRole, FolderTargetKind.Collection, true },
        { FolderCommandKind.MarkAllRead, FolderTargetKind.Collection, true },
    };

    public static TheoryData<FolderRole, FolderCommandUnavailableReason?> RenameRows => new()
    {
        { FolderRole.General, null },
        { FolderRole.Inbox, FolderCommandUnavailableReason.Inbox },
        { FolderRole.Sent, FolderCommandUnavailableReason.HasRole },
        { FolderRole.Drafts, FolderCommandUnavailableReason.HasRole },
        { FolderRole.Archive, FolderCommandUnavailableReason.HasRole },
        { FolderRole.Junk, FolderCommandUnavailableReason.HasRole },
        { FolderRole.Trash, FolderCommandUnavailableReason.HasRole },
    };

    public static TheoryData<FolderRole, FolderCommandUnavailableReason?> EmptyRows => new()
    {
        { FolderRole.Trash, null },
        { FolderRole.Junk, null },
        { FolderRole.General, FolderCommandUnavailableReason.NotTrashOrJunk },
        { FolderRole.Inbox, FolderCommandUnavailableReason.NotTrashOrJunk },
        { FolderRole.Archive, FolderCommandUnavailableReason.NotTrashOrJunk },
    };

    [Theory]
    [MemberData(nameof(AppliesRows))]
    public void Each_command_applies_only_to_the_folder_pane_items_that_can_carry_it(
        FolderCommandKind command,
        FolderTargetKind target,
        bool expected) =>
        Assert.Equal(expected, FolderCommandAvailability.Applies(command, General with { Target = target }));

    /// <summary>標籤沒有自己的郵件可以清空，用途也只屬於資料夾，所以右鍵選單對標籤不放這兩項。</summary>
    [Theory]
    [InlineData(FolderCommandKind.Empty)]
    [InlineData(FolderCommandKind.AssignRole)]
    public void Emptying_and_assigning_a_role_do_not_apply_to_a_label(FolderCommandKind command) =>
        Assert.False(FolderCommandAvailability.Applies(command, General with { IsLabel = true, UsesLabels = true }));

    [Theory]
    [InlineData(FolderCommandKind.MarkAllRead)]
    [InlineData(FolderCommandKind.Create)]
    [InlineData(FolderCommandKind.Rename)]
    [InlineData(FolderCommandKind.Delete)]
    [InlineData(FolderCommandKind.Empty)]
    [InlineData(FolderCommandKind.AssignRole)]
    public void A_disabled_account_makes_every_command_unavailable(FolderCommandKind command) =>
        Assert.Equal(
            FolderCommandUnavailableReason.AccountUnavailable,
            FolderCommandAvailability.Evaluate(command, General with { CanOperate = false, Role = FolderRole.Trash }));

    /// <summary>建立、更名與刪除在命令連線上立即執行，所以帳號不是同步中或已同步時不可用。</summary>
    [Theory]
    [InlineData(FolderCommandKind.Create)]
    [InlineData(FolderCommandKind.Rename)]
    [InlineData(FolderCommandKind.Delete)]
    public void Commands_that_run_on_the_server_right_away_need_a_connected_account(FolderCommandKind command) =>
        Assert.Equal(
            FolderCommandUnavailableReason.AccountNotConnected,
            FolderCommandAvailability.Evaluate(command, General with { IsConnected = false }));

    /// <summary>清空與全部標為已讀寫進日誌，離線時照樣可以排入。</summary>
    [Theory]
    [InlineData(FolderCommandKind.MarkAllRead)]
    [InlineData(FolderCommandKind.Empty)]
    public void Commands_that_become_operations_stay_available_while_the_account_is_offline(FolderCommandKind command) =>
        Assert.Null(FolderCommandAvailability.Evaluate(command, General with { IsConnected = false, Role = FolderRole.Trash }));

    [Theory]
    [InlineData(FolderCommandKind.MarkAllRead)]
    [InlineData(FolderCommandKind.Empty)]
    public void Commands_that_become_operations_need_an_operation_log(FolderCommandKind command) =>
        Assert.Equal(
            FolderCommandUnavailableReason.OperationsUnavailable,
            FolderCommandAvailability.Evaluate(command, General with { HasOperationLog = false, Role = FolderRole.Trash }));

    [Theory]
    [MemberData(nameof(RenameRows))]
    public void Only_a_general_collection_can_be_renamed(FolderRole role, FolderCommandUnavailableReason? expected) =>
        Assert.Equal(expected, FolderCommandAvailability.Evaluate(FolderCommandKind.Rename, General with { Role = role }));

    [Theory]
    [MemberData(nameof(RenameRows))]
    public void Only_a_general_collection_can_be_deleted(FolderRole role, FolderCommandUnavailableReason? expected) =>
        Assert.Equal(expected, FolderCommandAvailability.Evaluate(FolderCommandKind.Delete, General with { Role = role }));

    [Fact]
    public void A_collection_with_children_cannot_be_deleted() =>
        Assert.Equal(
            FolderCommandUnavailableReason.HasChildren,
            FolderCommandAvailability.Evaluate(FolderCommandKind.Delete, General with { HasChildren = true }));

    /// <summary>未結束的操作以它為來源、目的地或標籤時不能刪除，否則那些意圖會失去落腳處。</summary>
    [Fact]
    public void A_collection_an_open_operation_still_needs_cannot_be_deleted() =>
        Assert.Equal(
            FolderCommandUnavailableReason.UsedByOpenOperation,
            FolderCommandAvailability.Evaluate(FolderCommandKind.Delete, General with { UsedByOpenOperation = true }));

    /// <summary>有下層與被操作使用同時成立時，先說明下層，使用者處理完才會看到另一個原因。</summary>
    [Fact]
    public void Having_children_is_reported_before_an_open_operation() =>
        Assert.Equal(
            FolderCommandUnavailableReason.HasChildren,
            FolderCommandAvailability.Evaluate(FolderCommandKind.Delete, General with { HasChildren = true, UsedByOpenOperation = true }));

    [Theory]
    [MemberData(nameof(EmptyRows))]
    public void Only_trash_and_junk_can_be_emptied(FolderRole role, FolderCommandUnavailableReason? expected) =>
        Assert.Equal(expected, FolderCommandAvailability.Evaluate(FolderCommandKind.Empty, General with { Role = role }));

    [Fact]
    public void A_folder_without_a_checkpoint_cannot_be_emptied() =>
        Assert.Equal(
            FolderCommandUnavailableReason.NotSynced,
            FolderCommandAvailability.Evaluate(FolderCommandKind.Empty, General with { Role = FolderRole.Trash, HasCheckpoint = false }));

    [Fact]
    public void A_folder_without_messages_cannot_be_emptied() =>
        Assert.Equal(
            FolderCommandUnavailableReason.AlreadyEmpty,
            FolderCommandAvailability.Evaluate(FolderCommandKind.Empty, General with { Role = FolderRole.Junk, HasMessages = false }));

    [Fact]
    public void An_account_that_uses_labels_cannot_assign_a_role() =>
        Assert.Equal(
            FolderCommandUnavailableReason.LabelAccount,
            FolderCommandAvailability.Evaluate(FolderCommandKind.AssignRole, General with { UsesLabels = true }));

    [Fact]
    public void The_inbox_cannot_be_given_another_role() =>
        Assert.Equal(
            FolderCommandUnavailableReason.Inbox,
            FolderCommandAvailability.Evaluate(FolderCommandKind.AssignRole, General with { Role = FolderRole.Inbox }));

    /// <summary>已經有角色的資料夾仍然可以改成別的用途，使用者就是在重新指定。</summary>
    [Theory]
    [InlineData(FolderRole.General)]
    [InlineData(FolderRole.Sent)]
    [InlineData(FolderRole.Archive)]
    [InlineData(FolderRole.Trash)]
    public void A_folder_other_than_the_inbox_can_be_given_a_role(FolderRole role) =>
        Assert.Null(FolderCommandAvailability.Evaluate(FolderCommandKind.AssignRole, General with { Role = role }));

    /// <summary>全部標為已讀對任何集合與跨帳號檢視都可用，不看角色。</summary>
    [Theory]
    [InlineData(FolderRole.General)]
    [InlineData(FolderRole.Inbox)]
    [InlineData(FolderRole.Trash)]
    public void Marking_everything_read_is_available_whatever_the_role(FolderRole role) =>
        Assert.Null(FolderCommandAvailability.Evaluate(FolderCommandKind.MarkAllRead, General with { Role = role }));

    [Fact]
    public void Creating_a_folder_under_an_account_node_only_needs_a_connected_account()
    {
        var facts = new FolderCommandFacts { Target = FolderTargetKind.Account, CanOperate = true, IsConnected = true };
        Assert.Null(FolderCommandAvailability.Evaluate(FolderCommandKind.Create, facts));
    }

    /// <summary>使用標籤的帳號建立的是標籤：可以建立在最上層或另一個標籤之下，系統資料夾之下不行。</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void An_account_that_uses_labels_creates_only_under_a_label(bool isLabel, bool expected) =>
        Assert.Equal(
            expected,
            FolderCommandAvailability.Applies(FolderCommandKind.Create, General with { UsesLabels = true, IsLabel = isLabel, Role = isLabel ? FolderRole.General : FolderRole.Trash }));

    /// <summary>資料夾窗格的每種項目。</summary>
    public enum Item
    {
        Inbox,
        Sent,
        Drafts,
        Archive,
        Junk,
        Trash,
        General,
        WithChildren,
        UsedByOperation,
        Label,
        LabelWithRole,
        CrossAccountView,
        AccountNode,
    }

    /// <summary>帳號的狀態：已連線、離線（可以排入日誌、不能立即執行）、停用。</summary>
    public enum State
    {
        Connected,
        Offline,
        Disabled,
    }

    /// <summary>
    /// 每個命令在每種項目上的結果：<c>-</c> 是不適用（右鍵選單不放），<c>ok</c> 是可用，其他是不可用的原因。
    /// 欄位依 <see cref="Commands"/> 的順序。
    /// </summary>
    public static TheoryData<Item, State, string> Matrix => new()
    {
        // 全部標為已讀、新增、重新命名、刪除、清空、指定用途
        { Item.Inbox, State.Connected, "ok ok Inbox Inbox NotTrashOrJunk Inbox" },
        { Item.Sent, State.Connected, "ok ok HasRole HasRole NotTrashOrJunk ok" },
        { Item.Drafts, State.Connected, "ok ok HasRole HasRole NotTrashOrJunk ok" },
        { Item.Archive, State.Connected, "ok ok HasRole HasRole NotTrashOrJunk ok" },
        { Item.Junk, State.Connected, "ok ok HasRole HasRole ok ok" },
        { Item.Trash, State.Connected, "ok ok HasRole HasRole ok ok" },
        { Item.General, State.Connected, "ok ok ok ok NotTrashOrJunk ok" },
        { Item.WithChildren, State.Connected, "ok ok ok HasChildren NotTrashOrJunk ok" },
        { Item.UsedByOperation, State.Connected, "ok ok ok UsedByOpenOperation NotTrashOrJunk ok" },
        { Item.Label, State.Connected, "ok ok ok ok - -" },
        { Item.LabelWithRole, State.Connected, "ok ok HasRole HasRole - -" },
        { Item.CrossAccountView, State.Connected, "ok - - - - -" },
        { Item.AccountNode, State.Connected, "- ok - - - -" },

        // 離線：立即執行的命令以帳號的狀態說明，寫進日誌的命令照樣可用
        { Item.Trash, State.Offline, "ok AccountNotConnected AccountNotConnected AccountNotConnected ok ok" },
        { Item.General, State.Offline, "ok AccountNotConnected AccountNotConnected AccountNotConnected NotTrashOrJunk ok" },
        { Item.Label, State.Offline, "ok AccountNotConnected AccountNotConnected AccountNotConnected - -" },
        { Item.AccountNode, State.Offline, "- AccountNotConnected - - - -" },

        // 停用：換哪個項目都不會讓命令可用，所以每個適用的命令都說明帳號
        { Item.Trash, State.Disabled, "AccountUnavailable AccountUnavailable AccountUnavailable AccountUnavailable AccountUnavailable AccountUnavailable" },
        { Item.Label, State.Disabled, "AccountUnavailable AccountUnavailable AccountUnavailable AccountUnavailable - -" },
        { Item.CrossAccountView, State.Disabled, "AccountUnavailable - - - - -" },
        { Item.AccountNode, State.Disabled, "- AccountUnavailable - - - -" },
    };

    private static FolderCommandKind[] Commands =>
    [
        FolderCommandKind.MarkAllRead,
        FolderCommandKind.Create,
        FolderCommandKind.Rename,
        FolderCommandKind.Delete,
        FolderCommandKind.Empty,
        FolderCommandKind.AssignRole,
    ];

    [Theory]
    [MemberData(nameof(Matrix))]
    public void Every_command_on_every_kind_of_item_has_the_expected_availability(Item item, State state, string expected)
    {
        FolderCommandFacts facts = FactsOf(item) with
        {
            CanOperate = state != State.Disabled,
            IsConnected = state == State.Connected,
        };

        string actual = string.Join(' ', Commands.Select(command =>
            !FolderCommandAvailability.Applies(command, facts) ? "-" : FolderCommandAvailability.Evaluate(command, facts)?.ToString() ?? "ok"));

        Assert.Equal(expected, actual);
    }

    private static FolderCommandFacts FactsOf(Item item) => item switch
    {
        Item.Inbox => General with { Role = FolderRole.Inbox },
        Item.Sent => General with { Role = FolderRole.Sent },
        Item.Drafts => General with { Role = FolderRole.Drafts },
        Item.Archive => General with { Role = FolderRole.Archive },
        Item.Junk => General with { Role = FolderRole.Junk },
        Item.Trash => General with { Role = FolderRole.Trash },
        Item.WithChildren => General with { HasChildren = true },
        Item.UsedByOperation => General with { UsedByOpenOperation = true },
        Item.Label => General with { IsLabel = true, UsesLabels = true },
        Item.LabelWithRole => General with { IsLabel = true, UsesLabels = true, Role = FolderRole.Sent },
        Item.CrossAccountView => new FolderCommandFacts { Target = FolderTargetKind.CrossAccountView, HasOperationLog = true },
        Item.AccountNode => new FolderCommandFacts { Target = FolderTargetKind.Account, HasOperationLog = true },
        _ => General,
    };

    [Fact]
    public void Evaluating_a_command_that_does_not_apply_is_a_programming_error() =>
        Assert.Throws<ArgumentException>(() =>
            FolderCommandAvailability.Evaluate(FolderCommandKind.Rename, General with { Target = FolderTargetKind.Account }));
}

/// <summary>名稱的規則與完整路徑的組成。</summary>
public sealed class FolderNamesTests
{
    private static readonly string[] Siblings = ["Work", "專案"];

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void An_empty_name_is_rejected(string name) =>
        Assert.Equal(FolderNameProblem.Empty, FolderNames.Check(name, '/', Siblings));

    [Fact]
    public void A_name_containing_the_delimiter_is_rejected() =>
        Assert.Equal(FolderNameProblem.ContainsSeparator, FolderNames.Check("a/b", '/', Siblings));

    /// <summary>伺服器沒有階層時沒有分隔字元可以觸犯。</summary>
    [Fact]
    public void Without_a_delimiter_any_character_is_allowed() =>
        Assert.Null(FolderNames.Check("a/b", null, Siblings));

    [Theory]
    [InlineData("Work")]
    [InlineData("work")]
    [InlineData("  WORK  ")]
    public void A_name_that_matches_a_sibling_ignoring_case_is_rejected(string name) =>
        Assert.Equal(FolderNameProblem.Duplicate, FolderNames.Check(name, '/', Siblings));

    [Fact]
    public void A_name_that_differs_from_every_sibling_is_accepted() =>
        Assert.Null(FolderNames.Check("  Archive 2024 ", '/', Siblings));

    [Fact]
    public void A_folder_at_the_top_level_gets_the_personal_namespace_prefix() =>
        Assert.Equal("INBOX.Work", FolderNames.FullPath(null, " Work ", '.', "INBOX."));

    [Fact]
    public void A_folder_under_a_parent_extends_the_parent_path() =>
        Assert.Equal("INBOX.Work/2024", FolderNames.FullPath("INBOX.Work", "2024", '/', "INBOX."));

    [Fact]
    public void A_folder_under_a_parent_needs_a_delimiter() =>
        Assert.Throws<ArgumentException>(() => FolderNames.FullPath("Work", "2024", null, string.Empty));

    [Theory]
    [InlineData("INBOX.Work.2024", '.', "2024")]
    [InlineData("Work", '.', "Work")]
    [InlineData("INBOX.Work", null, "INBOX.Work")]
    public void The_name_is_the_last_segment_of_the_path(string path, char? separator, string expected) =>
        Assert.Equal(expected, FolderNames.LastSegment(path, separator));

    [Theory]
    [InlineData("INBOX.Work.2024", '.', "2025", "INBOX.Work.2025")]
    [InlineData("Work", '.', "Projects", "Projects")]
    [InlineData("INBOX.Work", null, "Projects", "Projects")]
    public void Renaming_changes_only_the_last_segment(string path, char? separator, string name, string expected) =>
        Assert.Equal(expected, FolderNames.WithLastSegment(path, name, separator));
}
