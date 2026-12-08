using MailDesk.Desktop.Installation;
using MailDesk.Desktop.Integration;
using MailDesk.Desktop.Notifications;
using MailDesk.Desktop.Startup;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.WebView.Tests.Integration;

/// <summary>
/// 解除安裝的清除：先以真實的註冊程式碼寫入測試的登錄根位置，再執行掛鉤呼叫的清除，確認全部移除。
/// 每個測試使用 <c>HKEY_CURRENT_USER\Software\MailDesk.Tests\&lt;隨機識別&gt;</c>，結束時刪除；
/// 不讀寫使用者真正的註冊，也不執行任何安裝程式。
/// 不需要瀏覽器、桌面或前景；放在這個測試專案是因為它參考桌面程式的組件。
/// </summary>
public sealed class UninstallCleanupTests : IDisposable
{
    private const string Executable = @"C:\Users\someone\AppData\Local\MailDesk.App\current\MailDesk.exe";
    private const string Profile = @"C:\Users\someone\AppData\Local\MailDesk";

    private readonly TestRegistryRoot _root = new();
    private readonly AppIdentity _identity = new(Executable, Profile, Profile);
    private readonly List<string> _failures = [];

    public void Dispose() => _root.Dispose();

    [Fact]
    public void Every_registration_this_user_has_is_removed()
    {
        RegisterEverything();
        Assert.NotEmpty(_root.SubKeys("Software"));

        Assert.True(Clean());

        Assert.Empty(_failures);
        Assert.Null(_root.Read(@"Software\Clients\Mail\MailDesk", null));
        Assert.Null(_root.Read(@"Software\RegisteredApplications", "MailDesk"));
        Assert.Null(_root.Read(@"Software\Microsoft\Windows\CurrentVersion\Run", "MailDesk"));
        Assert.False(_root.Registry.KeyExists(@"Software\Classes\MailDesk.mailto"));
    }

    [Fact]
    public void Cleaning_an_installation_that_registered_nothing_succeeds_and_writes_nothing()
    {
        Assert.True(Clean());

        Assert.Empty(_failures);
        Assert.Empty(_root.SubKeys(string.Empty));
    }

    [Fact]
    public void Cleaning_twice_is_harmless()
    {
        RegisterEverything();

        Assert.True(Clean());
        Assert.True(Clean());
        Assert.Empty(_failures);
    }

    /// <summary>設定檔目錄不在清除的範圍內：使用者的郵件、草稿與待寄保留。</summary>
    [Fact]
    public void The_profile_directory_is_left_alone()
    {
        string profile = Path.Combine(Path.GetTempPath(), "MailDesk.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        string database = Path.Combine(profile, "mail.db");
        File.WriteAllText(database, "mail");
        try
        {
            RegisterEverything();
            Assert.True(UninstallCleanup.Run(_root.Registry, new AppIdentity(Executable, profile, profile), Record));

            Assert.True(File.Exists(database));
            Assert.Equal("mail", File.ReadAllText(database));
        }
        finally
        {
            Directory.Delete(profile, recursive: true);
        }
    }

    private bool Clean() => UninstallCleanup.Run(_root.Registry, _identity, Record);

    private void Record(ISystemRegistration registration, Exception exception) =>
        _failures.Add(registration.Name + ": " + exception.GetType().Name);

    /// <summary>以產品真正的註冊程式碼建立全部三項註冊。</summary>
    private void RegisterEverything()
    {
        Assert.True(new DefaultMailProgram(_root.Registry, _identity, _ => true, NullLogger<DefaultMailProgram>.Instance).Register());
        Assert.True(new StartupOnLoginRegistration(_root.Registry, _identity, NullLogger<StartupOnLoginRegistration>.Instance).Enable());
        new AppUserModelRegistration(_root.Registry, _identity, NullLogger<AppUserModelRegistration>.Instance).Ensure();
    }
}
