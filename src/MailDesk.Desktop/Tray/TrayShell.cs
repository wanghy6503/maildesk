using System.Windows;
using MailDesk.Desktop.Integration;
using MailDesk.Desktop.Startup;
using MailDesk.Desktop.Taskbar;
using MailDesk.Presentation.Launch;
using MailDesk.Presentation.Tray;

namespace MailDesk.Desktop.Tray;

/// <summary>主視窗把關閉與結束交給系統匣處理。</summary>
internal interface IMainWindowExit
{
    /// <summary>這次關閉主視窗是不是改為縮到系統匣；已經在結束中時一律為 <see langword="false"/>。</summary>
    bool MinimisesToTray { get; }

    /// <summary>主視窗已經縮到系統匣；第一次時說明 MailDesk 仍在執行。</summary>
    void MinimisedToTray();

    /// <summary>主視窗已經關閉：走共同的結束流程。</summary>
    void MainWindowClosed();
}

/// <summary>
/// 系統匣、工作列徽章與跳躍清單的承載，也是主視窗關閉時的行為：啟動流程建立一次，之後由它決定關閉主視窗是縮到系統匣還是結束。
/// </summary>
/// <remarks>只能在介面執行緒上使用。</remarks>
internal sealed class TrayShell : IMainWindowExit, IDisposable
{
    private readonly TrayViewModel _view;
    private readonly TraySettingsService _settings;
    private readonly ApplicationShutdown _shutdown;
    private readonly ILaunchShell _launch;
    private readonly AppIdentity _identity;
    private TrayIconHost? _icon;
    private UnreadBadge? _badge;
    private Window? _window;
    private bool _disposed;

    /// <param name="view">系統匣與徽章的呈現模型。</param>
    /// <param name="settings">系統匣的偏好。</param>
    /// <param name="shutdown">共同的結束流程。</param>
    /// <param name="launch">主視窗的操作；關閉系統匣圖示時用它把隱藏的主視窗叫回來。</param>
    /// <param name="identity">目前的執行檔與設定檔；跳躍清單的命令列用它。</param>
    public TrayShell(
        TrayViewModel view,
        TraySettingsService settings,
        ApplicationShutdown shutdown,
        ILaunchShell launch,
        AppIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(shutdown);
        ArgumentNullException.ThrowIfNull(launch);
        ArgumentNullException.ThrowIfNull(identity);
        _view = view;
        _settings = settings;
        _shutdown = shutdown;
        _launch = launch;
        _identity = identity;
    }

    /// <summary>系統匣目前是否顯示圖示；以 <c>--background</c> 啟動時，圖示關閉就照常顯示主視窗。</summary>
    public bool IsIconVisible => _settings.IsIconVisible;

    /// <inheritdoc/>
    public bool MinimisesToTray => !_shutdown.IsExiting && _settings.MinimisesToTrayOnClose;

    /// <summary>
    /// 建立系統匣圖示、工作列徽章與跳躍清單，並接上主視窗的關閉行為。主視窗顯示之前呼叫一次。
    /// </summary>
    public void Start(MainWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);
        _window = window;
        _icon = new TrayIconHost(_view);
        _badge = new UnreadBadge(window, _view);
        if (Application.Current is { } application)
        {
            JumpListSetup.Apply(application, _identity);
        }

        window.Exit = this;
        _settings.Changed += OnSettingsChanged;
    }

    /// <inheritdoc/>
    public void MinimisedToTray()
    {
        if (_settings.TakeRunningInTrayNotice())
        {
            _icon?.ShowNotice(TrayStrings.Get("RunningInTrayTitle"), TrayStrings.Get("RunningInTrayMessage"));
        }
    }

    /// <inheritdoc/>
    public void MainWindowClosed()
    {
        Dispose();
        _shutdown.OnMainWindowClosed();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _settings.Changed -= OnSettingsChanged;
        _badge?.Dispose();
        _icon?.Dispose();
        _view.Dispose();
    }

    /// <summary>
    /// 關掉系統匣圖示時，隱藏在系統匣的主視窗要叫回來：否則 MailDesk 還在執行，卻沒有任何方式可以回到它。
    /// </summary>
    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        if (!_settings.IsIconVisible && _window is { IsVisible: false })
        {
            _launch.BringMainWindowToFront();
        }
    }
}
