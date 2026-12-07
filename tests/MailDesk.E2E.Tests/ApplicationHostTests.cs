using System.Diagnostics;
using System.Drawing;
using FlaUI.Core.Definitions;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests;

public sealed class ApplicationHostTests
{
    // 等多久才算「關閉主視窗之後行程仍在執行」：足以讓關閉的訊息被處理，又不至於拖慢測試
    private static readonly TimeSpan StaysRunningAfterClose = TimeSpan.FromSeconds(3);

    [Fact]
    public void Application_keeps_its_log_inside_the_profile_it_was_started_with()
    {
        using AppSession session = AppSession.Launch();

        string logsDirectory = Path.Combine(session.ProfileDirectory, "logs");
        string? logFile = Wait.Until(
            () => Directory.Exists(logsDirectory) ? Directory.GetFiles(logsDirectory, "maildesk-*.log").FirstOrDefault() : null,
            AppSession.DefaultFindTimeout);

        Assert.NotNull(logFile);
        string content = ReadWhileOpen(logFile);
        Assert.Contains("started", content, StringComparison.Ordinal);

        // 設定檔位於使用者的暫存資料夾之下，路徑含登入名稱；日誌只應出現代換後的寫法
        Assert.DoesNotContain(Environment.UserName, content, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(0, session.Close());
    }

    [Fact]
    public void Second_launch_on_the_same_profile_hands_over_to_the_running_instance_and_exits()
    {
        using AppSession session = AppSession.Launch();
        session.MainWindow.Patterns.Window.Pattern.SetWindowVisualState(WindowVisualState.Minimized);
        Assert.True(
            Wait.UntilTrue(() => CurrentVisualState(session) == WindowVisualState.Minimized, AppSession.DefaultFindTimeout),
            "The main window did not minimise.");

        (int exitCode, string standardError) = AppSession.RunToExit(["--profile", session.ProfileDirectory]);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, standardError);
        Assert.True(
            Wait.UntilTrue(() => CurrentVisualState(session) == WindowVisualState.Normal, AppSession.DefaultFindTimeout),
            "The running instance did not restore its main window after the second launch.");

        Assert.Equal(0, session.Close());
    }

    [Fact]
    public void Launches_with_different_profiles_run_side_by_side()
    {
        using AppSession first = AppSession.Launch();
        using AppSession second = AppSession.Launch();

        Assert.NotEqual(first.ProcessId, second.ProcessId);
        Assert.NotEqual(first.ProfileDirectory, second.ProfileDirectory);

        Assert.Equal(0, second.Close());
        Assert.Equal(0, first.Close());
    }

