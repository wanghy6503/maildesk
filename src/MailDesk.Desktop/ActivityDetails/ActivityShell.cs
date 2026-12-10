using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Presentation.ActivityDetails;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Workspace;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.ActivityDetails;

/// <summary>
/// 活動明細與需要處理的組裝：活動明細的內容（狀態列的活動面板）、標題列的需要處理、狀態列的等待送出，
/// 以及主視窗與獨立閱讀視窗閱讀區的行內通知與待同步圖示。
/// </summary>
/// <remarks>
/// 沒有操作日誌時（以範例資料啟動）一切都是空的：活動明細只有「沒有等待送出的變更」、行內通知與圖示永遠不出現。
/// 只能在介面執行緒上使用。
/// </remarks>
internal sealed partial class ActivityShell : IDisposable
{
    private readonly IOperationActivity? _operations;
    private readonly TimeProvider _time;
    private readonly SynchronizationContext _ui;
    private readonly NotificationBarService _notifications;
    private readonly ILogger _logger;

    public ActivityShell(
        IMailboxDirectory directory,
        SyncStatusViewModel sync,
        StatusBarService statusBar,
        AttentionService attention,
        NotificationBarService notifications,
        ToastService toasts,
        WorkspaceContext workspace,
        ThreadListViewModel list,
        ReadingViewModel reading,
        TimeProvider time,
        SynchronizationContext uiContext,
        ILogger<ActivityShell> logger,
        IOperationActivity? operations,
        IThreadReader? threads)
    {
        _operations = operations;
        _time = time;
        _ui = uiContext;
        _notifications = notifications;
        _logger = logger;
        ViewModel = new ActivityViewModel(operations, directory, sync, statusBar, attention, time, uiContext, ReportFailure)
        {
            ShowThreads = new ActivityNavigation(workspace, list).ShowAsync,
            Threads = threads,
            ShowUnavailableReason = reason => toasts.Show(new Toast(reason)),
        };
        ReadingNotice = CreateReadingNotice(reading);
    }

    /// <summary>活動明細的內容；狀態列的活動面板與標題列的需要處理都經由它。</summary>
    public ActivityViewModel ViewModel { get; }

    /// <summary>主視窗閱讀區的行內通知與待同步圖示。</summary>
    public ReadingActivityNotice ReadingNotice { get; }

    /// <summary>開始讀取日誌並追蹤它的改變。只呼叫一次。</summary>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        Task activity = ViewModel.ActivateAsync(cancellationToken);
        Task notice = ReadingNotice.ActivateAsync(cancellationToken);
        return Task.WhenAll(activity, notice);
    }

    /// <summary>
    /// 為獨立閱讀視窗的閱讀區建立行內通知與待同步圖示，並開始追蹤；視窗關閉時處置傳回的物件。
    /// </summary>
    public ReadingActivityNotice CreateStandaloneNotice(ReadingViewModel reading, CancellationToken cancellationToken)
    {
        ReadingActivityNotice notice = CreateReadingNotice(reading);
        _ = notice.ActivateAsync(cancellationToken);
        return notice;
    }

    public void Dispose()
    {
        ReadingNotice.Dispose();
        ViewModel.Dispose();
    }

    private ReadingActivityNotice CreateReadingNotice(ReadingViewModel reading) =>
        new(reading, ViewModel, _operations, _time, _ui, ReportFailure);

    /// <summary>
    /// 讀取、重試、放棄或顯示郵件失敗：記錄在診斷日誌，並以通知列告知；同一個問題只有一則。
    /// </summary>
    private void ReportFailure(Exception exception)
    {
        LogFailure(exception);
        _notifications.Publish(new Notification(
            "operations.activityFailed",
            NotificationSeverity.Error,
            ActivityText.ActionFailedTitle,
            ActivityText.ActionFailedMessage));
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Reading or handling the operations waiting to be sent failed")]
    private partial void LogFailure(Exception exception);
}
