using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests;

public sealed class AppLaunchTests
{
    [Fact]
    public void Application_starts_in_an_isolated_profile_shows_its_main_window_and_closes_with_exit_code_zero()
    {
        int processId;
        string profileDirectory;
        using (AppSession session = AppSession.Launch())
        {
            processId = session.ProcessId;
            profileDirectory = session.ProfileDirectory;
            try
            {
                Assert.StartsWith(Path.GetTempPath(), profileDirectory, StringComparison.OrdinalIgnoreCase);
                Assert.True(Directory.Exists(profileDirectory), "The harness must create the profile directory before launch.");

                AutomationElement found = session.FindElement(AppLaunchOptions.DefaultMainWindowAutomationId);
                Assert.Equal(session.MainWindow, found);
                // 測試的設定檔不是預設的設定檔：標題加上設定檔資料夾的名稱
                Assert.Equal("MailDesk - " + Path.GetFileName(profileDirectory), session.MainWindow.Title);

                string screenshot = session.CaptureScreenshot("main-window");
                AssertScreenshotShowsWindow(screenshot, session);

                Assert.Equal(0, session.Close());
            }
            catch
            {
                session.TryCaptureDiagnosticScreenshot("main-window");
                throw;
            }
        }

        AssertProcessIsGone(processId);
        Assert.False(Directory.Exists(profileDirectory), "The harness must delete the profile directory after the run.");
    }

    [Fact]
    public void Launch_waiting_for_a_window_that_never_appears_times_out_with_diagnostics_and_leaves_nothing_behind()
    {
        var options = new AppLaunchOptions
        {
            MainWindowAutomationId = "MailDesk.WindowThatDoesNotExist",
            MainWindowTimeout = TimeSpan.FromSeconds(3),
        };

        var stopwatch = Stopwatch.StartNew();
        AppLaunchException exception = Assert.Throws<AppLaunchException>(() => AppSession.Launch(options));
        stopwatch.Stop();

        Assert.Contains("'MailDesk.WindowThatDoesNotExist'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("did not appear within", exception.Message, StringComparison.Ordinal);
        // 診斷訊息列出實際出現的視窗，方便判斷是識別碼寫錯還是應用程式根本沒有顯示視窗
        Assert.Contains($"'{AppLaunchOptions.DefaultMainWindowAutomationId}' titled 'MailDesk - {Path.GetFileName(exception.ProfileDirectory)}'", exception.Message, StringComparison.Ordinal);
        Assert.InRange(stopwatch.Elapsed, options.MainWindowTimeout, options.MainWindowTimeout + TimeSpan.FromSeconds(20));

        AssertProcessIsGone(exception.ProcessId);
        Assert.False(Directory.Exists(exception.ProfileDirectory), "The harness must delete the profile directory after a failed launch.");
    }

    private static void AssertScreenshotShowsWindow(string path, AppSession session)
    {
        Assert.True(File.Exists(path), $"Screenshot {path} was not written.");

        // 截圖必須與視窗在螢幕上實際可見的範圍一樣大（實體像素），不含看不見的縮放邊框
        Rectangle visible = ScreenCapture.GetVisibleBounds(session.MainWindowHandle);
        Rectangle automationBounds = session.MainWindow.BoundingRectangle;
        Assert.True(automationBounds.Contains(visible), $"Visible bounds {visible} should lie within the automation bounds {automationBounds}.");

        using var image = new Bitmap(path);
        Assert.Equal(visible.Size, image.Size);

        // 排除空白或透明的無效影像：幾乎不能有完全透明的像素，且至少要有標題列、內容與文字等多種顏色
        BitmapData data = image.LockBits(new Rectangle(Point.Empty, image.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        int[] pixels = new int[data.Width * data.Height];
        try
        {
            for (int row = 0; row < data.Height; row++)
            {
                Marshal.Copy(data.Scan0 + (row * data.Stride), pixels, row * data.Width, data.Width);
            }
        }
        finally
        {
            image.UnlockBits(data);
        }

        int transparent = pixels.Count(pixel => (uint)pixel >> 24 == 0);
        int distinctColors = pixels.Distinct().Take(16).Count();
        Assert.True(transparent < pixels.Length / 100, $"{transparent} of {pixels.Length} pixels are fully transparent.");
        Assert.True(distinctColors >= 3, $"The screenshot has only {distinctColors} distinct colors.");
    }

    private static void AssertProcessIsGone(int processId)
    {
        Process? process = null;
        try
        {
            process = Process.GetProcessById(processId);
        }
        catch (ArgumentException)
        {
            // 行程識別碼已不存在
        }

        using (process)
        {
            // 識別碼可能已被系統重新分配給無關的行程，因此只在仍是 MailDesk 時視為殘留
            bool stillRunning = process is not null && !process.HasExited
                && string.Equals(process.ProcessName, "MailDesk", StringComparison.OrdinalIgnoreCase);
            Assert.False(stillRunning, $"MailDesk process {processId} started by the test is still running.");
        }
    }
}
