using MailDesk.Desktop.Integration;
using MailDesk.Desktop.Notifications;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.WebView.Tests.Integration;

/// <summary>
/// 通知的應用程式識別註冊，以真實的登錄驗證：每個測試使用 <c>HKEY_CURRENT_USER\Software\MailDesk.Tests\&lt;隨機識別&gt;</c>
/// 作為根位置，結束時刪除；不寫入使用者真正的註冊，也不顯示任何真正的通知。
/// 不需要瀏覽器、桌面或前景；放在這個測試專案是因為它參考桌面程式的組件。
/// </summary>
public sealed class NotificationRegistryTests : IDisposable
{
    private const string Executable = @"C:\Program Files\MailDesk\MailDesk.exe";
    private const string DefaultProfile = @"C:\Users\someone\AppData\Local\MailDesk";
    private const string OtherProfile = @"C:\Users\someone\AppData\Local\MailDesk-restored-20261207-1430";

    private readonly TestRegistryRoot _root = new();

    public void Dispose() => _root.Dispose();

    [Fact]
    public void Nothing_is_written_until_the_first_notification_has_to_be_shown()
    {
        AppUserModelRegistration registration = Registration(DefaultProfile);

        Assert.False(_root.Registry.KeyExists(registration.Key));
        Assert.Empty(_root.SubKeys(string.Empty));
    }

    [Fact]
    public void The_first_notification_registers_the_name_the_notification_centre_shows()
    {
        AppUserModelRegistration registration = Registration(DefaultProfile);

        registration.Ensure();

        Assert.Equal(@"Software\Classes\AppUserModelId\MailDesk.Desktop", registration.Key);
        Assert.Equal("MailDesk", _root.Read(registration.Key, AppUserModelRegistration.DisplayNameValue));

        // 存放庫中還沒有圖示檔，所以註冊只寫名稱
        Assert.Null(registration.IconPath);
        Assert.Equal([AppUserModelRegistration.DisplayNameValue], _root.Registry.GetValueNames(registration.Key));
    }

    [Fact]
    public void Another_profile_gets_its_own_identity_and_a_name_that_tells_the_two_apart()
    {
        AppUserModelRegistration registration = Registration(OtherProfile);

        registration.Ensure();

        Assert.NotEqual(@"Software\Classes\AppUserModelId\MailDesk.Desktop", registration.Key);
        Assert.StartsWith(AppUserModelRegistration.KeyPrefix + AppIdentity.DefaultAppUserModelId + ".P", registration.Key, StringComparison.Ordinal);
        Assert.Equal("MailDesk (MailDesk-restored-20261207-1430)", _root.Read(registration.Key, AppUserModelRegistration.DisplayNameValue));

        // 預設的設定檔沒有被註冊
        Assert.False(_root.Registry.KeyExists(Registration(DefaultProfile).Key));
    }

    [Fact]
    public void Registering_again_in_the_same_run_writes_nothing_more()
    {
        AppUserModelRegistration registration = Registration(DefaultProfile);
        registration.Ensure();
        _root.Write(registration.Key, AppUserModelRegistration.DisplayNameValue, "Changed by someone else");

        registration.Ensure();

        Assert.Equal("Changed by someone else", _root.Read(registration.Key, AppUserModelRegistration.DisplayNameValue));
    }

    [Fact]
    public void Removing_all_system_registrations_removes_the_notification_identity()
    {
        var identity = new AppIdentity(Executable, DefaultProfile, DefaultProfile);
        AppUserModelRegistration registration = Registration(DefaultProfile);
        registration.Ensure();
        Assert.True(_root.Registry.KeyExists(registration.Key));

        List<string> failures = [];
        Assert.True(SystemRegistrations.RemoveAll(
            SystemRegistrations.All(_root.Registry, identity, NullLoggerFactory.Instance),
            (one, exception) => failures.Add(one.Name + ": " + exception.Message)));

        Assert.Empty(failures);
        Assert.False(_root.Registry.KeyExists(registration.Key));

        // 沒有註冊時再移除一次不是錯誤
        registration.Remove();
    }

    private AppUserModelRegistration Registration(string profile) =>
        new(_root.Registry, new AppIdentity(Executable, profile, DefaultProfile), NullLogger<AppUserModelRegistration>.Instance);
}
