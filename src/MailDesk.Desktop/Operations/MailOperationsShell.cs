using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Settings;
using MailDesk.Desktop.Shell;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Operations;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Workspace;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Operations;

/// <summary>
/// 郵件操作介面的組裝：可用性、命令的執行者、兩個選擇器、快速動作、拖放與主視窗的自動標已讀。
/// </summary>
/// <remarks>
/// 沒有操作日誌時（以範例資料啟動，或郵件操作與復原堆疊沒有註冊）只有可用性：郵件操作因帳號狀態或沒有執行者而不可用，
/// <c>edit.undo</c> 因沒有可以復原的操作而不可用；這時 <see cref="Operations"/> 等成員為 <see langword="null"/>。
/// 只能在介面執行緒上使用。
/// </remarks>
internal sealed class MailOperationsShell : IDisposable
{
    private readonly WorkspaceContext _workspace;
    private readonly ReadingViewModel _reading;
    private readonly ISettingsStore _settings;
    private readonly TimeProvider _time;
    private readonly SynchronizationContext _ui;
    private readonly NotificationBarService _notifications;
    private readonly ILogger _logger;

    public MailOperationsShell(
        WorkspaceOperationFacts facts,
        MailCommandAvailability availability,
        WorkspaceContext workspace,
        ThreadListViewModel list,
        ReadingViewModel reading,
        CommandDispatcher commands,
        ISettingsStore settings,
        TimeProvider time,
        SynchronizationContext uiContext,
        ToastService toasts,
        ConfirmationService confirmations,
        IOverlayPresenter overlays,
        IAnnouncer announcer,
        IThreadLabels labels,
        NotificationBarService notifications,
        ILogger<MailOperationsShell> logger,
        IMailOperations? operations,
        IUndoHistory? undo)
    {
        Facts = facts;
        Availability = availability;
        _workspace = workspace;
        _reading = reading;
        _settings = settings;
        _time = time;
        _ui = uiContext;
        _notifications = notifications;
        _logger = logger;
        DropExpansion = new DropHoverExpansion(time, uiContext);
        if (operations is null || undo is null)
        {
            return;
        }

        Operations = new MailOperationService(operations, undo, facts, workspace, toasts, confirmations, ReportFailure);
        Bindings = new MailCommandBindings(Operations, list, ReportFailure);
        MovePicker = new MovePickerViewModel(overlays, facts, workspace, announcer, Operations, ReportFailure);
        LabelPicker = new LabelPickerViewModel(overlays, facts, labels, announcer, Operations, ReportFailure);
        QuickActions = new QuickActionsViewModel(settings, commands, Bindings);
        Drops = new MailDropTargets(facts, workspace, Bindings);
        AutoMarkRead = new AutoMarkRead(reading, Operations, settings, time, uiContext, workspace, ReportFailure);

        Bindings.OpenMovePicker = MovePicker.Open;
        Bindings.OpenLabelPicker = LabelPicker.Open;
        Bindings.ResolveLastMessage = thread => _reading.Thread == thread ? _reading.LastMessage : null;
    }

    /// <summary>郵件操作需要的事實；帳號目錄改變時自動更新。</summary>
    public WorkspaceOperationFacts Facts { get; }

    /// <summary>郵件操作與復原的額外可用性；命令的工作脈絡與介面都從它取得同一個原因。</summary>
    public MailCommandAvailability Availability { get; }

    public MailOperationService? Operations { get; }

    public MailCommandBindings? Bindings { get; }

    public MovePickerViewModel? MovePicker { get; }

    public LabelPickerViewModel? LabelPicker { get; }

    public QuickActionsViewModel? QuickActions { get; }

    public MailDropTargets? Drops { get; }

    /// <summary>拖曳時懸停在收合的資料夾上一段時間後展開它。</summary>
    public DropHoverExpansion DropExpansion { get; }

    /// <summary>主視窗閱讀區的自動標已讀；設定介面以它改變延遲。</summary>
    public AutoMarkRead? AutoMarkRead { get; }

    /// <summary>把郵件操作與復原的執行者綁到登錄表，並開始讀取帳號目錄。只呼叫一次。</summary>
    public Task StartAsync(CommandRegistry registry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(registry);
        if (Bindings is not null)
        {
            Bindings.Bind(registry);
        }
        else
        {
            // 沒有復原堆疊時復原一律不可用（原因由可用性說明），執行者只是讓命令完整
            registry.Bind(CommandIds.Undo, _ => { });
        }

        return Facts.ActivateAsync(cancellationToken);
    }

    /// <summary>
    /// 為獨立閱讀視窗的閱讀區接上自動標已讀；沒有操作日誌時為 <see langword="null"/>。視窗關閉時處置傳回的物件。
    /// 延遲跟隨主視窗的自動標已讀：在設定中改變時，開著的視窗立即套用。
    /// </summary>
    public IDisposable? CreateAutoMarkRead(ReadingViewModel reading) =>
        Operations is null ? null : new AutoMarkRead(reading, Operations, _settings, _time, _ui, workspace: null, ReportFailure, owner: AutoMarkRead);

    /// <summary>
    /// 清單右鍵選單的內容：依目前的選取決定已讀與星號的項目，垃圾郵件的檢視放「不是垃圾郵件」；
    /// <paramref name="snoozed"/>（選取中有稍後處理中的討論串）時另外放「取消稍後處理」，<paramref name="reminder"/>（有提醒）時放「取消提醒」，
    /// <paramref name="reminderDue"/>（有已觸發而未看過的提醒）時放「已看過」。
    /// </summary>
    public CommandMenu ThreadListMenu(bool snoozed = false, bool reminder = false, bool reminderDue = false)
    {
        IReadOnlyList<ThreadId> threads = _workspace.SelectedThreads;
        return MailMenus.ThreadList(
            Bindings?.ReadKind(threads) ?? MailActionKind.MarkRead,
            Bindings?.StarKind(threads) ?? MailActionKind.Star,
            Availability.CurrentPlacement() == MailViewPlacement.Junk,
            snoozed,
            reminder,
            reminderDue);
    }

    public void Dispose()
    {
        DropExpansion.Dispose();
        AutoMarkRead?.Dispose();
        Bindings?.Dispose();
        Availability.Dispose();
        Facts.Dispose();
    }

    /// <summary>
    /// 寫入或復原失敗：記錄在診斷日誌，並以通知列告知；短暫通知不能是錯誤的唯一入口。
    /// </summary>
    private void ReportFailure(Exception exception)
    {
        ShellLog.OperationFailed(_logger, exception);
        _notifications.Publish(new Notification(
            "mail.operationFailed",
            NotificationSeverity.Error,
            ShellStrings.Table["OperationFailedTitle"],
            ShellStrings.Table["OperationFailedMessage"]));
    }
}
