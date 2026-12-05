using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Operations;

namespace MailDesk.Presentation.Folders;

/// <summary>
/// 資料夾與標籤管理的命令執行者：全部標為已讀、新增、重新命名、刪除、清空與指定用途。
/// </summary>
/// <remarks>
/// <para>
/// 每個命令在執行之前重新讀取作用對象的事實再判斷一次可用性（命令列上的結果可能是讀取之前的），
/// 不可用時以短暫通知說明原因，不做任何事。刪除與清空先確認：預設按鈕是取消，按鈕文字說明結果；
/// 刪除時伺服器拒絕或連線中斷，原因就地顯示在對話框中並可以重試。
/// </para>
/// <para>
/// 新增與重新命名開啟名稱輸入，指定用途開啟用途的選擇，兩者都是覆蓋介面。全部標為已讀是一個可以復原的批次，
/// 完成時的短暫通知與郵件操作相同（數量、復原按鈕）；清空不能復原。
/// </para>
/// <para>所有成員都必須在介面執行緒上呼叫。</para>
/// </remarks>
public sealed class FolderCommandBindings
{
    private readonly IFolderManagement _management;
    private readonly FolderCommandStatus _status;
    private readonly FolderTreeViewModel _tree;
    private readonly FolderNameViewModel _names;
    private readonly FolderRoleViewModel _roles;
    private readonly ConfirmationService _confirmations;
    private readonly ToastService _toasts;
    private readonly IAnnouncer _announcer;
    private readonly IUndoHistory? _undo;
    private readonly MailOperationService? _operations;
    private readonly Action<Exception> _onFailure;
    private readonly StringTable _text = FolderManagementStrings.Table;

    /// <param name="management">資料夾與標籤管理。</param>
    /// <param name="status">命令的可用性；執行之前以它重新讀取事實。</param>
    /// <param name="tree">資料夾窗格；名稱、上層與帳號取自它。</param>
    /// <param name="names">新增與重新命名的名稱輸入。</param>
    /// <param name="roles">指定用途的選擇。</param>
    /// <param name="confirmations">刪除與清空的確認。</param>
    /// <param name="toasts">完成或不可用時的短暫通知。</param>
    /// <param name="announcer">螢幕助讀程式；刪除進行中會被朗讀。</param>
    /// <param name="undo">復原堆疊；全部標為已讀的批次加入它。沒有時不能復原。</param>
    /// <param name="operations">郵件操作的入口；短暫通知上的「復原」經由它執行並回報。沒有時通知不帶復原。</param>
    /// <param name="onFailure">非預期的失敗時呼叫。</param>
    public FolderCommandBindings(
        IFolderManagement management,
        FolderCommandStatus status,
        FolderTreeViewModel tree,
        FolderNameViewModel names,
        FolderRoleViewModel roles,
        ConfirmationService confirmations,
        ToastService toasts,
        IAnnouncer announcer,
        IUndoHistory? undo,
        MailOperationService? operations,
        Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(management);
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(roles);
        ArgumentNullException.ThrowIfNull(confirmations);
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(announcer);
        ArgumentNullException.ThrowIfNull(onFailure);
        _management = management;
        _status = status;
        _tree = tree;
        _names = names;
        _roles = roles;
        _confirmations = confirmations;
        _toasts = toasts;
        _announcer = announcer;
        _undo = undo;
        _operations = operations;
        _onFailure = onFailure;
    }

    /// <summary>最近一次執行；供呼叫端等待或觀察失敗。</summary>
    public Task CurrentWork { get; private set; } = Task.CompletedTask;

    /// <summary>把資料夾與標籤管理的命令綁到登錄表。</summary>
    public void Bind(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        foreach (string commandId in (string[])
            [
                CommandIds.FolderMarkAllRead,
                CommandIds.FolderCreate,
                CommandIds.FolderRename,
                CommandIds.FolderDelete,
                CommandIds.FolderEmpty,
                CommandIds.FolderAssignRole,
            ])
        {
            FolderCommandKind kind = FolderCommandStatus.KindOf(commandId)!.Value;
            registry.Bind(commandId, target => Run(kind, FolderCommandTargets.TargetOf(target!)));
        }
    }

