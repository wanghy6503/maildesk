using System.Runtime.InteropServices;
using System.Windows.Threading;
using MailDesk.Desktop.Integration;
using MailDesk.Presentation.Notifications;
using Microsoft.Extensions.Logging;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace MailDesk.Desktop.Notifications;

/// <summary>
/// <see cref="INotificationPresenter"/> 的 Windows 實作：以應用程式使用者模型識別碼建立通知器，
/// 通知以識別字（<c>Tag</c> 與 <c>Group</c>）指稱，因此可以取代與移除，包含通知中心裡的。
/// </summary>
/// <remarks>
/// <para>
/// 不註冊 COM 啟動器、也不註冊自訂協定：按下通知的處理只在應用程式執行中進行，
/// 應用程式結束時 <see cref="RemoveAll"/> 把通知中心裡 MailDesk 的通知清掉。
/// </para>
/// <para>
/// 系統在自己的執行緒上引發通知的啟動事件，這裡排回建立時的介面執行緒再引發 <see cref="Activated"/>。
/// </para>
/// <para>只能在介面執行緒上呼叫。</para>
/// </remarks>
public sealed partial class WindowsNotificationPresenter : INotificationPresenter, INotificationSystemState, IDisposable
{
    /// <summary>同一個應用程式的通知共用的群組，移除全部時以它指稱。</summary>
    public const string Group = "MailDesk.NewMail";

    /// <summary>Windows 的通知設定頁。</summary>
    public const string SystemSettingsUri = "ms-settings:notifications";

    private readonly AppIdentity _identity;
    private readonly AppUserModelRegistration _registration;
    private readonly Func<string, bool> _open;
    private readonly ILogger<WindowsNotificationPresenter> _logger;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly Dictionary<string, ToastNotification> _shown = new(StringComparer.Ordinal);
    private ToastNotifier? _notifier;
    private bool _disposed;

    /// <param name="identity">目前的應用程式使用者模型識別碼；通知以它歸屬到 MailDesk。</param>
    /// <param name="registration">應用程式識別的註冊；第一次顯示通知時建立。</param>
    /// <param name="open">以系統的關聯開啟一個位址（系統的通知設定）。</param>
    /// <param name="logger">記錄。</param>
    public WindowsNotificationPresenter(
        AppIdentity identity,
        AppUserModelRegistration registration,
        Func<string, bool> open,
        ILogger<WindowsNotificationPresenter> logger)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(registration);
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(logger);
        _identity = identity;
        _registration = registration;
        _open = open;
        _logger = logger;
    }

    /// <inheritdoc/>
    public event EventHandler<NotificationActivatedEventArgs>? Activated;

    /// <inheritdoc/>
    public bool AreNotificationsAllowed
    {
        get
        {
            try
            {
                return Notifier() is not { } notifier || notifier.Setting == NotificationSetting.Enabled;
            }
            catch (COMException)
            {
                // 讀不到設定時不把不確定當成關閉：通知照常送出，由 Windows 決定要不要顯示
                return true;
            }
        }
    }

    /// <inheritdoc/>
    public void Show(NewMailNotification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        if (_disposed || Notifier() is not { } notifier)
        {
            return;
        }

        try
        {
            var xml = new XmlDocument();
            xml.LoadXml(NotificationToastXml.Build(notification));
            var toast = new ToastNotification(xml) { Tag = notification.Tag, Group = Group };
            toast.Activated += OnActivated;
            _shown[notification.Tag] = toast;
            notifier.Show(toast);
        }
        catch (Exception exception) when (exception is COMException or ArgumentException)
        {
            LogShowFailed(_logger, exception);
        }
    }

    /// <inheritdoc/>
    public void Remove(string tag)
    {
        ArgumentException.ThrowIfNullOrEmpty(tag);
        if (_shown.Remove(tag, out ToastNotification? toast))
        {
            toast.Activated -= OnActivated;
        }

        try
        {
            ToastNotificationManager.History.Remove(tag, Group, _identity.AppUserModelId);
        }
        catch (COMException exception)
        {
            LogRemoveFailed(_logger, exception);
        }
    }

    /// <inheritdoc/>
    public void RemoveAll()
    {
        foreach (ToastNotification toast in _shown.Values)
        {
            toast.Activated -= OnActivated;
        }

        _shown.Clear();
        try
        {
            ToastNotificationManager.History.Clear(_identity.AppUserModelId);
        }
        catch (COMException exception)
        {
            LogRemoveFailed(_logger, exception);
        }
    }

    /// <inheritdoc/>
    public bool OpenSystemSettings() => _open(SystemSettingsUri);

    /// <summary>停止處理通知的啟動；通知中心裡的通知由 <see cref="RemoveAll"/> 清除。</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (ToastNotification toast in _shown.Values)
        {
            toast.Activated -= OnActivated;
        }

        _shown.Clear();
    }

    /// <summary>
    /// 建立（或取回）通知器，並在第一次使用時建立應用程式識別的註冊。
    /// 系統拒絕建立時為 <see langword="null"/>，呼叫端當成不顯示通知。
    /// </summary>
    private ToastNotifier? Notifier()
    {
        if (_notifier is not null)
        {
            return _notifier;
        }

        _registration.Ensure();
        try
        {
            _notifier = ToastNotificationManager.CreateToastNotifier(_identity.AppUserModelId);
        }
        catch (COMException exception)
        {
            LogNotifierUnavailable(_logger, exception);
        }

        return _notifier;
    }

    private void OnActivated(ToastNotification sender, object args)
    {
        string tag = sender.Tag;
        string action = args is ToastActivatedEventArgs activated && !string.IsNullOrEmpty(activated.Arguments)
            ? activated.Arguments
            : NotificationActions.Open;
        _dispatcher.BeginInvoke(() =>
        {
            if (!_disposed)
            {
                Activated?.Invoke(this, new NotificationActivatedEventArgs(tag, action));
            }
        });
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A new mail notification could not be shown")]
    private static partial void LogShowFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A new mail notification could not be removed from the notification centre")]
    private static partial void LogRemoveFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Windows did not provide a toast notifier; new mail notifications are not shown in this run")]
    private static partial void LogNotifierUnavailable(ILogger logger, Exception exception);
}
