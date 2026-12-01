using System.Drawing;
using FlaUI.Core.Definitions;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests;

public sealed class ApplicationHostTests
{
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
    public void Unrecognised_arguments_stop_the_launch_before_anything_is_created(string argument)
    {
        string profileDirectory = Path.Combine(Path.GetTempPath(), "MailDesk.E2E", Guid.NewGuid().ToString("N"));

        (int exitCode, string standardError) = AppSession.RunToExit(["--profile", profileDirectory, argument]);

        Assert.Equal(2, exitCode);
        Assert.NotEqual(string.Empty, standardError.Trim());
        Assert.False(Directory.Exists(profileDirectory), "A rejected launch must not create the profile directory.");
    }

    [Theory]
    [InlineData(AppTheme.Light, true)]
    [InlineData(AppTheme.Dark, false)]
    public void Theme_argument_selects_the_appearance_of_the_main_window(AppTheme theme, bool expectLight)
    {
        using AppSession session = AppSession.Launch(new AppLaunchOptions { Theme = theme });

        string path = session.CaptureScreenshot($"main-window-{theme.ToString().ToLowerInvariant()}");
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

        Assert.Equal(0, session.Close());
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
