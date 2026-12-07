using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using MailDesk.E2E.Tests.Harness;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Smtp;
using Microsoft.Win32;

namespace MailDesk.E2E.Tests;

/// <summary>
/// 啟動路由的旅程，對真實的 IMAP 伺服器（Dovecot）：第二次啟動帶 <c>mailto:</c> 網址時，既有的執行個體開啟撰寫視窗並帶入收件者與主旨；
/// 第一次啟動帶 <c>--compose</c> 時開啟撰寫視窗。需要 Docker。只使用 UI Automation 的樣式，不送出鍵盤或滑鼠輸入。
/// </summary>
public sealed class LaunchRoutingJourneyTests(AccountWizardDovecot dovecot) : IClassFixture<AccountWizardDovecot>
{
    private const string ComposeWindowId = "MailDesk.ComposeWindow";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task L01_a_second_launch_with_a_mailto_link_opens_a_compose_window_with_its_recipient_and_subject()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        using AppSession session = AppSession.Launch(OperationJourneyTests.Options());
        try
        {
            MailAccountSetup.Add(session, account, "啟動", dovecot.Server.Port, smtp);

            // 第二次啟動把參數交給既有的執行個體後以 0 結束；附件參數被忽略
            (int exitCode, string error) = AppSession.RunToExit(
                ["--profile", session.ProfileDirectory, "mailto:someone@example.org?subject=Launch%20test&body=Hello&attach=C:%5CWindows%5Cwin.ini"]);
            Assert.True(exitCode == 0, "The second launch did not hand over its arguments: " + error);

            AutomationElement window = WaitForComposeWindow(session);
            AutomationElement subject = Within(window, "MailDesk.Compose.Subject");
            Assert.True(
                Wait.UntilTrue(() => subject.Patterns.Value.Pattern.Value.Value == "Launch test", Timeout),
                "The subject was not taken from the link: " + subject.Patterns.Value.Pattern.Value.Value);
            AutomationElement to = Within(window, "MailDesk.Compose.To");
            Assert.True(
                Wait.UntilTrue(() => Text(to).Contains("someone@example.org", StringComparison.Ordinal), Timeout),
                "The recipient was not taken from the link: " + Text(to));
            Assert.DoesNotContain("win.ini", Text(window), StringComparison.OrdinalIgnoreCase);
            session.CaptureScreenshot("l01-mailto-compose", window);

            window.Patterns.Window.Pattern.Close();
            Assert.True(Wait.UntilTrue(() => ComposeWindows(session).Length == 0, Timeout), "The compose window did not close.");
            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("l01");
            throw;
        }
    }

    [Fact]
    public async Task L02_a_first_launch_with_compose_opens_a_compose_window()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        using AppSession first = AppSession.Launch(OperationJourneyTests.Options());
        MailAccountSetup.Add(first, account, "新信", dovecot.Server.Port, smtp);
        Assert.Equal(0, first.Close());

        using AppSession session = first.Relaunch(new AppLaunchOptions { Theme = AppTheme.Light, ExtraArguments = ["--compose"] });
        try
        {
            AutomationElement window = WaitForComposeWindow(session);
            Assert.Equal("新郵件", window.Name);

            window.Patterns.Window.Pattern.Close();
            Assert.True(Wait.UntilTrue(() => ComposeWindows(session).Length == 0, Timeout), "The compose window did not close.");
            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("l02");
            throw;
        }
    }

    private static AutomationElement WaitForComposeWindow(AppSession session)
    {
        AutomationElement? window = Wait.Until(() => ComposeWindows(session).FirstOrDefault(), Timeout);
        Assert.True(window is not null, "No compose window opened.");
        Assert.Single(ComposeWindows(session));
        return window;
    }

    private static AutomationElement[] ComposeWindows(AppSession session) =>
        session.MainWindow.Automation.GetDesktop().FindAllChildren(condition =>
            condition.ByProcessId(session.ProcessId).And(condition.ByAutomationId(ComposeWindowId)));

    private static AutomationElement Within(AutomationElement parent, string automationId) =>
        Wait.Until(() => parent.FindFirstDescendant(condition => condition.ByAutomationId(automationId)), Timeout)
        ?? throw new InvalidOperationException($"'{automationId}' is not in the compose window.");

    private static string Text(AutomationElement element) =>
        string.Join(" ", element.FindAllDescendants().Select(child => child.Properties.Name.ValueOrDefault).Where(name => !string.IsNullOrWhiteSpace(name)));
}

