using CommunityToolkit.Mvvm.Input;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Startup;

namespace MailDesk.Presentation.Settings.Pages;

/// <summary>
/// 設定中心「一般」的「語言」頁：介面語言（跟隨 Windows、台灣繁體中文、英文）。介面文化只在啟動時決定，
/// 保存的語言與這次執行的不同時說明「重新啟動後生效」並提供「立即重新啟動」。
/// </summary>
public sealed class LanguagePage : SettingsPage
{
    public const string PageId = "language";

    public const string InterfaceLanguageItem = "interfaceLanguage";

    private readonly LanguageSettings _settings;
    private readonly IApplicationRestart? _restart;

    /// <param name="settings">介面語言的擁有者。</param>
    /// <param name="restart">重新啟動應用程式；沒有時不提供「立即重新啟動」（只說明重新啟動後生效）。</param>
    /// <param name="ui">介面執行緒的同步內容。</param>
    /// <param name="reportFailure">非預期的失敗（記錄用）。</param>
    public LanguagePage(LanguageSettings settings, IApplicationRestart? restart, SynchronizationContext? ui = null, Action<Exception>? reportFailure = null)
        : base(ui, reportFailure)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        _restart = restart;
        RestartNowCommand = new RelayCommand(RestartNow, () => _restart is not null && _settings.RestartRequired);
        _settings.Changed += OnSettingsChanged;
    }

    /// <summary>分類「一般」、順序 100（預設郵件程式、系統匣與開機啟動之前）。</summary>
    public static SettingsCenterPageDescriptor Descriptor { get; } = new(
        PageId,
        SettingsCategory.General,
        100,
        () => SettingsStrings.Get("Language.Page"),
        () => [Entry(InterfaceLanguageItem, "Language.Interface")]);

    public override string Id => PageId;

    public IReadOnlyList<SettingsOption<InterfaceLanguage>> Languages { get; } =
    [
        new(InterfaceLanguage.System, SettingsStrings.Get("Language.System")),
        new(InterfaceLanguage.TraditionalChinese, SettingsStrings.Get("Language.TraditionalChinese")),
        new(InterfaceLanguage.English, SettingsStrings.Get("Language.English")),
    ];

    /// <summary>保存的介面語言；選擇時立即保存，下次啟動時生效。</summary>
    public SettingsOption<InterfaceLanguage> SelectedLanguage
    {
        get => Languages.First(option => option.Value == _settings.Current);
        set
        {
            if (value is not null)
            {
                Run(() => _settings.Set(value.Value));
            }
        }
    }

    /// <summary>保存的語言要重新啟動才會套用。</summary>
    public bool RestartRequired => _settings.RestartRequired;

    /// <summary>可以立即重新啟動（要求重新啟動而且有重新啟動的服務）。</summary>
    public bool CanRestartNow => _restart is not null && _settings.RestartRequired;

    /// <summary>結束目前的程序並以同一個設定檔重新啟動。</summary>
    public IRelayCommand RestartNowCommand { get; }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _settings.Changed -= OnSettingsChanged;
        }

        base.Dispose(disposing);
    }

    protected override void RefreshAll()
    {
        base.RefreshAll();
        RestartNowCommand.NotifyCanExecuteChanged();
    }

    private void OnSettingsChanged(object? sender, EventArgs e) => OnOwnerChanged();

    private void RestartNow()
    {
        Message = null;
        if (_restart is not null && !_restart.Restart())
        {
            Message = SettingsStrings.Get("Language.RestartFailed");
        }
    }
}
