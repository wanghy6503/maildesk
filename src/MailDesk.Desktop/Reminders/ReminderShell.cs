using MailDesk.Core.Mailbox;
using MailDesk.Core.Reminders;
using MailDesk.Desktop.Shell;
using MailDesk.Presentation.ActivityDetails;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Reminders;
using MailDesk.Presentation.Workspace;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Reminders;

/// <summary>
/// 未回覆提醒介面的組裝：已知的提醒與標題列的需要處理（前往時切到「提醒」並選取那個討論串）、命令的執行者與可用性、
/// 設定提醒的選擇器（覆蓋介面），以及主視窗閱讀區的提醒通知。
/// </summary>
/// <remarks>
/// 沒有提醒的服務時（以範例資料啟動）<see cref="Commands"/> 與 <see cref="Notice"/> 為 <see langword="null"/>：
/// 三個命令因帳號狀態而不可用，沒有執行者也不會被執行。只能在介面執行緒上使用。
/// </remarks>
internal sealed class ReminderShell : IDisposable
{
    private readonly ILogger<ReminderShell> _logger;
    private readonly NotificationBarService _notifications;
    private readonly ReminderBoard? _board;

    public ReminderShell(
        WorkspaceContext workspace,
        ThreadListViewModel list,
        ReadingViewModel reading,
        ToastService toasts,
        AttentionService attention,
        IOverlayPresenter overlays,
        NotificationBarService notifications,
        TimeProvider time,
        SynchronizationContext uiContext,
        ILogger<ReminderShell> logger,
        IReminderService? service)
    {
        _logger = logger;
        _notifications = notifications;
        Service = service;
        if (service is null)
        {
            return;
        }

        var navigation = new ActivityNavigation(workspace, list);
        _board = new ReminderBoard(
            service,
            uiContext,
            ReportFailure,
            attention,
            thread => navigation.ShowAsync(new MailboxView(MailboxViewKind.Reminders), [thread], CancellationToken.None));
        Commands = new ReminderCommands(service, _board, toasts, overlays, time, ReportFailure);
        Notice = new ReminderNoticeViewModel(reading, service, Commands, time, uiContext, ReportFailure);
    }

    /// <summary>提醒的服務；以範例資料啟動時為 <see langword="null"/>。</summary>
    public IReminderService? Service { get; }

    public ReminderCommands? Commands { get; }

    /// <summary>主視窗閱讀區的提醒通知。</summary>
    public ReminderNoticeViewModel? Notice { get; }

    /// <summary>提醒的命令的可用性可能已經改變；在介面執行緒上引發。</summary>
    public event EventHandler? Changed
    {
        add
        {
            if (Commands is not null)
            {
                Commands.Changed += value;
            }
        }

        remove
        {
            if (Commands is not null)
            {
                Commands.Changed -= value;
            }
        }
    }

    /// <summary>綁定命令的執行者、讀取已知的提醒（登記需要處理）並開始追蹤閱讀區。只呼叫一次。</summary>
    public void Start(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        Commands?.Bind(registry);
        _board?.Start();
        Notice?.Activate();
    }

    /// <summary>提醒的命令此刻的額外不可用原因；其他命令或可用時為 <see langword="null"/>。</summary>
    public string? FindUnavailableReason(string commandId, CommandTarget? target) =>
        Commands?.FindUnavailableReason(commandId, target);

    /// <summary>右鍵選單是否放「取消提醒」。</summary>
    public bool AnyActive(IReadOnlyList<ThreadId> threads) => Commands?.AnyActive(threads) ?? false;

    /// <summary>右鍵選單是否放「已看過」。</summary>
    public bool AnyNeedsAttention(IReadOnlyList<ThreadId> threads) => Commands?.AnyNeedsAttention(threads) ?? false;

    public void Dispose()
    {
        Notice?.Dispose();
        _board?.Dispose();
    }

    /// <summary>寫入或讀取失敗：記錄在診斷日誌，並以通知列告知；短暫通知不能是錯誤的唯一入口。</summary>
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
