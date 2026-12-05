using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sync;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Folders;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Operations;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Folders;

/// <summary>
/// 一組接好的資料夾管理介面：假的資料夾與標籤管理、可以發布帳號狀態的同步服務，加上操作介面的整組元件
/// （短暫通知、確認對話框、復原堆疊、選擇器）。命令的工作脈絡與外殼相同：資料夾的作用對象與額外原因來自資料夾管理。
/// </summary>
internal sealed class FolderHarness : IDisposable
{
    public FolderHarness(MailboxView? view = null)
    {
        Harness = new OperationHarness(view);
        Status = Mail.Sync(SyncService);
        SyncService.Publish(Ops.Work, AccountSyncState.Synced);
        SyncService.Publish(Ops.Personal, AccountSyncState.Synced);
        Targets = new FolderCommandTargets(Harness.Workspace);
        FolderStatus = new FolderCommandStatus(Management, Targets, Status, Harness.Directory, new InlineSynchronizationContext(), Harness.Failures.Add);
        Names = new FolderNameViewModel(Harness.Overlays, Management, Status, Harness.Toasts, Harness.Announcer, Harness.Failures.Add);
        Roles = new FolderRoleViewModel(Harness.Overlays, Management, Harness.Toasts, Harness.Failures.Add);
        Bindings = new FolderCommandBindings(
            Management, FolderStatus, Harness.Tree, Names, Roles, Harness.Confirmations, Harness.Toasts, Harness.Announcer, Harness.Undo, Harness.Service, Harness.Failures.Add);
        Bindings.Bind(Harness.Registry);
        Context = new FolderCommandContext(Targets, FolderStatus);
        Commands = new CommandDispatcher(Harness.Registry, Context);
        Menus = new FolderContextMenus(Targets, FolderStatus, Commands, () => new ShortcutService(Harness.Registry, new InMemoryShortcutSettingsStore()).Keymap);
        Creation = new PickerFolderCreation(Management, Status);
    }

    public OperationHarness Harness { get; }

    public FakeMailSyncService SyncService { get; } = new();

    public SyncStatusViewModel Status { get; }

    public FakeFolderManagement Management { get; } = new();

    public FolderCommandTargets Targets { get; }

    public FolderCommandStatus FolderStatus { get; }

    public FolderNameViewModel Names { get; }

    public FolderRoleViewModel Roles { get; }

    public FolderCommandBindings Bindings { get; }

    public FolderCommandContext Context { get; }

    public CommandDispatcher Commands { get; }

    public FolderContextMenus Menus { get; }

    public PickerFolderCreation Creation { get; }

    /// <summary>目前短暫通知的訊息；沒有通知時為 <see langword="null"/>。</summary>
    public string? Message => Harness.Message;

    /// <summary>讓資料夾窗格載入兩個帳號的資料夾樹。</summary>
    public Task LoadAsync() => Harness.LoadAsync();

    /// <summary>導覽擁有焦點，作用對象是這個項目（如同鍵盤焦點移到它上面）。</summary>
    public FolderTarget Focus(FolderTarget target)
    {
        Harness.Workspace.Focus.NotifyFocused(FocusRegion.Navigation, target);
        Targets.Focused = target;
        return target;
    }

    /// <summary>執行一個命令並等它完成；不可用時回傳原因。</summary>
    public async Task<CommandAvailability> ExecuteAsync(string commandId)
    {
        CommandAvailability result = Commands.Execute(commandId);
        await Bindings.CurrentWork;
        return result;
    }

    public void Dispose()
    {
        FolderStatus.Dispose();
        Targets.Dispose();
        Status.Dispose();
        Harness.Dispose();
    }
}

/// <summary>與外殼相同的工作脈絡：資料夾的作用對象來自 <see cref="FolderCommandTargets"/>，額外的原因來自資料夾管理與郵件操作。</summary>
internal sealed class FolderCommandContext(FolderCommandTargets targets, FolderCommandStatus status) : ICommandContext
{
    public MailAccountState AccountState { get; set; } = MailAccountState.Operable;

    public CommandTarget? GetTarget(CommandTargetKind kind) => kind == CommandTargetKind.Folder ? targets.CommandTarget : null;

    public string? FindUnavailableReason(string commandId, CommandTarget? target) => status.FindUnavailableReason(commandId, target);
}

/// <summary>由測試決定事實、名稱規則與每個命令結果的資料夾與標籤管理，記錄每一次呼叫。</summary>
internal sealed class FakeFolderManagement : IFolderManagement
{
    public Dictionary<FolderTarget, FolderCommandFacts> Facts { get; } = [];

