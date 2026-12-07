using MailDesk.Core.Integration;
using MailDesk.Desktop.Integration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;

namespace MailDesk.WebView.Tests.Integration;

/// <summary>
/// 預設郵件程式的註冊，以真實的登錄驗證：每個測試使用 <c>HKEY_CURRENT_USER\Software\MailDesk.Tests\&lt;隨機識別&gt;</c> 作為根位置，
/// 結束時刪除；不讀寫使用者真正的註冊，也不開啟系統設定（開啟網址的動作是記錄用的假動作）。
/// 不需要瀏覽器、桌面或前景；放在這個測試專案是因為它參考桌面程式的組件。
/// </summary>
public sealed class DefaultMailProgramRegistryTests : IDisposable
{
    private const string Executable = @"C:\Program Files\MailDesk\MailDesk.exe";
    private const string DefaultProfile = @"C:\Users\someone\AppData\Local\MailDesk";
    private const string RestoredProfile = @"C:\Users\someone\AppData\Local\MailDesk-restored-20261207-1430";

    private readonly TestRegistryRoot _root = new();
    private readonly List<string> _opened = [];

    public void Dispose() => _root.Dispose();

    [Fact]
    public void Registering_for_the_default_profile_writes_every_key_and_value()
    {
        Assert.True(Program(Executable, DefaultProfile).Register());

        Assert.Equal("URL:MailTo Protocol", _root.Read(@"Software\Classes\MailDesk.mailto", null));
        Assert.Equal(string.Empty, _root.Read(@"Software\Classes\MailDesk.mailto", "URL Protocol"));
        Assert.Equal("\"" + Executable + "\",0", _root.Read(@"Software\Classes\MailDesk.mailto\DefaultIcon", null));
        Assert.Equal("\"" + Executable + "\" \"%1\"", _root.Read(@"Software\Classes\MailDesk.mailto\shell\open\command", null));
        Assert.Equal("MailDesk", _root.Read(@"Software\Clients\Mail\MailDesk", null));
        Assert.Equal("MailDesk", _root.Read(@"Software\Clients\Mail\MailDesk\Capabilities", "ApplicationName"));
        Assert.False(string.IsNullOrWhiteSpace(_root.Read(@"Software\Clients\Mail\MailDesk\Capabilities", "ApplicationDescription")));
        Assert.Equal("MailDesk.mailto", _root.Read(@"Software\Clients\Mail\MailDesk\Capabilities\URLAssociations", "mailto"));
        Assert.Equal(@"Software\Clients\Mail\MailDesk\Capabilities", _root.Read(@"Software\RegisteredApplications", "MailDesk"));

        // 只有這三組項目：不寫入系統保護的使用者選擇，也不寫入其他位置
        Assert.Equal(["Classes", "Clients", "RegisteredApplications"], _root.SubKeys("Software").Order(StringComparer.Ordinal));
        Assert.Equal(["MailDesk.mailto"], _root.SubKeys(@"Software\Classes"));
        Assert.Empty(_opened);
    }

    [Fact]
    public void Registering_for_another_profile_adds_the_profile_to_the_command()
    {
        Assert.True(Program(Executable, RestoredProfile).Register());

        Assert.Equal(
            "\"" + Executable + "\" --profile \"" + RestoredProfile + "\" \"%1\"",
            _root.Read(@"Software\Classes\MailDesk.mailto\shell\open\command", null));
    }

