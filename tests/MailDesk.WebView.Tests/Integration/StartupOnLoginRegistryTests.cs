using MailDesk.Desktop.Integration;
using MailDesk.Desktop.Startup;
using MailDesk.Presentation.Tray;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;

namespace MailDesk.WebView.Tests.Integration;

/// <summary>
/// 開機啟動的註冊，以真實的登錄驗證：每個測試使用 <c>HKEY_CURRENT_USER\Software\MailDesk.Tests\&lt;隨機識別&gt;</c> 作為根位置，
/// 結束時刪除；不寫入使用者真正的開機啟動項目。不需要瀏覽器、桌面或前景；放在這個測試專案是因為它參考桌面程式的組件。
/// </summary>
public sealed class StartupOnLoginRegistryTests : IDisposable
{
    private const string Executable = @"C:\Program Files\MailDesk\MailDesk.exe";
    private const string DefaultProfile = @"C:\Users\someone\AppData\Local\MailDesk";
    private const string OtherProfile = @"C:\Users\someone\AppData\Local\MailDesk-restored-20261207-1430";

    private readonly TestRegistryRoot _root = new();

    public void Dispose() => _root.Dispose();

    [Fact]
    public void Start_on_login_is_off_until_it_is_turned_on()
    {
        StartupOnLoginRegistration startup = Registration(Executable, DefaultProfile);

        Assert.Equal(StartupOnLoginState.Off, startup.GetState());
        Assert.Empty(_root.SubKeys(string.Empty));
    }

    [Fact]
    public void Turning_it_on_writes_the_background_command_under_the_run_key()
    {
        StartupOnLoginRegistration startup = Registration(Executable, DefaultProfile);

        Assert.True(startup.Enable());

        Assert.Equal("MailDesk", startup.ValueName);
        Assert.Equal("\"" + Executable + "\" --background", _root.Read(StartupOnLoginRegistration.RunKey, "MailDesk"));
        Assert.Equal(StartupOnLoginState.On, startup.GetState());

        // 只寫入 Run 鍵的那一個值，不碰其他地方
        Assert.Equal(["MailDesk"], _root.Registry.GetValueNames(StartupOnLoginRegistration.RunKey));
    }

    [Fact]
    public void Another_profile_gets_its_own_value_name_and_carries_the_profile_on_the_command()
    {
        StartupOnLoginRegistration startup = Registration(Executable, OtherProfile);

        Assert.True(startup.Enable());

        // 值名稱加上設定檔雜湊的前 8 個十六進位字元，兩個設定檔因此可以各自登錄
        Assert.StartsWith("MailDesk (", startup.ValueName, StringComparison.Ordinal);
        Assert.EndsWith(")", startup.ValueName, StringComparison.Ordinal);
        Assert.Equal(8, startup.ValueName.Length - "MailDesk ()".Length);

        Assert.Equal(
            "\"" + Executable + "\" --background --profile \"" + OtherProfile + "\"",
            _root.Read(StartupOnLoginRegistration.RunKey, startup.ValueName));

        // 預設的設定檔沒有被登錄
        Assert.Equal(StartupOnLoginState.Off, Registration(Executable, DefaultProfile).GetState());
    }

    [Fact]
    public void Turning_it_off_deletes_the_value_and_leaves_other_applications_alone()
    {
        _root.Write(StartupOnLoginRegistration.RunKey, "Other", @"C:\Other\Other.exe");
        StartupOnLoginRegistration startup = Registration(Executable, DefaultProfile);
        startup.Enable();

        Assert.True(startup.Disable());

        Assert.Null(_root.Read(StartupOnLoginRegistration.RunKey, "MailDesk"));
        Assert.Equal(@"C:\Other\Other.exe", _root.Read(StartupOnLoginRegistration.RunKey, "Other"));
        Assert.Equal(StartupOnLoginState.Off, startup.GetState());

        // 已經關閉時再關一次不是錯誤
        Assert.True(startup.Disable());
    }

