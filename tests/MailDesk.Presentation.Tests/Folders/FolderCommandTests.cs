using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sync;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Folders;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Operations;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Folders;

/// <summary>
/// 資料夾與標籤管理的命令：作用對象、可用性與原因（命令列、右鍵選單與命令面板同一個原因）、
/// Delete 在導覽作用域遮蔽刪除郵件，以及資料夾窗格的右鍵選單。
/// </summary>
public sealed class FolderCommandTests : IDisposable
{
    private static readonly FolderTarget Inbox = FolderTarget.ForCollection(Ops.Work, Ops.Inbox);
    private static readonly FolderTarget Trash = FolderTarget.ForCollection(Ops.Work, Ops.Trash);
    private static readonly FolderTarget Projects = FolderTarget.ForCollection(Ops.Work, Ops.Projects);
    private static readonly FolderTarget Travel = FolderTarget.ForCollection(Ops.Personal, Ops.Travel);
    private static readonly FolderTarget WorkAccount = FolderTarget.ForAccount(Ops.Work);
    private static readonly FolderTarget Unified = FolderTarget.ForCrossAccountView(MailboxViewKind.UnifiedInbox);

    private readonly FolderHarness _harness = new();

    public FolderCommandTests() => _harness.Management
        .With(Inbox, FakeFolderManagement.General(FolderRole.Inbox))
        .With(Trash, FakeFolderManagement.General(FolderRole.Trash))
        .With(Travel, FakeFolderManagement.General() with { IsLabel = true, UsesLabels = true });

    private static StringTable Text { get; } = StringTable.For<FolderManagementStrings>();

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void Without_the_navigation_as_the_last_content_region_the_commands_ask_for_a_folder()
    {
        _harness.Harness.Workspace.Focus.NotifyFocused(FocusRegion.List, null);

        CommandAvailability availability = _harness.Commands.GetAvailability(CommandIds.FolderRename);

        Assert.Equal(Ops.CommandText["Unavailable.SelectFolder"], availability.Reason);
    }

    /// <summary>還沒回報焦點所在的項目時，作用對象是目前檢視在資料夾窗格中的項目。</summary>
    [Fact]
    public void The_current_view_is_the_target_until_the_shell_reports_a_focused_item()
    {
        using var harness = new FolderHarness(Ops.FolderView(Ops.Projects));
        harness.Harness.Workspace.Focus.NotifyFocused(FocusRegion.Navigation, null);

        Assert.Equal(Projects, harness.Targets.Current);

        harness.Targets.Focused = WorkAccount;
        Assert.Equal(WorkAccount, harness.Targets.Current);

        // 切換檢視之後回到新檢視的項目
        harness.Harness.Workspace.NavigateTo(new MailboxView(MailboxViewKind.Starred));
        Assert.Equal(FolderTarget.ForCrossAccountView(MailboxViewKind.Starred), harness.Targets.Current);
    }

    public static TheoryData<string, string, string?> Reasons => new()
    {
        { "inbox", CommandIds.FolderRename, "Unavailable.Inbox" },
        { "inbox", CommandIds.FolderDelete, "Unavailable.Inbox" },
        { "inbox", CommandIds.FolderAssignRole, "Unavailable.Inbox" },
        { "inbox", CommandIds.FolderEmpty, "Unavailable.NotTrashOrJunk" },
        { "inbox", CommandIds.FolderMarkAllRead, null },
        { "trash", CommandIds.FolderEmpty, null },
        { "trash", CommandIds.FolderRename, "Unavailable.HasRole" },
        { "projects", CommandIds.FolderRename, null },
        { "projects", CommandIds.FolderCreate, null },
        { "label", CommandIds.FolderEmpty, "Unavailable.NotApplicable" },
        { "label", CommandIds.FolderAssignRole, "Unavailable.NotApplicable" },
        { "account", CommandIds.FolderCreate, null },
        { "account", CommandIds.FolderRename, "Unavailable.NotApplicable" },
        { "unified", CommandIds.FolderMarkAllRead, null },
        { "unified", CommandIds.FolderDelete, "Unavailable.NotApplicable" },
    };

    [Theory]
    [MemberData(nameof(Reasons))]
    public async Task Each_command_is_available_or_explains_why_not_for_the_focused_item(string item, string commandId, string? reasonKey)
    {
        FolderTarget target = item switch
        {
            "inbox" => Inbox,
            "trash" => Trash,
            "projects" => Projects,
            "label" => Travel,
            "account" => WorkAccount,
            _ => Unified,
        };
        _harness.Focus(target);
        await _harness.FolderStatus.CurrentLoad;

        CommandAvailability availability = _harness.Commands.GetAvailability(commandId);

        Assert.Equal(reasonKey is null ? null : Text[reasonKey], availability.Reason);
    }

