using System.IO;
using Velopack.Locators;

namespace MailDesk.Desktop.Installation;

/// <summary>
/// 這份應用程式的安裝位置。安裝根目錄由封裝框架提供；開發建置沒有安裝根目錄。
/// </summary>
/// <remarks>
/// 安裝根目錄與設定檔目錄必須是兩個不同的位置：解除安裝會刪除整個安裝根目錄，
/// 設定檔目錄若在它之內，使用者的郵件、草稿與待寄會跟著消失。
/// </remarks>
public sealed record InstallationLayout(string? InstallRoot, string? InstalledVersion)
{
    /// <summary>開發建置：沒有安裝根目錄，與安裝位置有關的檢查都不做。</summary>
    public static InstallationLayout NotInstalled { get; } = new(null, null);

    /// <summary>由安裝程式或可攜版安裝的。</summary>
    public bool IsInstalled => InstallRoot is not null;

    /// <summary>
    /// 讀取目前程序的安裝位置。還沒有初始化封裝框架，或這不是安裝過的應用程式時傳回 <see cref="NotInstalled"/>。
    /// </summary>
    public static InstallationLayout ForCurrentProcess()
    {
        if (!VelopackLocator.IsCurrentSet)
        {
            return NotInstalled;
        }

        IVelopackLocator locator = VelopackLocator.Current;
        return locator.RootAppDir is { Length: > 0 } root
            ? new InstallationLayout(root, locator.CurrentlyInstalledVersion?.ToString())
            : NotInstalled;
    }

    /// <summary>
    /// 設定檔目錄是不是落在安裝根目錄之內（含安裝根目錄本身）。沒有安裝根目錄時一律為 <see langword="false"/>。
    /// </summary>
    public bool Contains(string profileRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileRoot);
        if (InstallRoot is not { } root)
        {
            return false;
        }

        string install = Normalise(root);
        string profile = Normalise(profileRoot);
        if (string.Equals(install, profile, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // 只有真正的子路徑算在內：同一層的 MailDesk.App2 不是 MailDesk.App 的子目錄
        return profile.StartsWith(install + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalise(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}