    [Fact]
    public void A_profile_at_the_root_of_a_drive_is_quoted_so_that_its_backslash_does_not_escape_the_quote()
    {
        DefaultMailProgram program = Program(Executable, @"D:\");
        Assert.True(program.Register());

        Assert.Equal("\"" + Executable + "\" --profile \"D:\\\\\" \"%1\"", _root.Read(@"Software\Classes\MailDesk.mailto\shell\open\command", null));
        Assert.True(program.GetStatus().IsCurrentProfile);
    }

    [Fact]
    public void The_three_states_are_detected_from_the_registration_and_the_user_choice()
    {
        DefaultMailProgram program = Program(Executable, DefaultProfile);
        Assert.Equal(new DefaultMailProgramStatus(DefaultMailProgramState.NotRegistered, false), program.GetStatus());

        program.Register();
        Assert.Equal(new DefaultMailProgramStatus(DefaultMailProgramState.RegisteredNotDefault, true), program.GetStatus());

        _root.Write(DefaultMailProgram.UserChoiceKey, "ProgId", "MailDesk.mailto");
        Assert.Equal(new DefaultMailProgramStatus(DefaultMailProgramState.Default, true), program.GetStatus());

        _root.Write(DefaultMailProgram.UserChoiceKey, "ProgId", "Other.Mail.mailto");
        Assert.Equal(new DefaultMailProgramStatus(DefaultMailProgramState.RegisteredNotDefault, true), program.GetStatus());
    }

    [Fact]
    public void The_user_choice_alone_without_a_registration_is_not_registered()
    {
        _root.Write(DefaultMailProgram.UserChoiceKey, "ProgId", "MailDesk.mailto");

        Assert.Equal(DefaultMailProgramState.NotRegistered, Program(Executable, DefaultProfile).GetStatus().State);
    }

    [Fact]
    public void An_incomplete_registration_counts_as_not_registered()
    {
        DefaultMailProgram program = Program(Executable, DefaultProfile);
        program.Register();

        _root.Registry.DeleteValue(@"Software\RegisteredApplications", "MailDesk");

        Assert.Equal(DefaultMailProgramState.NotRegistered, program.GetStatus().State);
    }

    [Fact]
    public void The_status_tells_whether_the_registration_opens_the_current_profile()
    {
        Program(Executable, RestoredProfile).Register();

        Assert.False(Program(Executable, DefaultProfile).GetStatus().IsCurrentProfile);
        Assert.True(Program(Executable, RestoredProfile.ToUpperInvariant()).GetStatus().IsCurrentProfile);

        // 最後按下「設為預設」的設定檔取代原本的註冊
        Program(Executable, DefaultProfile).Register();
        Assert.True(Program(Executable, DefaultProfile).GetStatus().IsCurrentProfile);
        Assert.False(Program(Executable, RestoredProfile).GetStatus().IsCurrentProfile);
    }

    [Fact]
    public void The_executable_path_is_not_written_when_nothing_is_registered()
    {
        Assert.False(Program(@"D:\New\MailDesk.exe", DefaultProfile).RefreshExecutablePath());

        Assert.Empty(_root.SubKeys(string.Empty));
    }

    [Fact]
    public void The_executable_path_follows_the_current_executable_when_this_profile_is_registered()
    {
        Program(@"C:\Old\MailDesk.exe", DefaultProfile).Register();

        Assert.True(Program(@"D:\New\MailDesk.exe", DefaultProfile).RefreshExecutablePath());

        Assert.Equal("\"D:\\New\\MailDesk.exe\" \"%1\"", _root.Read(@"Software\Classes\MailDesk.mailto\shell\open\command", null));
        Assert.Equal("\"D:\\New\\MailDesk.exe\",0", _root.Read(@"Software\Classes\MailDesk.mailto\DefaultIcon", null));
        Assert.False(Program(@"D:\New\MailDesk.exe", DefaultProfile).RefreshExecutablePath());
    }

    [Fact]
    public void The_executable_path_is_left_alone_when_another_profile_is_registered()
    {
        Program(@"C:\Old\MailDesk.exe", RestoredProfile).Register();
        string? before = _root.Read(@"Software\Classes\MailDesk.mailto\shell\open\command", null);

        Assert.False(Program(@"D:\New\MailDesk.exe", DefaultProfile).RefreshExecutablePath());

        Assert.Equal(before, _root.Read(@"Software\Classes\MailDesk.mailto\shell\open\command", null));
    }

    [Fact]
    public void Removing_the_registration_deletes_every_item_and_leaves_other_applications_alone()
    {
        _root.Write(@"Software\RegisteredApplications", "Other", @"Software\Other\Capabilities");
        _root.Write(@"Software\Clients\Mail\Other", null, "Other");
        DefaultMailProgram program = Program(Executable, DefaultProfile);
        program.Register();

        Assert.True(program.Unregister());

        Assert.False(_root.Registry.KeyExists(DefaultMailProgram.ProgIdKey));
        Assert.False(_root.Registry.KeyExists(DefaultMailProgram.ClientKey));
        Assert.Null(_root.Read(@"Software\RegisteredApplications", "MailDesk"));
        Assert.Equal(@"Software\Other\Capabilities", _root.Read(@"Software\RegisteredApplications", "Other"));
        Assert.Equal("Other", _root.Read(@"Software\Clients\Mail\Other", null));
        Assert.Equal(DefaultMailProgramState.NotRegistered, program.GetStatus().State);
        Assert.True(program.Unregister());
    }

    [Fact]
    public void Removing_all_system_registrations_removes_the_mail_program_registration()
    {
        AppIdentity identity = new(Executable, DefaultProfile, DefaultProfile);
        Program(Executable, DefaultProfile).Register();

        List<string> failures = [];
        Assert.True(SystemRegistrations.RemoveAll(
            SystemRegistrations.All(_root.Registry, identity, NullLoggerFactory.Instance),
            (registration, exception) => failures.Add(registration.Name + ": " + exception.Message)));

        Assert.Empty(failures);
        Assert.False(_root.Registry.KeyExists(DefaultMailProgram.ProgIdKey));
        Assert.False(_root.Registry.KeyExists(DefaultMailProgram.ClientKey));
        Assert.Null(_root.Read(@"Software\RegisteredApplications", "MailDesk"));
    }

    [Fact]
    public void Opening_the_system_settings_asks_the_shell_for_the_default_apps_page_of_MailDesk()
    {
        Assert.True(Program(Executable, DefaultProfile).OpenSystemSettings());

        Assert.Equal(["ms-settings:defaultapps?registeredAppUser=MailDesk"], _opened);
    }

    [Fact]
    public void The_registry_refuses_to_touch_its_root_itself()
    {
        Assert.Throws<ArgumentException>(() => _root.Registry.DeleteTree(string.Empty));
        Assert.Throws<ArgumentException>(() => _root.Registry.DeleteTree(@"\"));
        Assert.Throws<ArgumentException>(() => _root.Registry.SetString(" ", null, "x"));
    }

    [Fact]
    public void The_test_root_is_removed_when_the_test_ends()
    {
        string path;
        using (var root = new TestRegistryRoot())
        {
            path = root.Path;
            root.Write(@"Software\Classes\Anything", null, "value");
            Assert.True(KeyExists(path));
        }

        Assert.False(KeyExists(path));
    }

    [Fact]
    public void Only_a_test_root_can_be_chosen_through_the_environment()
    {
        string? original = Environment.GetEnvironmentVariable(WindowsUserRegistry.TestRootVariable);
        try
        {
            Environment.SetEnvironmentVariable(WindowsUserRegistry.TestRootVariable, _root.Path);
            Assert.Equal(_root.Path, WindowsUserRegistry.ForProcess().Root);

            Environment.SetEnvironmentVariable(WindowsUserRegistry.TestRootVariable, @"Software\Classes");
            Assert.Equal(string.Empty, WindowsUserRegistry.ForProcess().Root);

            Environment.SetEnvironmentVariable(WindowsUserRegistry.TestRootVariable, WindowsUserRegistry.TestRootPrefix);
            Assert.Equal(string.Empty, WindowsUserRegistry.ForProcess().Root);

            Environment.SetEnvironmentVariable(WindowsUserRegistry.TestRootVariable, null);
            Assert.Equal(string.Empty, WindowsUserRegistry.ForProcess().Root);
        }
        finally
        {
            Environment.SetEnvironmentVariable(WindowsUserRegistry.TestRootVariable, original);
        }
    }

    private static bool KeyExists(string path)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(path);
        return key is not null;
    }

    private DefaultMailProgram Program(string executable, string profile) =>
        new(_root.Registry, new AppIdentity(executable, profile, DefaultProfile), uri =>
        {
            _opened.Add(uri);
            return true;
        }, NullLogger<DefaultMailProgram>.Instance);
}

/// <summary>
/// 測試的登錄根位置：<c>HKEY_CURRENT_USER\Software\MailDesk.Tests\&lt;隨機識別&gt;</c>；處置時刪除整個根位置。
/// </summary>
internal sealed class TestRegistryRoot : IDisposable
{
    public TestRegistryRoot()
    {
        Path = WindowsUserRegistry.TestRootPrefix + Guid.NewGuid().ToString("N");
        Registry = new WindowsUserRegistry(Path);
    }

    /// <summary>相對於 <c>HKEY_CURRENT_USER</c> 的根位置。</summary>
    public string Path { get; }

    public WindowsUserRegistry Registry { get; }

    public string? Read(string key, string? name) => Registry.GetString(key, name);

    public void Write(string key, string? name, string value) => Registry.SetString(key, name, value);

    /// <summary>根位置之下一個鍵的子鍵；空字串是根位置本身。</summary>
    public string[] SubKeys(string key)
    {
        using RegistryKey? opened = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key.Length == 0 ? Path : Path + "\\" + key);
        return opened?.GetSubKeyNames() ?? [];
    }

    public void Dispose()
    {
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(Path, throwOnMissingSubKey: false);

        // 所有測試的根位置都刪除之後，共同的上層鍵也不留下
        string common = WindowsUserRegistry.TestRootPrefix.TrimEnd('\\');
        bool empty;
        using (RegistryKey? parent = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(common))
        {
            empty = parent is { SubKeyCount: 0, ValueCount: 0 };
        }

        if (empty)
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(common, throwOnMissingSubKey: false);
        }
    }
}
