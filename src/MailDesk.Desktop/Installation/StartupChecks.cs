using MailDesk.Core.Diagnostics;
using Microsoft.Data.Sqlite;

namespace MailDesk.Desktop.Installation;

/// <summary>啟動前置檢查發現的問題；每一項都讓應用程式不啟動。</summary>
public enum StartupCheckFailure
{
    /// <summary>可以啟動。</summary>
    None,

    /// <summary>
    /// 設定檔目錄位於安裝根目錄之內。解除安裝會刪除整個安裝根目錄，這樣設定會連同郵件一起消失，
    /// 所以不啟動，也不在那裡建立任何東西。
    /// </summary>
    ProfileInsideInstallRoot,

    /// <summary>找不到瀏覽器元件。閱讀區與撰寫區都靠它顯示內容，缺少時整個應用程式無法使用。</summary>
    BrowserRuntimeMissing,

    /// <summary>資料庫的原生元件無法載入，郵件資料庫因此完全開不起來。</summary>
    DatabaseEngineUnavailable,
}

/// <summary>
/// 建立任何視窗之前執行的前置檢查。缺少的元件在使用中才發現會變成難以理解的崩潰，
/// 所以在啟動時就說清楚是哪一項、該怎麼處理。
/// </summary>
public static class StartupChecks
{
    /// <summary>瀏覽器元件的官方下載頁，顯示在說明中讓使用者自行安裝。</summary>
    public const string BrowserRuntimeDownloadUri = "https://developer.microsoft.com/microsoft-edge/webview2/";

    /// <summary>
    /// 依序檢查安裝位置、瀏覽器元件與資料庫的原生元件。
    /// </summary>
    /// <param name="installation">安裝位置；開發建置沒有安裝根目錄，位置的檢查因此略過。</param>
    /// <param name="profileRoot">設定檔目錄。</param>
    /// <param name="browserAvailable">瀏覽器元件是否可用。</param>
    /// <param name="databaseEngineAvailable">資料庫的原生元件是否可以載入。</param>
    public static StartupCheckFailure Run(
        InstallationLayout installation,
        string profileRoot,
        Func<bool> browserAvailable,
        Func<bool> databaseEngineAvailable)
    {
        ArgumentNullException.ThrowIfNull(installation);
        ArgumentNullException.ThrowIfNull(browserAvailable);
        ArgumentNullException.ThrowIfNull(databaseEngineAvailable);
        ArgumentException.ThrowIfNullOrWhiteSpace(profileRoot);

        // 會讓使用者資料消失的組合先擋下來，之後的檢查都不必做
        if (installation.Contains(profileRoot))
        {
            return StartupCheckFailure.ProfileInsideInstallRoot;
        }

        if (!browserAvailable())
        {
            return StartupCheckFailure.BrowserRuntimeMissing;
        }

        return databaseEngineAvailable() ? StartupCheckFailure.None : StartupCheckFailure.DatabaseEngineUnavailable;
    }

    /// <summary>瀏覽器元件是否安裝。版本是否夠新由健康檢查提出警告，不擋啟動。</summary>
    public static bool IsBrowserRuntimeInstalled(IBrowserRuntimeProbe probe)
    {
        ArgumentNullException.ThrowIfNull(probe);
        return !string.IsNullOrEmpty(probe.Probe().Version);
    }

    /// <summary>
    /// 資料庫的原生元件能不能載入：開啟一個記憶體中的資料庫並執行一個最簡單的查詢，不碰任何檔案。
    /// </summary>
    public static bool IsDatabaseEngineAvailable()
    {
        try
        {
            using SqliteConnection connection = new("Data Source=:memory:");
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "SELECT 1";
            return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) == 1;
        }
#pragma warning disable CA1031 // 原生元件缺少或不相容時的例外種類由載入器決定；任何失敗都代表資料庫不能用
        catch (Exception)
#pragma warning restore CA1031
        {
            return false;
        }
    }
}
