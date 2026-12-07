using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Settings.Center;

namespace MailDesk.Presentation.Tray;

/// <summary>
/// 設定中心「一般」分類的「系統匣與開機啟動」頁面：系統匣圖示、關閉主視窗的行為、未讀徽章的計數定義，
/// 以及登入時啟動 MailDesk 與它在 Windows 中的狀態。
/// </summary>
/// <remarks>
/// 變更立即生效並保存，沒有「套用」。開機啟動的狀態可能在 MailDesk 之外改變（工作管理員停用了這個項目），
/// 頁面在載入與每次變更之後重新讀取。只能在介面執行緒上使用。
/// </remarks>
public sealed class TrayAndStartupPage : ObservableObject, ISettingsCenterPage
{
    /// <summary>頁面識別碼。</summary>
    public const string PageId = "trayAndStartup";

    /// <summary>可以搜尋的項目：系統匣圖示。</summary>
    public const string IconItemId = "icon";

    /// <summary>可以搜尋的項目：關閉主視窗時的行為。</summary>
    public const string CloseItemId = "closeMainWindow";

    /// <summary>可以搜尋的項目：未讀徽章的計數定義。這個設定只在這個頁面上，「通知與提醒」以關鍵字指向這裡。</summary>
    public const string BadgeItemId = "badge";

    /// <summary>可以搜尋的項目：開機啟動。</summary>
    public const string StartupItemId = "startup";

    private static readonly StringTable Text = TrayStrings.Table;

    private readonly TraySettingsService _settings;
    private readonly IStartupOnLogin _startup;
    private StartupOnLoginState _startupState;
    private string? _message;

    /// <param name="settings">系統匣與工作列的偏好。</param>
    /// <param name="startup">開機啟動的登錄。</param>
    public TrayAndStartupPage(TraySettingsService settings, IStartupOnLogin startup)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(startup);
        _settings = settings;
        _startup = startup;
    }

    /// <summary>登錄時的資料：分類「一般」、順序 300、標題與可以搜尋的四個項目。</summary>
    public static SettingsCenterPageDescriptor Descriptor { get; } = new(
        PageId,
        SettingsCategory.General,
        300,
        () => Text["PageTitle"],
        () =>
        [
            new SettingsSearchEntry(IconItemId, Text["IconItemTitle"], Text["IconItemDescription"], Keywords("IconItemKeywords")),
            new SettingsSearchEntry(CloseItemId, Text["CloseItemTitle"], Text["CloseItemDescription"], Keywords("CloseItemKeywords")),
            new SettingsSearchEntry(BadgeItemId, Text["BadgeItemTitle"], Text["BadgeItemDescription"], Keywords("BadgeItemKeywords")),
            new SettingsSearchEntry(StartupItemId, Text["StartupItemTitle"], Text["StartupItemDescription"], Keywords("StartupItemKeywords")),
        ]);

    public string Id => PageId;

    /// <summary>系統匣是否顯示圖示。</summary>
    public bool ShowIcon
    {
        get => _settings.IsIconVisible;
        set
        {
            if (value == _settings.IsIconVisible)
            {
                return;
            }

            _settings.SetShowIcon(value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanMinimiseToTray));
            OnPropertyChanged(nameof(IsCloseMinimiseToTray));
            OnPropertyChanged(nameof(IsCloseExit));
            OnPropertyChanged(nameof(CloseNeedsIconNote));
        }
    }

    /// <summary>「縮到系統匣」是不是可以選：只有系統匣圖示顯示時可以。</summary>
    public bool CanMinimiseToTray => _settings.IsIconVisible;

    /// <summary>圖示關閉時的說明；圖示顯示時為 <see langword="null"/>。</summary>
    public string? CloseNeedsIconNote => _settings.IsIconVisible ? null : Text["CloseNeedsIcon"];

    /// <summary>關閉主視窗時縮到系統匣。圖示關閉時一律為 <see langword="false"/>。</summary>
    public bool IsCloseMinimiseToTray
    {
        get => _settings.MinimisesToTrayOnClose;
        set
        {
            if (value)
            {
                SetCloseBehaviour(CloseMainWindowBehaviour.MinimiseToTray);
            }
        }
    }

    /// <summary>關閉主視窗時結束 MailDesk。</summary>
    public bool IsCloseExit
    {
        get => !_settings.MinimisesToTrayOnClose;
        set
        {
            if (value)
            {
                SetCloseBehaviour(CloseMainWindowBehaviour.Exit);
            }
        }
    }

    /// <summary>徽章的計數定義是「所有帳號收件匣的未讀郵件」。</summary>
    public bool IsBadgeInboxUnread
    {
        get => _settings.BadgeCount == UnreadBadgeSource.InboxUnread;
        set
        {
            if (value)
            {
                SetBadgeSource(UnreadBadgeSource.InboxUnread);
            }
        }
    }

    /// <summary>徽章的計數定義是「不顯示」。</summary>
    public bool IsBadgeNone
    {
        get => _settings.BadgeCount == UnreadBadgeSource.None;
        set
        {
            if (value)
            {
                SetBadgeSource(UnreadBadgeSource.None);
            }
        }
    }

    /// <summary>登入時啟動 MailDesk；在 Windows 中被停用時仍然是已登錄（勾選著），由說明文字告知停用。</summary>
    public bool StartupOnLogin
    {
        get => _startupState != StartupOnLoginState.Off;
        set
        {
            if (value == (_startupState != StartupOnLoginState.Off))
            {
                return;
            }

            Message = (value ? _startup.Enable() : _startup.Disable()) ? null : Text["StartupFailed"];
            RefreshStartup();
        }
    }

    /// <summary>開機啟動目前的狀態。</summary>
    public StartupOnLoginState StartupState
    {
        get => _startupState;
        private set
        {
            if (SetProperty(ref _startupState, value))
            {
                OnPropertyChanged(nameof(StartupOnLogin));
                OnPropertyChanged(nameof(StartupStateText));
            }
        }
    }

    /// <summary>開機啟動狀態的說明。</summary>
    public string StartupStateText => Text["StartupState." + _startupState];

    /// <summary>上一個動作的結果；沒有問題時為 <see langword="null"/>。</summary>
    public string? Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    public Task LoadAsync()
    {
        RefreshStartup();
        return Task.CompletedTask;
    }

    public Task<bool> ConfirmLeaveAsync() => Task.FromResult(true);

    public void Dispose()
    {
    }

    private void RefreshStartup() => StartupState = _startup.GetState();

    private void SetCloseBehaviour(CloseMainWindowBehaviour behaviour)
    {
        _settings.SetCloseMainWindow(behaviour);
        OnPropertyChanged(nameof(IsCloseMinimiseToTray));
        OnPropertyChanged(nameof(IsCloseExit));
    }

    private void SetBadgeSource(UnreadBadgeSource source)
    {
        _settings.SetBadgeCount(source);
        OnPropertyChanged(nameof(IsBadgeInboxUnread));
        OnPropertyChanged(nameof(IsBadgeNone));
    }

    private static string[] Keywords(string key) =>
        Text[key].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
