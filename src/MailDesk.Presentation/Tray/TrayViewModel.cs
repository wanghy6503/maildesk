using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Launch;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Settings.Center;

namespace MailDesk.Presentation.Tray;

/// <summary>
/// 系統匣圖示與工作列徽章的呈現模型：圖示是否顯示、提示文字、未讀的狀態與徽章的文字，以及右鍵選單的四個動作。
/// 繪圖與系統匣的承載在桌面程式，這裡只決定要顯示什麼。
/// </summary>
/// <remarks>
/// 徽章的數字與資料夾窗格中統一收件匣的未讀數是同一個來源；計數定義為「不顯示」時數字一律為 0，
/// 提示文字也不帶數字。只能在介面執行緒上使用。
/// </remarks>
public sealed class TrayViewModel : ObservableObject, IDisposable
{
    /// <summary>徽章上顯示的最大數字，超過時顯示溢位的文字。</summary>
    public const int MaxBadgeNumber = 99;

    private static readonly StringTable Text = TrayStrings.Table;

    private readonly TraySettingsService _settings;
    private readonly IInboxUnreadCount _unread;
    private readonly ILaunchShell _shell;
    private readonly IApplicationShutdown _shutdown;
    private readonly CommandDispatcher _commands;
    private readonly ISettingsCenterLauncher? _settingsCenter;
    private int _unreadCount;

    /// <param name="settings">系統匣的偏好；圖示的顯示與計數定義取自它，改變時更新。</param>
    /// <param name="unread">所有帳號收件匣的未讀數。</param>
    /// <param name="shell">主視窗的操作；「開啟 MailDesk」與左鍵按一下把主視窗帶到前面。</param>
    /// <param name="shutdown">共同的結束流程；「結束 MailDesk」走它。</param>
    /// <param name="commands">命令系統；「新郵件」是既有的撰寫命令，選單上的標題也取自它。</param>
    /// <param name="settingsCenter">設定中心；沒有註冊時「設定」不可用。</param>
    public TrayViewModel(
        TraySettingsService settings,
        IInboxUnreadCount unread,
        ILaunchShell shell,
        IApplicationShutdown shutdown,
        CommandDispatcher commands,
        ISettingsCenterLauncher? settingsCenter = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(unread);
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(shutdown);
        ArgumentNullException.ThrowIfNull(commands);
        _settings = settings;
        _unread = unread;
        _shell = shell;
        _shutdown = shutdown;
        _commands = commands;
        _settingsCenter = settingsCenter;
        _unreadCount = EffectiveUnread();

        ShowMainWindowCommand = new RelayCommand(_shell.BringMainWindowToFront);
        NewMessageCommand = new RelayCommand(() => _commands.Execute(CommandIds.Compose));
        OpenSettingsCommand = new RelayCommand(() => _settingsCenter?.Open(), () => _settingsCenter is not null);
        ExitCommand = new RelayCommand(_shutdown.BeginExit);

        _settings.Changed += OnSettingsChanged;
        _unread.Changed += OnUnreadChanged;
    }

    /// <summary>系統匣是否顯示圖示。</summary>
    public bool IsIconVisible => _settings.IsIconVisible;

    /// <summary>
    /// 徽章與提示文字使用的未讀數；計數定義為「不顯示」時永遠是 0。
    /// </summary>
    public int UnreadCount => _unreadCount;

    /// <summary>有未讀：系統匣使用「有未讀」的圖示，工作列有疊加圖示。</summary>
    public bool HasUnread => _unreadCount > 0;

    /// <summary>系統匣的提示文字：沒有未讀時是產品名稱，有未讀時加上數量。</summary>
    public string ToolTipText => _unreadCount > 0 ? Text.Format("ToolTipWithUnread", _unreadCount) : Text["AppName"];

    /// <summary>徽章上的文字；沒有未讀時為 <see langword="null"/>（疊加圖示移除），超過上限時是溢位的文字。</summary>
    public string? BadgeText => _unreadCount switch
    {
        <= 0 => null,
        > MaxBadgeNumber => Text["BadgeOverflow"],
        _ => _unreadCount.ToString(System.Globalization.CultureInfo.CurrentCulture),
    };

    /// <summary>徽章的說明文字（朗讀與提示用）；沒有未讀時為 <see langword="null"/>。</summary>
    public string? BadgeDescription => _unreadCount > 0 ? Text.Format("UnreadDescription", _unreadCount) : null;

    /// <summary>右鍵選單「開啟 MailDesk」的標題。</summary>
    public static string OpenTitle => Text["MenuOpen"];

    /// <summary>右鍵選單「設定」的標題。</summary>
    public static string SettingsTitle => Text["MenuSettings"];

    /// <summary>右鍵選單「結束 MailDesk」的標題。</summary>
    public static string ExitTitle => Text["MenuExit"];

    /// <summary>右鍵選單「新郵件」的標題；與命令系統中的撰寫命令相同。</summary>
    public string NewMessageTitle => _commands.Registry.Get(CommandIds.Compose).Title;

    /// <summary>顯示主視窗並帶到前面（隱藏時顯示、最小化時還原）。</summary>
    public IRelayCommand ShowMainWindowCommand { get; }

    /// <summary>開啟一封新信（既有的撰寫命令）。</summary>
    public IRelayCommand NewMessageCommand { get; }

    /// <summary>開啟設定中心；沒有註冊設定中心時不可用。</summary>
    public IRelayCommand OpenSettingsCommand { get; }

    /// <summary>走共同的結束流程結束應用程式。</summary>
    public IRelayCommand ExitCommand { get; }

    public void Dispose()
    {
        _settings.Changed -= OnSettingsChanged;
        _unread.Changed -= OnUnreadChanged;
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(IsIconVisible));
        UpdateUnread();
    }

    private void OnUnreadChanged(object? sender, EventArgs e) => UpdateUnread();

    private void UpdateUnread()
    {
        int updated = EffectiveUnread();
        if (updated == _unreadCount)
        {
            return;
        }

        _unreadCount = updated;
        OnPropertyChanged(nameof(UnreadCount));
        OnPropertyChanged(nameof(HasUnread));
        OnPropertyChanged(nameof(ToolTipText));
        OnPropertyChanged(nameof(BadgeText));
        OnPropertyChanged(nameof(BadgeDescription));
    }

    private int EffectiveUnread() =>
        _settings.BadgeCount == UnreadBadgeSource.None ? 0 : Math.Max(0, _unread.Unread);
}
