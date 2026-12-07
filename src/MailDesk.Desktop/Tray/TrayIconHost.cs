using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using H.NotifyIcon;
using H.NotifyIcon.Core;
using MailDesk.Presentation.Tray;
using Microsoft.Win32;

namespace MailDesk.Desktop.Tray;

/// <summary>
/// 系統匣圖示的承載：依呈現模型顯示圖示與提示文字、組出右鍵選單，並把左鍵按一下與鍵盤選取接到「顯示主視窗」。
/// 圖示的像素在 <see cref="TrayIcons"/> 繪製，這裡只決定何時重新產生。
/// </summary>
/// <remarks>
/// 偏好關閉圖示時整個移除系統匣的項目（不是隱藏它），重新開啟時再建立一個，狀態因此不依賴元件對可見性的處理。
/// 工作列的淺深色改變時重新產生圖示。只能在介面執行緒上使用。
/// </remarks>
internal sealed class TrayIconHost : IDisposable
{
    private readonly TrayViewModel _view;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private TaskbarIcon? _icon;
    private System.Drawing.Icon? _bitmap;
    private bool _taskbarIsLight;
    private bool _disposed;

    /// <param name="view">系統匣的呈現模型：圖示是否顯示、提示文字、有沒有未讀與四個動作。</param>
    public TrayIconHost(TrayViewModel view)
    {
        ArgumentNullException.ThrowIfNull(view);
        _view = view;
        _taskbarIsLight = TrayIcons.IsTaskbarLight();
        _view.PropertyChanged += OnViewChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        Apply();
    }

    /// <summary>系統匣目前有沒有這個項目。</summary>
    public bool IsShown => _icon is not null;

    /// <summary>
    /// 以系統匣的提示顯示一則說明。系統匣沒有圖示時不做任何事（提示要附在圖示上）。
    /// </summary>
    public void ShowNotice(string title, string message)
    {
        _icon?.ShowNotification(title, message, NotificationIcon.Info, largeIcon: true, sound: false);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _view.PropertyChanged -= OnViewChanged;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        Remove();
    }

    private void OnViewChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(TrayViewModel.IsIconVisible):
                Apply();
                break;
            case nameof(TrayViewModel.HasUnread):
                UpdateBitmap();
                break;
            case nameof(TrayViewModel.ToolTipText):
                if (_icon is { } icon)
                {
                    icon.ToolTipText = _view.ToolTipText;
                }

                break;
        }
    }

    /// <summary>
    /// 工作列的淺深色與系統的一般外觀一起改變；只有改變時才重新產生圖示。
    /// 系統的通知不保證在介面執行緒上送達，所以繪製與更新都排回介面執行緒。
    /// </summary>
    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General)
        {
            return;
        }

        _dispatcher.InvokeAsync(() =>
        {
            bool light = TrayIcons.IsTaskbarLight();
            if (!_disposed && light != _taskbarIsLight)
            {
                _taskbarIsLight = light;
                UpdateBitmap();
            }
        });
    }

    private void Apply()
    {
        if (_view.IsIconVisible)
        {
            Create();
        }
        else
        {
            Remove();
        }
    }

    private void Create()
    {
        if (_icon is not null)
        {
            return;
        }

        var icon = new TaskbarIcon
        {
            ToolTipText = _view.ToolTipText,
            ContextMenu = BuildMenu(),
            MenuActivation = PopupActivationMode.RightClick,
            NoLeftClickDelay = true,
        };
        icon.TrayLeftMouseUp += OnSelected;
        icon.TrayKeyboardSelect += OnSelected;
        _icon = icon;
        UpdateBitmap();

        // 圖示不在視覺樹中，不會收到載入事件：明確建立。不開啟效率模式，背景的同步與寄送不應被系統降頻
        icon.ForceCreate(enablesEfficiencyMode: false);
    }

    private void Remove()
    {
        if (_icon is not { } icon)
        {
            return;
        }

        _icon = null;
        icon.TrayLeftMouseUp -= OnSelected;
        icon.TrayKeyboardSelect -= OnSelected;
        icon.Dispose();
        _bitmap?.Dispose();
        _bitmap = null;
    }

    private void UpdateBitmap()
    {
        if (_icon is not { } icon)
        {
            return;
        }

        System.Drawing.Icon? previous = _bitmap;
        _bitmap = TrayIcons.Create(_view.HasUnread, _taskbarIsLight);
        icon.Icon = _bitmap;

        // 元件已經換上新的圖示控制代碼，舊的才可以釋放
        previous?.Dispose();
    }

    private void OnSelected(object sender, RoutedEventArgs e) => _view.ShowMainWindowCommand.Execute(null);

    /// <summary>
    /// 右鍵選單：開啟 MailDesk、新郵件、設定、分隔線、結束 MailDesk。選單不在視窗的視覺樹中，
    /// 樣式來自應用程式層級的資源，所以與主視窗套用同一個主題。
    /// </summary>
    private ContextMenu BuildMenu()
    {
        var menu = new ContextMenu { DataContext = _view };
        AutomationProperties.SetAutomationId(menu, "MailDesk.Tray.Menu");
        menu.Items.Add(Item(TrayViewModel.OpenTitle, _view.ShowMainWindowCommand, "MailDesk.Tray.Open"));
        menu.Items.Add(Item(_view.NewMessageTitle, _view.NewMessageCommand, "MailDesk.Tray.NewMessage"));
        menu.Items.Add(Item(TrayViewModel.SettingsTitle, _view.OpenSettingsCommand, "MailDesk.Tray.Settings"));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(TrayViewModel.ExitTitle, _view.ExitCommand, "MailDesk.Tray.Exit"));
        return menu;
    }

    private static MenuItem Item(string header, ICommand command, string automationId)
    {
        var item = new MenuItem { Header = header, Command = command };
        AutomationProperties.SetAutomationId(item, automationId);
        return item;
    }
}