    /// <summary>執行一個命令並觀察失敗；右鍵選單之外的入口（例如測試）也經由它執行。</summary>
    public void Run(FolderCommandKind command, FolderTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        CurrentWork = Observe(ExecuteAsync(command, target));
    }

    private async Task ExecuteAsync(FolderCommandKind command, FolderTarget target)
    {
        // 命令列上的可用性可能是讀取之前的結果，執行之前以最新的事實再判斷一次
        if (await _status.RefreshAsync(target, CancellationToken.None) is not { } facts)
        {
            return;
        }

        if (_status.Reason(command, target, facts) is { } reason)
        {
            _toasts.Show(new Toast(reason));
            return;
        }

        switch (command)
        {
            case FolderCommandKind.MarkAllRead:
                await MarkAllReadAsync(target);
                break;
            case FolderCommandKind.Create:
                OpenCreate(target, facts);
                break;
            case FolderCommandKind.Rename:
                OpenRename(target);
                break;
            case FolderCommandKind.Delete:
                await DeleteAsync(target, facts);
                break;
            case FolderCommandKind.Empty:
                await EmptyAsync(target);
                break;
            case FolderCommandKind.AssignRole:
                _roles.Open(target.Id!.Value, NameOf(target), facts.Role);
                break;
        }
    }

    private async Task MarkAllReadAsync(FolderTarget target)
    {
        OperationOutcome outcome = await _management.MarkAllReadAsync(target, CancellationToken.None);
        if (outcome.Batch is null && outcome.Skipped.Count == 0)
        {
            _toasts.Show(new Toast(_text["Done.NothingUnread"]));
            return;
        }

        // 與郵件操作的回饋相同：一個可以復原的批次，通知帶「復原」
        UndoEntry? entry = _undo?.Push(MailActionKind.MarkRead, outcome);
        FeedbackAction? undo = entry is { } pushed && _operations is { } operations
            ? new FeedbackAction(MailOperationText.UndoLabel, () => operations.UndoAsync(pushed.Batch, CancellationToken.None), _onFailure)
            : null;
        _toasts.Show(new Toast(MailOperationText.Completed(MailActionKind.MarkRead, outcome), undo));
    }

    private void OpenCreate(FolderTarget target, FolderCommandFacts facts)
    {
        AccountId account = target.Account!.Value;
        string location = target.Kind == FolderTargetKind.Account ? AccountName(account) : NameOf(target);
        _names.OpenForCreate(account, target.Kind == FolderTargetKind.Collection ? target.Id : null, facts.UsesLabels, location);
    }

    private void OpenRename(FolderTarget target)
    {
        FolderNodeViewModel? node = Find(target.Id!.Value, out FolderNodeViewModel? parent);
        _names.OpenForRename(target.Account!.Value, target.Id!.Value, parent?.Id, node?.Name ?? string.Empty, node?.IsLabel ?? false);
    }