    [Theory]
    [InlineData("--bogus")]
    [InlineData("--theme=sepia")]
    [InlineData("--sample-data=yes")]
    [InlineData("--unattended=yes")]
    public void Unrecognised_arguments_stop_the_launch_before_anything_is_created(string argument)
    {
        string profileDirectory = Path.Combine(Path.GetTempPath(), "MailDesk.E2E", Guid.NewGuid().ToString("N"));

        // 自動化執行時不顯示錯誤視窗，行程必須自己立即結束，而不是等到時限被強制結束
        var stopwatch = Stopwatch.StartNew();
        (int exitCode, string standardError) = AppSession.RunToExit(["--profile", profileDirectory, argument], TimeSpan.FromSeconds(15));
        stopwatch.Stop();

        Assert.Equal(2, exitCode);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"The rejected launch took {stopwatch.Elapsed.TotalSeconds:0.0}s to exit.");
        Assert.NotEqual(string.Empty, standardError.Trim());
        Assert.False(Directory.Exists(profileDirectory), "A rejected launch must not create the profile directory.");
    }

    [Theory]
    [InlineData(AppTheme.Light, true)]
    [InlineData(AppTheme.Dark, false)]
    public void Theme_argument_selects_the_appearance_of_the_main_window(AppTheme theme, bool expectLight)
    {
        using AppSession session = AppSession.Launch(new AppLaunchOptions { Theme = theme });

        AssertWindowBackground(session, $"main-window-{theme.ToString().ToLowerInvariant()}", expectLight);
        Assert.Equal(0, session.Close());
    }

    [Theory]
    [InlineData("Light", true)]
    [InlineData("Dark", false)]
    public void Saved_theme_preference_selects_the_appearance_when_no_theme_argument_is_given(string savedTheme, bool expectLight)
    {
        using AppSession session = AppSession.Launch(new AppLaunchOptions
        {
            Theme = null,
            PrepareProfile = profile => File.WriteAllText(
                Path.Combine(profile, "settings.json"),
                $$"""{ "version": 1, "sections": { "appearance": { "theme": "{{savedTheme}}" } } }"""),
        });

        AssertWindowBackground(session, $"main-window-saved-{savedTheme.ToLowerInvariant()}", expectLight);
        Assert.Equal(0, session.Close());
    }

    [Fact]
    public void Corrupt_settings_file_is_kept_as_a_backup_and_the_application_starts_with_defaults()
    {
        const string Corrupt = """{ "version": 1, "sections": { "appearance": { "theme": "Da""";
        using AppSession session = AppSession.Launch(new AppLaunchOptions
        {
            PrepareProfile = profile => File.WriteAllText(Path.Combine(profile, "settings.json"), Corrupt),
        });

        string backup = Assert.Single(Directory.GetFiles(session.ProfileDirectory, "settings.backup-*.json"));
        Assert.Equal(Corrupt, File.ReadAllText(backup));
        Assert.False(File.Exists(Path.Combine(session.ProfileDirectory, "settings.json")), "The corrupt file must be moved aside, not left in place.");

        string logsDirectory = Path.Combine(session.ProfileDirectory, "logs");
        string? entry = Wait.Until(
            () => Directory.GetFiles(logsDirectory, "maildesk-*.log")
                .Select(ReadWhileOpen)
                .FirstOrDefault(content => content.Contains(Path.GetFileName(backup), StringComparison.Ordinal)),
            AppSession.DefaultFindTimeout);
        Assert.NotNull(entry);
        Assert.Contains("Unreadable", entry, StringComparison.Ordinal);

        // 設定檔無法解析，所有偏好都是預設值，關閉主視窗因此是縮到系統匣：行程留著繼續同步與寄送。
        // 這個設定檔不能先改成「關閉主視窗時結束」（那會讓損壞的檔案不再損壞），所以結束交給處置時的行程結束
        session.CloseMainWindow();
        Assert.False(session.WaitForExit(StaysRunningAfterClose));
    }

    [Fact]
    public void Settings_file_that_cannot_be_opened_stops_the_launch_and_is_left_untouched()
    {
        const string Saved = """{ "version": 1, "sections": { "appearance": { "theme": "Dark" } } }""";
        string profileDirectory = Path.Combine(Path.GetTempPath(), "MailDesk.E2E", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profileDirectory);
        string settingsFile = Path.Combine(profileDirectory, "settings.json");
        File.WriteAllText(settingsFile, Saved);
        try
        {
            int exitCode;

            // 另一個程式獨佔開啟設定檔時無法讀取；以預設值繼續會在下次寫入時蓋掉使用者的設定
            using (new FileStream(settingsFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                (exitCode, _) = AppSession.RunToExit(["--profile", profileDirectory], TimeSpan.FromSeconds(15));
            }

            Assert.Equal(1, exitCode);
            Assert.Equal(Saved, File.ReadAllText(settingsFile));
            Assert.Empty(Directory.GetFiles(profileDirectory, "settings.backup-*.json"));
            string log = string.Concat(Directory.GetFiles(Path.Combine(profileDirectory, "logs"), "maildesk-*.log").Select(File.ReadAllText));
            Assert.Contains("[FTL]", log, StringComparison.Ordinal);
            Assert.Contains("Startup failed", log, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(profileDirectory, recursive: true);
        }
    }

    private static void AssertWindowBackground(AppSession session, string screenshotName, bool expectLight)
    {
        string path = session.CaptureScreenshot(screenshotName);
        double luminance;
        using (var bitmap = new Bitmap(path))
        {
            Color center = bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2);
            luminance = (0.2126 * center.R) + (0.7152 * center.G) + (0.0722 * center.B);
        }

        if (expectLight)
        {
            Assert.True(luminance > 165, $"Expected a light window background but the centre pixel has luminance {luminance:F0}.");
        }
        else
        {
            Assert.True(luminance < 90, $"Expected a dark window background but the centre pixel has luminance {luminance:F0}.");
        }
    }

    private static WindowVisualState CurrentVisualState(AppSession session) =>
        session.MainWindow.Patterns.Window.Pattern.WindowVisualState.Value;

    /// <summary>應用程式執行中仍持有日誌檔，讀取時必須允許它繼續寫入。</summary>
    private static string ReadWhileOpen(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