    [Fact]
    public void An_item_that_Windows_has_disabled_is_reported_as_disabled_and_not_rewritten()
    {
        StartupOnLoginRegistration startup = Registration(Executable, DefaultProfile);
        startup.Enable();

        // 停用的旗標在值的第一個位元組的最低位元；系統維護這個值，MailDesk 只讀取
        WriteApproval("MailDesk", [3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        Assert.Equal(StartupOnLoginState.DisabledInWindows, startup.GetState());

        WriteApproval("MailDesk", [2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        Assert.Equal(StartupOnLoginState.On, startup.GetState());
    }

    [Fact]
    public void The_disabled_flag_of_another_profile_does_not_affect_this_one()
    {
        StartupOnLoginRegistration startup = Registration(Executable, DefaultProfile);
        startup.Enable();

        WriteApproval("MailDesk (00000000)", [3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]);

        Assert.Equal(StartupOnLoginState.On, startup.GetState());
    }

    [Fact]
    public void The_executable_path_is_not_written_when_start_on_login_is_off()
    {
        Assert.False(Registration(@"D:\New\MailDesk.exe", DefaultProfile).RefreshExecutablePath());

        Assert.Empty(_root.SubKeys(string.Empty));
    }

    [Fact]
    public void The_executable_path_follows_the_current_executable_when_this_profile_is_registered()
    {
        Registration(@"C:\Old\MailDesk.exe", DefaultProfile).Enable();

        Assert.True(Registration(@"D:\New\MailDesk.exe", DefaultProfile).RefreshExecutablePath());

        Assert.Equal("\"D:\\New\\MailDesk.exe\" --background", _root.Read(StartupOnLoginRegistration.RunKey, "MailDesk"));

        // 已經是目前的執行檔時不再寫入
        Assert.False(Registration(@"D:\New\MailDesk.exe", DefaultProfile).RefreshExecutablePath());
    }

    [Fact]
    public void The_executable_path_is_left_alone_when_the_item_opens_another_profile()
    {
        // 另一個安裝用同一個值名稱登錄了別的設定檔：命令列不是這個設定檔，不更新
        _root.Write(
            StartupOnLoginRegistration.RunKey,
            "MailDesk",
            "\"C:\\Old\\MailDesk.exe\" --background --profile \"" + OtherProfile + "\"");

        Assert.False(Registration(@"D:\New\MailDesk.exe", DefaultProfile).RefreshExecutablePath());

        Assert.Equal(
            "\"C:\\Old\\MailDesk.exe\" --background --profile \"" + OtherProfile + "\"",
            _root.Read(StartupOnLoginRegistration.RunKey, "MailDesk"));
    }

    [Fact]
    public void Removing_all_system_registrations_removes_the_start_on_login_item()
    {
        var identity = new AppIdentity(Executable, DefaultProfile, DefaultProfile);
        Registration(Executable, DefaultProfile).Enable();

        List<string> failures = [];
        Assert.True(SystemRegistrations.RemoveAll(
            SystemRegistrations.All(_root.Registry, identity, NullLoggerFactory.Instance),
            (registration, exception) => failures.Add(registration.Name + ": " + exception.Message)));

        Assert.Empty(failures);
        Assert.Null(_root.Read(StartupOnLoginRegistration.RunKey, "MailDesk"));
    }

    /// <summary>寫入 Windows 用來記錄停用的二進位值；測試的根位置之下，不碰真正的項目。</summary>
    private void WriteApproval(string valueName, byte[] flags)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(
            _root.Path + "\\" + StartupOnLoginRegistration.StartupApprovedKey);
        key.SetValue(valueName, flags, RegistryValueKind.Binary);
    }

    private StartupOnLoginRegistration Registration(string executable, string profile) =>
        new(_root.Registry, new AppIdentity(executable, profile, DefaultProfile), NullLogger<StartupOnLoginRegistration>.Instance);
}