    public FolderNamingRules Rules { get; set; } = new('/', ["專案", "Work"], null);

    public List<string> Calls { get; } = [];

    /// <summary>建立、更名與刪除的結果；預設成功，建立時傳回 <see cref="CreatedId"/>。</summary>
    public FolderCommandFailure? Failure { get; set; }

    /// <summary>建立、更名與刪除擲出的例外；設定時優先於 <see cref="Failure"/>。</summary>
    public Exception? Throw { get; set; }

    public FolderId CreatedId { get; set; } = new(500);

    /// <summary>設定時，建立、更名與刪除要等它完成才回傳結果，測試可以觀察進行中的狀態。</summary>
    public TaskCompletionSource? Gate { get; set; }

    public OperationOutcome MarkAllReadOutcome { get; set; } =
        new(7, [new ThreadId(1), new ThreadId(2)], [], [], CanUndo: true) { Action = MailActionKind.MarkRead };

    public OperationOutcome EmptyOutcome { get; set; } = new(8, [new ThreadId(3)], [], [], CanUndo: false);

    /// <summary>預設的事實：已連線、可以操作的一般資料夾，有檢查點與郵件。</summary>
    public static FolderCommandFacts General(FolderRole role = FolderRole.General) => new()
    {
        Target = FolderTargetKind.Collection,
        CanOperate = true,
        IsConnected = true,
        HasOperationLog = true,
        Role = role,
        HasCheckpoint = true,
        HasMessages = true,
    };

    public FakeFolderManagement With(FolderTarget target, FolderCommandFacts facts)
    {
        Facts[target] = facts;
        return this;
    }

    public ValueTask<FolderCommandFacts?> GetFactsAsync(FolderTarget target, CancellationToken cancellationToken) =>
        ValueTask.FromResult<FolderCommandFacts?>(Facts.TryGetValue(target, out FolderCommandFacts? facts)
            ? facts
            : target.Kind switch
            {
                FolderTargetKind.Account => new FolderCommandFacts { Target = FolderTargetKind.Account, CanOperate = true, IsConnected = true, HasOperationLog = true },
                FolderTargetKind.CrossAccountView => new FolderCommandFacts { Target = FolderTargetKind.CrossAccountView, CanOperate = true, IsConnected = true, HasOperationLog = true },
                _ => General(),
            });

    public ValueTask<FolderNamingRules?> GetNamingRulesAsync(AccountId account, FolderId? parent, CancellationToken cancellationToken) =>
        ValueTask.FromResult<FolderNamingRules?>(Rules);

    public async ValueTask<FolderCommandResult> CreateAsync(AccountId account, FolderId? parent, string name, CancellationToken cancellationToken)
    {
        Calls.Add($"create {account.Value} {parent?.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "top"} {name}");
        return await ResultAsync(CreatedId);
    }

    public async ValueTask<FolderCommandResult> RenameAsync(FolderId collection, string name, CancellationToken cancellationToken)
    {
        Calls.Add($"rename {collection.Value} {name}");
        return await ResultAsync(null);
    }

    public async ValueTask<FolderCommandResult> DeleteAsync(FolderId collection, CancellationToken cancellationToken)
    {
        Calls.Add($"delete {collection.Value}");
        return await ResultAsync(null);
    }

    public ValueTask AssignRoleAsync(FolderId collection, FolderRole role, CancellationToken cancellationToken)
    {
        Calls.Add($"role {collection.Value} {role}");
        return ValueTask.CompletedTask;
    }

    public ValueTask<OperationOutcome> EmptyAsync(FolderId collection, CancellationToken cancellationToken)
    {
        Calls.Add($"empty {collection.Value}");
        return ValueTask.FromResult(EmptyOutcome);
    }

    public ValueTask<OperationOutcome> MarkAllReadAsync(FolderTarget target, CancellationToken cancellationToken)
    {
        Calls.Add($"markAllRead {target.Kind} {target.Id?.Value ?? (long?)target.Account?.Value}");
        return ValueTask.FromResult(MarkAllReadOutcome);
    }

    private async Task<FolderCommandResult> ResultAsync(FolderId? created)
    {
        if (Gate is { } gate)
        {
            await gate.Task;
        }

        if (Throw is { } exception)
        {
            throw exception;
        }

        return Failure is { } failure ? FolderCommandResult.Failed(failure) : FolderCommandResult.Success(created);
    }
}
