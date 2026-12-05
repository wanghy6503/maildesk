using MailDesk.Core.Operations;
using MailDesk.Desktop.Operations;
using MailDesk.Desktop.Shell;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Folders;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Status;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Folders;

/// <summary>
/// 資料夾與標籤管理介面的組裝：命令的作用對象與可用性、執行者、名稱輸入與指定用途、資料夾窗格的右鍵選單，
/// 以及移動與標籤選擇器的建立列。
/// </summary>
/// <remarks>
/// 沒有資料夾與標籤管理時（以範例資料啟動）只有作用對象與可用性：命令因帳號狀態而不可用，
/// 這時 <see cref="Bindings"/> 等成員為 <see langword="null"/>。只能在介面執行緒上使用。
/// </remarks>
internal sealed class FolderManagementShell
{
    private readonly MailOperationsShell _mailOperations;
    private readonly IPickerFolderCreation? _creation;
    private readonly Action<Exception> _reportFailure;

    public FolderManagementShell(
        FolderCommandTargets targets,
        FolderCommandStatus status,
        FolderTreeViewModel tree,
        SyncStatusViewModel sync,
        MailOperationsShell mailOperations,
        CommandDispatcher commands,
        ShortcutService shortcuts,
        ConfirmationService confirmations,
        ToastService toasts,
        IOverlayPresenter overlays,
        IAnnouncer announcer,
        NotificationBarService notifications,
        ILogger<FolderManagementShell> logger,
        IFolderManagement? management,
        IUndoHistory? undo)
    {
        Targets = targets;
        Status = status;
        _mailOperations = mailOperations;
        Menus = new FolderContextMenus(targets, status, commands, () => shortcuts.Keymap);
        Action<Exception> reportFailure = exception => ReportFailure(logger, notifications, exception);
        _reportFailure = reportFailure;
        if (management is null)
        {
            return;
        }

        Names = new FolderNameViewModel(overlays, management, sync, toasts, announcer, reportFailure);
        Roles = new FolderRoleViewModel(overlays, management, toasts, reportFailure);
        Bindings = new FolderCommandBindings(
            management, status, tree, Names, Roles, confirmations, toasts, announcer, undo, mailOperations.Operations, reportFailure);
        _creation = new PickerFolderCreation(management, sync);
    }

    /// <summary>命令的作用對象；資料夾窗格回報焦點所在與按右鍵的項目。</summary>
    public FolderCommandTargets Targets { get; }

    /// <summary>命令的可用性；工作脈絡與介面從它取得同一個原因。</summary>
    public FolderCommandStatus Status { get; }

    /// <summary>資料夾窗格的右鍵選單。</summary>
    public FolderContextMenus Menus { get; }

    public FolderCommandBindings? Bindings { get; }

    public FolderNameViewModel? Names { get; }

    public FolderRoleViewModel? Roles { get; }

    /// <summary>把命令的執行者綁到登錄表，並接上選擇器的建立列。只呼叫一次。</summary>
    public void Start(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        // 沒有資料夾與標籤管理時（以範例資料啟動）命令以帳號狀態說明不可用，不需要執行者
        if (Bindings is null)
        {
            return;
        }

        Bindings.Bind(registry);
        if (_mailOperations.MovePicker is { } move)
        {
            move.Creation = _creation;
        }

        if (_mailOperations.LabelPicker is { } label)
        {
            label.Creation = _creation;
        }
    }

    /// <summary>
    /// 資料夾窗格中一個節點的右鍵選單項目；讀取失敗時回報並傳回空的清單（不開啟選單）。
    /// </summary>
    public async Task<IReadOnlyList<CommandMenuItem>> MenuForAsync(object node, CancellationToken cancellationToken)
    {
        try
        {
            return await Menus.ExpandAsync(node, cancellationToken);
        }
#pragma warning disable CA1031 // 選單讀取失敗不得讓應用程式結束；失敗經由通知列回報
        catch (Exception exception)
        {
            _reportFailure(exception);
            return [];
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// 非預期的失敗：記錄在診斷日誌，並以通知列告知；短暫通知不能是錯誤的唯一入口。
    /// </summary>
    private static void ReportFailure(ILogger logger, NotificationBarService notifications, Exception exception)
    {
        ShellLog.OperationFailed(logger, exception);
        notifications.Publish(new Notification(
            "mail.operationFailed",
            NotificationSeverity.Error,
            ShellStrings.Table["OperationFailedTitle"],
            ShellStrings.Table["OperationFailedMessage"]));
    }
}