/// <summary>
/// <c>--unregister</c>：不取得單一執行個體、不建立設定檔目錄、不開啟視窗，移除註冊後以 0 結束。
/// 應用程式的登錄讀寫以環境變數導到 <c>HKEY_CURRENT_USER\Software\MailDesk.Tests\&lt;隨機識別&gt;</c>，不碰使用者真正的註冊；結束時刪除。
/// </summary>
public sealed class UnregisterLaunchTests
{
    private const string TestRootPrefix = @"Software\MailDesk.Tests\";
    private const string TestRootVariable = "MAILDESK_TEST_REGISTRY_ROOT";

    [Fact]
    public async Task Unregister_removes_the_registration_creates_no_profile_directory_and_exits_with_zero()
    {
        string root = TestRootPrefix + Guid.NewGuid().ToString("N");
        string profile = Path.Combine(Path.GetTempPath(), "MailDesk.E2E", Guid.NewGuid().ToString("N"));
        try
        {
            Write(root, @"Software\Classes\MailDesk.mailto\shell\open\command", null, "\"C:\\MailDesk\\MailDesk.exe\" \"%1\"");
            Write(root, @"Software\Clients\Mail\MailDesk\Capabilities\URLAssociations", "mailto", "MailDesk.mailto");
            Write(root, @"Software\RegisteredApplications", "MailDesk", @"Software\Clients\Mail\MailDesk\Capabilities");
            Write(root, @"Software\RegisteredApplications", "Other", @"Software\Other\Capabilities");

            var start = new ProcessStartInfo(BuildOutput.ExecutablePath)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(BuildOutput.ExecutablePath)!,
                RedirectStandardError = true,
            };
            start.Environment[TestRootVariable] = root;
            foreach (string argument in new[] { "--unattended", "--unregister", "--profile", profile })
            {
                start.ArgumentList.Add(argument);
            }

            using Process process = Process.Start(start) ?? throw new InvalidOperationException("MailDesk did not start.");
            Task<string> error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(20));
                try
                {
                    await process.WaitForExitAsync(deadline.Token);
                }
                catch (OperationCanceledException)
                {
                    process.Kill(entireProcessTree: true);
                    Assert.Fail("MailDesk --unregister did not exit on its own.");
                }
            }

            Assert.True(process.ExitCode == 0, $"Exit code {process.ExitCode}: {await error}");
            Assert.False(Directory.Exists(profile), "--unregister must not create the profile directory.");
            Assert.False(KeyExists(root + @"\Software\Classes\MailDesk.mailto"));
            Assert.False(KeyExists(root + @"\Software\Clients\Mail\MailDesk"));
            using RegistryKey? applications = Registry.CurrentUser.OpenSubKey(root + @"\Software\RegisteredApplications");
            Assert.Null(applications?.GetValue("MailDesk"));
            Assert.Equal(@"Software\Other\Capabilities", applications?.GetValue("Other"));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
            DeleteIfEmpty(TestRootPrefix.TrimEnd('\\'));
            if (Directory.Exists(profile))
            {
                Directory.Delete(profile, recursive: true);
            }
        }
    }

    private static void Write(string root, string key, string? name, string value)
    {
        using RegistryKey created = Registry.CurrentUser.CreateSubKey(root + "\\" + key);
        created.SetValue(name ?? string.Empty, value);
    }

    private static bool KeyExists(string path)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(path);
        return key is not null;
    }

    /// <summary>所有測試的根位置都刪除之後，共同的上層鍵也不留下。</summary>
    private static void DeleteIfEmpty(string path)
    {
        bool empty;
        using (RegistryKey? key = Registry.CurrentUser.OpenSubKey(path))
        {
            empty = key is { SubKeyCount: 0, ValueCount: 0 };
        }

        if (empty)
        {
            Registry.CurrentUser.DeleteSubKey(path, throwOnMissingSubKey: false);
        }
    }
}
