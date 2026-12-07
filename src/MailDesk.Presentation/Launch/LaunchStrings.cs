using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Launch;

/// <summary>啟動路由與主視窗標題的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。</summary>
public sealed class LaunchStrings
{
    private LaunchStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<LaunchStrings>();

    /// <summary>
    /// 主視窗的標題：預設的設定檔只有應用程式名稱；其他設定檔加上設定檔資料夾的名稱，
    /// 兩個設定檔同時執行時在工作列與切換視窗時分得出來。
    /// </summary>
    /// <param name="appName">應用程式名稱。</param>
    /// <param name="profileFolderName">非預設設定檔的資料夾名稱；預設的設定檔為 <see langword="null"/>。</param>
    public static string MainWindowTitle(string appName, string? profileFolderName) =>
        string.IsNullOrEmpty(profileFolderName) ? appName : Table.Format("ProfileWindowTitle", appName, profileFolderName);
}
