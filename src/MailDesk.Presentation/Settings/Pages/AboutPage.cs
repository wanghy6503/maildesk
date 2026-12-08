using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Settings;
using MailDesk.Core.Updates;
using MailDesk.Presentation.Diagnostics;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Updates;

namespace MailDesk.Presentation.Settings.Pages;

/// <summary>「關於」頁需要的資訊與開啟檔案的方式。</summary>
/// <param name="Version">MailDesk 的版本（組件的資訊版本）。</param>
/// <param name="ProfileDirectory">設定檔目錄的完整路徑。</param>
/// <param name="LicenseFile">授權條款檔案的完整路徑；隨 MailDesk 安裝，不存在時說明找不到。</param>
/// <param name="ThirdPartyNoticesFile">第三方聲明檔案的完整路徑；不存在時說明找不到。</param>
/// <param name="FileExists">檔案是否存在。</param>
/// <param name="Open">以系統預設的程式開啟檔案或資料夾；無法開啟時傳回 <see langword="false"/>。</param>
public sealed record AboutInfo(
    string Version,
    string ProfileDirectory,
    string LicenseFile,
    string ThirdPartyNoticesFile,
    Func<string, bool> FileExists,
    Func<string, bool> Open);

/// <summary>
/// 「關於」頁上更新的部分需要的服務。更新來源未設定的建置不提供這一組，頁面因此不顯示任何更新的項目。
/// </summary>
/// <param name="Service">更新服務。</param>
/// <param name="Settings">自動檢查的偏好。</param>
/// <param name="DownloadAndRestart">下載並經由共同的結束流程重新啟動。</param>
/// <param name="Time">顯示上次檢查時間用。</param>
public sealed record AboutUpdates(
    IUpdateService Service,
    ISettingsStore Settings,
    Func<Task> DownloadAndRestart,
    TimeProvider Time);

/// <summary>設定中心「關於」頁：版本、更新、授權（GPL-3.0-or-later）、第三方聲明與設定檔目錄（可以開啟資料夾）。</summary>
public sealed class AboutPage : SettingsPage
{
    public const string PageId = "about";

    public const string VersionItem = "version";
    public const string UpdatesItem = "updates";
    public const string LicenseItem = "license";
    public const string ThirdPartyItem = "thirdParty";
    public const string ProfileItem = "profileDirectory";

    private readonly AboutInfo _info;
    private readonly AboutUpdates? _updates;

    /// <param name="info">版本、授權與設定檔目錄。</param>
    /// <param name="updates">更新的服務；更新來源未設定時為 <see langword="null"/>。</param>
    /// <param name="ui">介面執行緒的同步內容；更新服務在背景執行緒上通知狀態改變。</param>
    /// <param name="reportFailure">非預期的失敗（記錄用）。</param>
    public AboutPage(AboutInfo info, AboutUpdates? updates = null, SynchronizationContext? ui = null, Action<Exception>? reportFailure = null)
        : base(ui, reportFailure)
    {
        ArgumentNullException.ThrowIfNull(info);
        _info = info;
        _updates = updates is { Service.IsAvailable: true } ? updates : null;
        OpenLicenseCommand = new RelayCommand(() => OpenFile(_info.LicenseFile));
        OpenThirdPartyCommand = new RelayCommand(() => OpenFile(_info.ThirdPartyNoticesFile));
        OpenProfileCommand = new RelayCommand(() => Open(_info.ProfileDirectory));
        CheckForUpdatesCommand = new AsyncRelayCommand(CheckAsync, () => CanCheck);
        DownloadUpdateCommand = new AsyncRelayCommand(DownloadAsync, () => CanDownload);
        if (_updates is { } available)
        {
            available.Service.StatusChanged += OnUpdateStatusChanged;
        }
    }

    /// <summary>分類「關於」、順序 100。</summary>
    public static SettingsCenterPageDescriptor Descriptor { get; } = new(
        PageId,
        SettingsCategory.About,
        100,
        () => SettingsStrings.Get("About.Page"),
        () =>
        [
            Entry(VersionItem, "About.Version"),
            Entry(UpdatesItem, "About.Updates"),
            Entry(LicenseItem, "About.License"),
            Entry(ThirdPartyItem, "About.ThirdParty"),
            Entry(ProfileItem, "About.Profile"),
        ]);

    public override string Id => PageId;

    public string Version => _info.Version;

    public string ProfileDirectory => _info.ProfileDirectory;

