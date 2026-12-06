using MailDesk.Core.Mailbox;
using MailDesk.Core.Snooze;
using MailDesk.Desktop.Shell;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Operations;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Snooze;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Snooze;

/// <summary>
/// 稍後處理介面的組裝：命令的執行者與可用性、時間選擇器（覆蓋介面）、快速動作的稍後處理，以及主視窗閱讀區的稍後處理通知。
/// </summary>
/// <remarks>
/// 沒有稍後處理的服務時（以範例資料啟動）<see cref="Commands"/> 與 <see cref="Notice"/> 為 <see langword="null"/>：
/// 兩個命令因帳號狀態而不可用，沒有執行者也不會被執行。只能在介面執行緒上使用。
/// </remarks>
internal sealed class SnoozeShell : IDisposable
{
    private readonly ILogger<SnoozeShell> _logger;
    private readonly NotificationBarService _notifications;

    public SnoozeShell(
        ThreadListViewModel list,
        ReadingViewModel reading,
        ToastService toasts,
        IOverlayPresenter overlays,
        NotificationBarService notifications,
        TimeProvider time,
        SynchronizationContext uiContext,
        ILogger<SnoozeShell> logger,
        ISnoozeService? service)
    {
        _logger = logger;
        _notifications = notifications;
        Service = service;
        if (service is null)
        {
            return;
        }

        Commands = new SnoozeCommands(service, list, toasts, overlays, time, ReportFailure);
        Notice = new SnoozeNoticeViewModel(reading, service, Commands, time, uiContext, ReportFailure);
    }

    /// <summary>稍後處理的服務；以範例資料啟動時為 <see langword="null"/>。</summary>
    public ISnoozeService? Service { get; }

    public SnoozeCommands? Commands { get; }

    /// <summary>主視窗閱讀區的稍後處理通知。</summary>
    public SnoozeNoticeViewModel? Notice { get; }

    /// <summary>稍後處理的命令的可用性可能已經改變；在介面執行緒上引發。</summary>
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

    /// <summary>綁定命令的執行者、接上快速動作並開始追蹤閱讀區。只呼叫一次。</summary>
    public void Start(CommandRegistry registry, MailCommandBindings? mail)
    {
        ArgumentNullException.ThrowIfNull(registry);
        Commands?.Bind(registry, mail);
        Notice?.Activate();
    }

    /// <summary>稍後處理的命令此刻的額外不可用原因；其他命令或可用時為 <see langword="null"/>。</summary>
    public string? FindUnavailableReason(string commandId, CommandTarget? target) =>
        Commands?.FindUnavailableReason(commandId, target);

    /// <summary>右鍵選單是否放「取消稍後處理」。</summary>
    public bool AnyKnownSnoozed(IReadOnlyList<ThreadId> threads) => Commands?.AnyKnownSnoozed(threads) ?? false;

    public void Dispose() => Notice?.Dispose();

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