    /// <summary>
    /// 確認之後刪除；伺服器拒絕或連線中斷時，以原因為內容再問一次，使用者可以重試或取消。
    /// </summary>
    private async Task DeleteAsync(FolderTarget target, FolderCommandFacts facts)
    {
        string name = NameOf(target);
        ConfirmationRequest request = new(
            _text.Format(facts.IsLabel ? "Confirm.DeleteLabelTitle" : "Confirm.DeleteTitle", name),
            _text[facts.IsLabel ? "Confirm.DeleteLabelMessage" : "Confirm.DeleteMessage"],
            _text[facts.IsLabel ? "Confirm.DeleteLabelPrimary" : "Confirm.DeletePrimary"])
        {
            IsDestructive = true,
        };

        while (true)
        {
            if ((await _confirmations.ConfirmAsync(request)).Choice != ConfirmationChoice.Primary)
            {
                return;
            }

            _announcer.Announce(_text.Format("Delete.Working", name));
            FolderCommandResult result;
            try
            {
                result = await _management.DeleteAsync(target.Id!.Value, CancellationToken.None);
            }
            catch (InvalidOperationException)
            {
                // 對話框開著的期間條件改變了（例如有新的操作以它為目的地）：以最新的原因說明
                FolderCommandFacts? latest = await _status.RefreshAsync(target, CancellationToken.None);
                _toasts.Show(new Toast((latest is null ? null : _status.Reason(FolderCommandKind.Delete, target, latest)) ?? _text["Failure.NotFound"]));
                return;
            }

            if (result.Succeeded)
            {
                _toasts.Show(new Toast(_text.Format(facts.IsLabel ? "Done.DeleteLabel" : "Done.Delete", name)));
                return;
            }

            request = request with
            {
                Title = _text.Format("Confirm.DeleteFailedTitle", name),
                Message = FolderText.Failure(result.Failure!.Value, _tree.Accounts.FirstOrDefault(node => node.Id == target.Account)?.Status),
                PrimaryText = _text["Confirm.Retry"],
            };
        }
    }

    private async Task EmptyAsync(FolderTarget target)
    {
        string name = NameOf(target);
        ConfirmationResult choice = await _confirmations.ConfirmAsync(new ConfirmationRequest(
            _text.Format("Confirm.EmptyTitle", name),
            _text.Format("Confirm.EmptyMessage", name),
            _text.Format("Confirm.EmptyPrimary", name))
        {
            IsDestructive = true,
        });
        if (choice.Choice != ConfirmationChoice.Primary)
        {
            return;
        }

        // 清空不能復原，所以不加入復原堆疊；離線時照樣排入，帳號恢復後送出
        OperationOutcome outcome = await _management.EmptyAsync(target.Id!.Value, CancellationToken.None);
        _toasts.Show(new Toast(_text.Format(outcome.Batch is null ? "Done.EmptyNothing" : "Done.Empty", name)));
    }

    /// <summary>項目的顯示名稱：資料夾窗格中的名稱（有角色的是角色的在地化名稱）。</summary>
    private string NameOf(FolderTarget target) => target.Kind switch
    {
        FolderTargetKind.Collection => Find(target.Id!.Value, out _)?.Name ?? string.Empty,
        FolderTargetKind.Account => AccountName(target.Account!.Value),
        _ => _tree.CrossAccountItems.FirstOrDefault(item => item.Kind == target.View)?.Name ?? string.Empty,
    };

    private string AccountName(AccountId account) =>
        _tree.Accounts.FirstOrDefault(node => node.Id == account)?.Name ?? string.Empty;

    /// <summary>資料夾窗格中的節點與它的上層；不在樹中時為 <see langword="null"/>。</summary>
    private FolderNodeViewModel? Find(FolderId collection, out FolderNodeViewModel? parent)
    {
        foreach (AccountNodeViewModel account in _tree.Accounts)
        {
            if (Find(account.Folders, null, collection, out parent) is { } found)
            {
                return found;
            }
        }

        parent = null;
        return null;
    }

    private static FolderNodeViewModel? Find(
        IEnumerable<FolderNodeViewModel> nodes,
        FolderNodeViewModel? owner,
        FolderId collection,
        out FolderNodeViewModel? parent)
    {
        foreach (FolderNodeViewModel node in nodes)
        {
            if (node.Id == collection)
            {
                parent = owner;
                return node;
            }

            if (Find(node.Children, node, collection, out parent) is { } found)
            {
                return found;
            }
        }

        parent = null;
        return null;
    }

    private async Task Observe(Task work)
    {
        try
        {
            await work;
        }
#pragma warning disable CA1031 // 命令不得因為背景工作失敗而讓應用程式結束；失敗交給呼叫端回報
        catch (Exception exception)
        {
            _onFailure(exception);
        }
#pragma warning restore CA1031
    }
}
