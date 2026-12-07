using CommunityToolkit.Mvvm.Input;
using MailDesk.Presentation.Settings.Center;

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

/// <summary>設定中心「關於」頁：版本、授權（GPL-3.0-or-later）、第三方聲明與設定檔目錄（可以開啟資料夾）。</summary>
public sealed class AboutPage : SettingsPage
{
    public const string PageId = "about";

    public const string VersionItem = "version";
    public const string LicenseItem = "license";
    public const string ThirdPartyItem = "thirdParty";
    public const string ProfileItem = "profileDirectory";

    private readonly AboutInfo _info;

    public AboutPage(AboutInfo info)
        : base(null, null)
    {
        ArgumentNullException.ThrowIfNull(info);
        _info = info;
        OpenLicenseCommand = new RelayCommand(() => OpenFile(_info.LicenseFile));
        OpenThirdPartyCommand = new RelayCommand(() => OpenFile(_info.ThirdPartyNoticesFile));
        OpenProfileCommand = new RelayCommand(() => Open(_info.ProfileDirectory));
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