    /// <summary>帳號不是同步中或已同步時，立即執行的命令以帳號目前的狀態說明；寫進日誌的命令照樣可用。</summary>
    [Fact]
    public async Task An_offline_account_explains_itself_for_commands_that_need_the_server()
    {
        _harness.SyncService.Publish(Ops.Work, AccountSyncState.Offline);
        _harness.Focus(Trash);
        await _harness.FolderStatus.CurrentLoad;

        CommandAvailability create = _harness.Commands.GetAvailability(CommandIds.FolderCreate);

        Assert.Equal(_harness.Status.For(Ops.Work).Message, create.Reason);
        Assert.False(string.IsNullOrEmpty(create.Reason));
        Assert.True(_harness.Commands.GetAvailability(CommandIds.FolderEmpty).IsAvailable);
        Assert.True(_harness.Commands.GetAvailability(CommandIds.FolderMarkAllRead).IsAvailable);
    }

    [Fact]
    public async Task A_disabled_account_makes_every_folder_command_unavailable()
    {
        _harness.SyncService.Publish(Ops.Work, AccountSyncState.Disabled);
        _harness.Focus(Trash);
        await _harness.FolderStatus.CurrentLoad;

        Assert.Equal(Text["Unavailable.AccountUnavailable"], _harness.Commands.GetAvailability(CommandIds.FolderEmpty).Reason);
        Assert.Equal(Text["Unavailable.AccountUnavailable"], _harness.Commands.GetAvailability(CommandIds.FolderMarkAllRead).Reason);
    }

    /// <summary>以範例資料啟動或還沒有帳號時，原因與郵件操作相同，先於作用對象。</summary>
    [Theory]
    [InlineData(MailAccountState.SampleData, "Unavailable.SampleData")]
    [InlineData(MailAccountState.NoAccounts, "Unavailable.NoAccounts")]
    public void Without_an_operable_account_folder_commands_say_so_first(MailAccountState state, string key)
    {
        _harness.Context.AccountState = state;

        Assert.Equal(Ops.CommandText[key], _harness.Commands.GetAvailability(CommandIds.FolderCreate).Reason);
    }

    /// <summary>事實還沒讀到時，可用性只看項目的種類；執行時重新讀取再判斷，不可用就以短暫通知說明而不做任何事。</summary>
    [Fact]
    public async Task Executing_rechecks_with_fresh_facts_and_explains_instead_of_acting()
    {
        // 讀到的事實是一般的資料夾；之後它在伺服器上被偵測成收件匣，但還沒重新讀取
        _harness.Management.Facts[Inbox] = FakeFolderManagement.General();
        _harness.Focus(Inbox);
        await _harness.FolderStatus.CurrentLoad;
        _harness.Management.Facts[Inbox] = FakeFolderManagement.General(FolderRole.Inbox);

        CommandAvailability before = await _harness.ExecuteAsync(CommandIds.FolderDelete);

        Assert.True(before.IsAvailable);

        Assert.Equal(Text["Unavailable.Inbox"], _harness.Message);
        Assert.Empty(_harness.Harness.Confirmation.Shown);
        Assert.Empty(_harness.Management.Calls);
    }

    [Fact]
    public async Task Availability_changes_when_the_facts_of_the_target_are_read()
    {
        int changes = 0;
        _harness.FolderStatus.Changed += (_, _) => changes++;

        _harness.Focus(Trash);
        await _harness.FolderStatus.CurrentLoad;

        Assert.True(changes > 0);
        Assert.Equal(FolderRole.Trash, _harness.FolderStatus.FactsFor(Trash)?.Role);
    }

    /// <summary>Delete 在導覽擁有焦點時刪除資料夾，在清單擁有焦點時刪除郵件。</summary>
    [Theory]
    [InlineData(CommandScope.Navigation, CommandIds.FolderDelete)]
    [InlineData(CommandScope.List, CommandIds.Delete)]
    [InlineData(CommandScope.Reading, CommandIds.Delete)]
    public void Delete_resolves_by_the_region_that_has_focus(CommandScope focus, string expected)
    {
        CommandHarness harness = new();

        KeyResolution resolution = harness.Press("Delete", focus);

        Assert.Equal(expected, resolution.CommandId);
    }

