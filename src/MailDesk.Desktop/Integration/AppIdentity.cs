using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using MailDesk.Infrastructure.Profiles;

namespace MailDesk.Desktop.Integration;

/// <summary>
/// 這個程序在 Windows 中的身分：執行檔、設定檔，以及工作列、跳躍清單與通知共用的應用程式使用者模型識別碼。
/// 預設的設定檔使用固定的識別碼；其他設定檔附加設定檔路徑的雜湊，兩個設定檔的視窗在工作列上分開。
/// </summary>
public sealed partial class AppIdentity
{
    /// <summary>預設設定檔的應用程式使用者模型識別碼。</summary>
    public const string DefaultAppUserModelId = "MailDesk.Desktop";

    /// <param name="executablePath">目前的執行檔（絕對路徑）。</param>
    /// <param name="profileRoot">設定檔目錄（正規化的絕對路徑）。</param>
    /// <param name="defaultProfileRoot">預設的設定檔目錄（正規化的絕對路徑）；與 <paramref name="profileRoot"/> 不分大小寫相同時是預設的設定檔。</param>
    public AppIdentity(string executablePath, string profileRoot, string defaultProfileRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(profileRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultProfileRoot);
        ExecutablePath = executablePath;
        ProfileRoot = profileRoot;
        IsDefaultProfile = SameProfile(profileRoot, defaultProfileRoot);
        ProfileHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profileRoot.ToUpperInvariant())));
    }

    /// <summary>目前的執行檔（絕對路徑）。</summary>
    public string ExecutablePath { get; }

    /// <summary>設定檔目錄（正規化的絕對路徑）。</summary>
    public string ProfileRoot { get; }

    /// <summary>是不是預設的設定檔（沒有指定 <c>--profile</c>，或指定的就是預設的位置）。</summary>
    public bool IsDefaultProfile { get; }

    /// <summary>
    /// 設定檔路徑（轉為大寫，比對不分大小寫）的 SHA-256，64 個大寫十六進位字元。需要較短的識別時取它的前幾個字元，
    /// 例如開機啟動的值名稱取前 8 個。
    /// </summary>
    public string ProfileHash { get; }

    /// <summary>應用程式使用者模型識別碼：工作列、跳躍清單與通知都使用它，讓它們屬於同一個應用程式。</summary>
    public string AppUserModelId => IsDefaultProfile ? DefaultAppUserModelId : DefaultAppUserModelId + ".P" + ProfileHash[..16];

    /// <summary>非預設設定檔的資料夾名稱（顯示在主視窗的標題）；預設的設定檔為 <see langword="null"/>。</summary>
    public string? ProfileFolderName => IsDefaultProfile ? null : Path.GetFileName(ProfileRoot) is { Length: > 0 } name ? name : ProfileRoot;

    /// <summary>
    /// 從系統再啟動 MailDesk（註冊的命令列、跳躍清單、開機啟動）時要附加的設定檔參數：預設的設定檔不附加，其他設定檔是
    /// <c>--profile</c> 與設定檔目錄。
    /// </summary>
    public IReadOnlyList<string> ProfileArguments => IsDefaultProfile ? [] : ["--profile", ProfileRoot];

    /// <summary>目前的程序與設定檔。</summary>
    /// <exception cref="InvalidOperationException">無法取得目前的執行檔路徑。</exception>
    public static AppIdentity ForCurrentProcess(ProfileLayout profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException("The path of the running executable is unknown.");
        return new AppIdentity(executable, profile.Root, ProfileLayout.Resolve(null).Root);
    }

    /// <summary>兩個設定檔目錄是否是同一個設定檔（正規化之後不分大小寫相同）。</summary>
    public static bool SameProfile(string first, string second) =>
        string.Equals(Path.TrimEndingDirectorySeparator(first), Path.TrimEndingDirectorySeparator(second), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 把識別碼設給目前的程序。必須在建立任何視窗之前呼叫，之後建立的視窗、跳躍清單與通知才會歸到這個識別碼。
    /// </summary>
    /// <returns>設定成功時為 <see langword="true"/>；系統拒絕時為 <see langword="false"/>（工作列改依執行檔分組，不影響其他功能）。</returns>
    public bool ApplyToCurrentProcess() => SetCurrentProcessExplicitAppUserModelID(AppUserModelId) >= 0;

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SetCurrentProcessExplicitAppUserModelID(string appId);
}
