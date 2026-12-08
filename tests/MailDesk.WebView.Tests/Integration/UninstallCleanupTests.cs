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

    /// <summary>
    /// 以 <c>--profile</c> 用過的其他設定檔也有自己的開機啟動項目與通知的應用程式識別；解除安裝以預設設定檔的身分執行，
    /// 仍然要把它們一併移除。
    /// </summary>
    [Fact]
    public void The_startup_entries_and_notification_identities_of_other_profiles_are_removed_too()
    {
        AppIdentity other = new(Executable, @"D:\Mail\Work", Profile);
        RegisterEverything();
        Assert.True(new StartupOnLoginRegistration(_root.Registry, other, NullLogger<StartupOnLoginRegistration>.Instance).Enable());
        AppUserModelRegistration otherIdentity = new(_root.Registry, other, NullLogger<AppUserModelRegistration>.Instance);
        otherIdentity.Ensure();
        string otherStartupValue = "MailDesk (" + other.ProfileHash[..8] + ")";
        Assert.NotNull(_root.Read(StartupOnLoginRegistration.RunKey, otherStartupValue));
        Assert.True(_root.Registry.KeyExists(otherIdentity.Key));

        Assert.True(Clean());

        Assert.Empty(_failures);
        Assert.Empty(_root.Registry.GetValueNames(StartupOnLoginRegistration.RunKey));
        Assert.Empty(_root.SubKeys(AppUserModelRegistration.KeyPrefix.TrimEnd('\\')));
    }

    /// <summary>
    /// 其他設定檔的項目只能從名稱辨識，所以只移除完全符合 MailDesk 格式的名稱；
    /// 同一個鍵中其他程式的項目，以及只是相似的名稱都保留。
    /// </summary>
    [Fact]
    public void Entries_of_other_programs_in_the_same_keys_are_left_alone()
    {
        string[] keptValues =
        [
            "Contoso Mail",
            "MailDesk (1234567)",
            "MailDesk (123456789)",
            "MailDesk (abcdef12)",
            "MailDesk (1234ABCD) copy",
            "MailDesk Helper",
        ];
        string[] keptKeys =
        [
            "Contoso.Mail",
            "MailDesk.Desktop.P0123456789ABCDE",
            "MailDesk.DesktopX.P0123456789ABCDEF",
            "MailDesk.Desktop.P0123456789ABCDEF0",
        ];
        foreach (string name in keptValues)
        {
            _root.Write(StartupOnLoginRegistration.RunKey, name, @"C:\Program Files\Other\other.exe");
        }

        foreach (string key in keptKeys)
        {
            _root.Write(AppUserModelRegistration.KeyPrefix + key, AppUserModelRegistration.DisplayNameValue, "Other");
        }

        _root.Write(StartupOnLoginRegistration.RunKey, "MailDesk (0123ABCD)", Executable);
        _root.Write(AppUserModelRegistration.KeyPrefix + "MailDesk.Desktop.P0123456789ABCDEF", AppUserModelRegistration.DisplayNameValue, "MailDesk (Work)");

        Assert.True(Clean());

        Assert.Empty(_failures);
        Assert.Equal(keptValues.Order(StringComparer.Ordinal), _root.Registry.GetValueNames(StartupOnLoginRegistration.RunKey).Order(StringComparer.Ordinal));
        Assert.Equal(keptKeys.Order(StringComparer.Ordinal), _root.Registry.GetSubKeyNames(AppUserModelRegistration.KeyPrefix).Order(StringComparer.Ordinal));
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