    public IRelayCommand OpenLicenseCommand { get; }

    public IRelayCommand OpenThirdPartyCommand { get; }

    public IRelayCommand OpenProfileCommand { get; }

    /// <summary>這份建置有沒有更新功能；沒有時只顯示一句說明。</summary>
    public bool IsUpdateAvailable => _updates is not null;

    /// <summary>更新來源未設定時的說明。</summary>
    public static string UpdatesUnavailableText => SettingsStrings.Get("About.Updates.Unavailable");

    /// <summary>啟動後與每天自動檢查一次。</summary>
    public bool AutomaticCheck
    {
        get => _updates is null || _updates.Settings.Read(UpdateSettings.SectionName, UpdateSettings.Default).AutomaticCheck;
        set
        {
            if (_updates is not { } updates || value == AutomaticCheck)
            {
                return;
            }

            Run(() => updates.Settings.Write(
                UpdateSettings.SectionName,
                updates.Settings.Read(UpdateSettings.SectionName, UpdateSettings.Default) with { AutomaticCheck = value }));
            OnPropertyChanged();
        }
    }

    /// <summary>目前的更新狀態，一句話。</summary>
    public string UpdateStatusText
    {
        get
        {
            if (_updates is not { } updates)
            {
                return UpdatesUnavailableText;
            }

            UpdateStatus status = updates.Service.Status;
            return status.State switch
            {
                UpdateState.Checking => UpdateStrings.Get("Status.Checking"),
                UpdateState.UpToDate => UpdateStrings.Get("Status.UpToDate"),
                UpdateState.UpdateAvailable => UpdateStrings.Format("Status.UpdateAvailable", status.AvailableVersion),
                UpdateState.Downloading => UpdateStrings.Format("Status.Downloading", status.AvailableVersion, status.DownloadPercent),
                UpdateState.ReadyToApply => UpdateStrings.Format("Status.ReadyToApply", status.AvailableVersion),
                UpdateState.Failed => UpdateStrings.Get("Status.Failed"),
                _ => UpdateStrings.Get("Status.Idle"),
            };
        }
    }

    /// <summary>上次檢查的時間。</summary>
    public string LastCheckedText =>
        _updates is { } updates && updates.Service.Status.LastCheckedAt is { } checkedAt
            ? UpdateStrings.Format("LastChecked", DiagnosticsText.LocalTime(checkedAt, updates.Time))
            : UpdateStrings.Get("LastCheckedNever");

    /// <summary>檢查更新；檢查或下載進行中時不能按。</summary>
    public IAsyncRelayCommand CheckForUpdatesCommand { get; }

    /// <summary>下載並重新啟動；只有找到新版本或已經下載完成時才能按。</summary>
    public IAsyncRelayCommand DownloadUpdateCommand { get; }

    private bool CanCheck =>
        _updates is { } updates && updates.Service.Status.State is not (UpdateState.Checking or UpdateState.Downloading or UpdateState.ReadyToApply);

    private bool CanDownload =>
        _updates is { } updates && updates.Service.Status.State is UpdateState.UpdateAvailable or UpdateState.ReadyToApply;

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (_updates is { } updates)
        {
            updates.Service.StatusChanged -= OnUpdateStatusChanged;
        }

        base.Dispose(disposing);
    }

    private Task CheckAsync() => _updates is { } updates ? RunAsync(() => updates.Service.CheckAsync(CancellationToken.None)) : Task.CompletedTask;

    private Task DownloadAsync() => _updates is { } updates ? RunAsync(updates.DownloadAndRestart) : Task.CompletedTask;

    /// <summary>更新服務可能在背景執行緒上通知；基底類別把重新整理轉到建立頁面的執行緒。</summary>
    private void OnUpdateStatusChanged(object? sender, EventArgs e) => OnOwnerChanged(() =>
    {
        OnPropertyChanged(nameof(UpdateStatusText));
        OnPropertyChanged(nameof(LastCheckedText));
        CheckForUpdatesCommand.NotifyCanExecuteChanged();
        DownloadUpdateCommand.NotifyCanExecuteChanged();
    });

    private void OpenFile(string path)
    {
        Message = null;
        if (!_info.FileExists(path))
        {
            Message = SettingsStrings.Get("About.FileMissing");
            return;
        }

        Open(path);
    }

    private void Open(string path)
    {
        Message = null;
        if (!_info.Open(path))
        {
            Message = SettingsStrings.Get("About.OpenFailed");
        }
    }
}