    [Theory]
    [InlineData("F2", CommandIds.FolderRename)]
    [InlineData("Ctrl+Shift+E", CommandIds.FolderCreate)]
    public void Folder_shortcuts_resolve_in_the_navigation(string chord, string expected)
    {
        CommandHarness harness = new();

        Assert.Equal(expected, harness.Press(chord, CommandScope.Navigation).CommandId);
        Assert.NotEqual(expected, harness.Press(chord, CommandScope.List).CommandId);
    }

    public static TheoryData<string, string[]> Menus => new()
    {
        { "projects", [CommandIds.FolderMarkAllRead, "-", CommandIds.FolderCreate, CommandIds.FolderRename, CommandIds.FolderDelete, "-", CommandIds.FolderEmpty, CommandIds.FolderAssignRole, "-", CommandIds.FolderExport] },
        { "label", [CommandIds.FolderMarkAllRead, "-", CommandIds.FolderCreate, CommandIds.FolderRename, CommandIds.FolderDelete, "-", CommandIds.FolderExport] },
        { "account", [CommandIds.FolderCreate, "-", CommandIds.FolderRemoveAccount] },
        { "unified", [CommandIds.FolderMarkAllRead] },
    };

    /// <summary>不適用的命令不放；適用但此刻不可用的放進選單、停用並帶原因。</summary>
    [Theory]
    [MemberData(nameof(Menus))]
    public void The_folder_pane_menu_holds_only_the_commands_that_apply(string item, string[] expected)
    {
        FolderCommandFacts facts = item switch
        {
            "projects" => FakeFolderManagement.General(),
            "label" => FakeFolderManagement.General() with { IsLabel = true, UsesLabels = true },
            "account" => new FolderCommandFacts { Target = FolderTargetKind.Account },
            _ => new FolderCommandFacts { Target = FolderTargetKind.CrossAccountView },
        };

        Assert.Equal(expected, FolderMenus.For(facts).Entries);
    }

    /// <summary>右鍵或鍵盤要求選單時，項目成為作用對象，事實讀完才展開，所以停用的項目帶的是這個項目的原因。</summary>
    [Fact]
    public async Task Opening_the_menu_on_an_item_makes_it_the_target_and_disables_what_it_cannot_do()
    {
        await _harness.LoadAsync();
        _harness.Harness.Workspace.Focus.NotifyFocused(FocusRegion.Navigation, null);

        IReadOnlyList<CommandMenuItem> items = await _harness.Menus.ExpandAsync(_harness.Harness.Node(Ops.Work, Ops.Inbox), TestContext.Current.CancellationToken);

        Assert.Equal(Inbox, _harness.Targets.Current);
        CommandMenuCommand[] commands = [.. items.OfType<CommandMenuCommand>()];
        Assert.Equal(
            [CommandIds.FolderMarkAllRead, CommandIds.FolderCreate, CommandIds.FolderRename, CommandIds.FolderDelete, CommandIds.FolderEmpty, CommandIds.FolderAssignRole, CommandIds.FolderExport],
            commands.Select(command => command.CommandId));
        Assert.True(commands[0].IsAvailable);
        CommandMenuCommand rename = commands.Single(command => command.CommandId == CommandIds.FolderRename);
        Assert.False(rename.IsAvailable);
        Assert.Equal(Text["Unavailable.Inbox"], rename.UnavailableReason);
        Assert.Equal("F2", rename.ShortcutText);
    }

    [Fact]
    public async Task The_menu_of_an_account_node_offers_a_new_folder_at_the_top_level_and_removing_the_account()
    {
        await _harness.LoadAsync();
        _harness.Harness.Workspace.Focus.NotifyFocused(FocusRegion.Navigation, null);

        IReadOnlyList<CommandMenuItem> items = await _harness.Menus.ExpandAsync(_harness.Harness.Account(Ops.Work), TestContext.Current.CancellationToken);
        Assert.Equal([CommandIds.FolderCreate, CommandIds.FolderRemoveAccount], items.OfType<CommandMenuCommand>().Select(command => command.CommandId));
        CommandMenuCommand create = items.OfType<CommandMenuCommand>().First();
        create.Execute();
        await _harness.Bindings.CurrentWork;

        Assert.Equal(WorkAccount, _harness.Targets.Current);
        Assert.Same(_harness.Names, Assert.Single(_harness.Harness.Overlays.Shown));
        Assert.Equal(FolderNameMode.Create, _harness.Names.Mode);
        Assert.Contains(Mail.WorkAccount.Name, _harness.Names.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_node_that_is_not_a_folder_pane_item_has_no_menu() =>
        Assert.Empty(await _harness.Menus.ExpandAsync(new object(), TestContext.Current.CancellationToken));
}
