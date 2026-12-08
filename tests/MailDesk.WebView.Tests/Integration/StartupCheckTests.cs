using MailDesk.Desktop.Installation;

namespace MailDesk.WebView.Tests.Integration;

/// <summary>
/// 建立任何視窗之前的前置檢查。瀏覽器元件與資料庫元件以可替換的探測器模擬，
/// 因此不需要真的移除任何元件；安裝位置以字串比對，不建立任何目錄。
/// 不需要瀏覽器、桌面或前景；放在這個測試專案是因為它參考桌面程式的組件。
/// </summary>
public sealed class StartupCheckTests
{
    private const string InstallRoot = @"C:\Users\someone\AppData\Local\MailDesk.App";
    private const string ProfileRoot = @"C:\Users\someone\AppData\Local\MailDesk";

    private static readonly InstallationLayout Installed = new(InstallRoot, "1.0.0");

    [Fact]
    public void Everything_present_lets_the_application_start()
    {
        Assert.Equal(StartupCheckFailure.None, Run(Installed, ProfileRoot, browser: true, database: true));
    }

    [Fact]
    public void A_missing_browser_runtime_stops_the_startup()
    {
        Assert.Equal(StartupCheckFailure.BrowserRuntimeMissing, Run(Installed, ProfileRoot, browser: false, database: true));
    }

    [Fact]
    public void A_database_component_that_cannot_be_loaded_stops_the_startup()
    {
        Assert.Equal(StartupCheckFailure.DatabaseEngineUnavailable, Run(Installed, ProfileRoot, browser: true, database: false));
    }

    [Theory]
    [InlineData(InstallRoot)]
    [InlineData(InstallRoot + @"\profile")]
    [InlineData(InstallRoot + @"\current\data")]
    [InlineData(InstallRoot + @"\")]
    public void A_profile_directory_inside_the_installation_folder_is_refused(string profileRoot)
    {
        Assert.Equal(StartupCheckFailure.ProfileInsideInstallRoot, Run(Installed, profileRoot, browser: true, database: true));
    }

    /// <summary>名稱只是開頭相同的目錄不是安裝根目錄的子目錄。</summary>
    [Theory]
    [InlineData(InstallRoot + "2")]
    [InlineData(ProfileRoot)]
    public void A_profile_directory_beside_the_installation_folder_is_accepted(string profileRoot)
    {
        Assert.Equal(StartupCheckFailure.None, Run(Installed, profileRoot, browser: true, database: true));
    }

    /// <summary>開發建置沒有安裝根目錄，位置的檢查因此不適用。</summary>
    [Fact]
    public void A_build_that_was_never_installed_skips_the_installation_location_check()
    {
        Assert.False(InstallationLayout.NotInstalled.IsInstalled);
        Assert.False(InstallationLayout.NotInstalled.Contains(InstallRoot));
        Assert.Equal(StartupCheckFailure.None, Run(InstallationLayout.NotInstalled, InstallRoot, browser: true, database: true));
    }

    /// <summary>會讓使用者資料消失的組合比缺少的元件更優先說明。</summary>
    [Fact]
    public void The_installation_location_is_reported_before_any_missing_component()
    {
        Assert.Equal(StartupCheckFailure.ProfileInsideInstallRoot, Run(Installed, InstallRoot, browser: false, database: false));
    }

    /// <summary>這台電腦上的資料庫元件真的載入得起來；產品的探測器本身也要可信。</summary>
    [Fact]
    public void The_real_database_component_loads_in_this_build()
    {
        Assert.True(StartupChecks.IsDatabaseEngineAvailable());
    }

    private static StartupCheckFailure Run(InstallationLayout installation, string profileRoot, bool browser, bool database) =>
        StartupChecks.Run(installation, profileRoot, () => browser, () => database);
}
