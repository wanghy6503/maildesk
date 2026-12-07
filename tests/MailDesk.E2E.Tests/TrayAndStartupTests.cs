using System.Diagnostics;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests;

/// <summary>
/// 常駐行為的端對端驗證：關閉主視窗之後留在系統匣繼續執行、第二次啟動把主視窗帶回來，以及以背景啟動時主視窗不顯示。
/// 這裡不碰系統匣圖示本身（它不是 UI Automation 的視窗）；驗證的是行程與主視窗的狀態。
/// </summary>
public sealed class TrayAndStartupTests
{
    // 關閉主視窗之後等這麼久：足以讓關閉的訊息被處理完，仍在執行才算真的縮到系統匣
    private static readonly TimeSpan StaysRunningAfterClose = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan BackgroundStartTimeout = TimeSpan.FromSeconds(30);

    /// <summary>「關閉主視窗時」維持產品的預設（縮到系統匣）。</summary>
    private static AppLaunchOptions MinimisesToTray() => new()
    {
        CloseMainWindowExits = false,
        PrepareProfile = ProfileSettings.InChinese().Prepare,
    };

    [Fact]
    public void Closing_the_main_window_leaves_MailDesk_running_in_the_tray()
    {
        using AppSession session = AppSession.Launch(MinimisesToTray());

        session.CloseMainWindow();

        Assert.False(session.WaitForExit(StaysRunningAfterClose), "MailDesk must keep running when the main window is closed.");
        Assert.False(session.MainWindowIsVisible, "The main window must be hidden, not just inactive.");
    }

    [Fact]
    public void A_second_launch_brings_the_hidden_main_window_back()
    {
        using AppSession session = AppSession.Launch(MinimisesToTray());
        session.CloseMainWindow();
        Assert.False(session.WaitForExit(StaysRunningAfterClose));

        // 第二次啟動把參數轉交給執行中的執行個體後自己結束
        (int exitCode, string standardError) = AppSession.RunToExit(["--profile", session.ProfileDirectory]);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, standardError.Trim());
        Assert.True(
            Wait.UntilTrue(() => session.MainWindowIsVisible, AppSession.DefaultFindTimeout),
            "The hidden main window must be shown again by the second launch.");

        // 關閉主視窗只會再縮到系統匣，行程照常執行；結束由工作階段的釋放終止
        session.CloseMainWindow();
        Assert.False(session.WaitForExit(StaysRunningAfterClose), "MailDesk must keep running when the main window is closed again.");
    }

    [Fact]
    public void Starting_in_the_background_loads_the_shell_without_showing_the_main_window()
    {
        string profileDirectory = Path.Combine(Path.GetTempPath(), "MailDesk.E2E", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profileDirectory);
        ProfileSettings.InChinese().WriteTo(profileDirectory);
        Process? process = null;
        try
        {
            // 主視窗不顯示，所以不能用等待視窗的啟動流程：以日誌確認外殼已經載入
            process = Process.Start(new ProcessStartInfo(BuildOutput.ExecutablePath)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(BuildOutput.ExecutablePath)!,
                ArgumentList = { "--unattended", "--background", "--profile", profileDirectory },
            })!;

            string logsDirectory = Path.Combine(profileDirectory, "logs");
            Assert.True(
                Wait.UntilTrue(
                    () => Directory.Exists(logsDirectory) && Directory.GetFiles(logsDirectory, "maildesk-*.log").Length > 0,
                    BackgroundStartTimeout),
                "MailDesk did not start in the background.");

            Assert.False(process.HasExited);
            Assert.False(HasVisibleWindow(process), "No window may be visible when MailDesk starts in the background.");

            // 第二次啟動顯示主視窗；外殼已經載入，不需要重新載入
            Assert.Equal(0, AppSession.RunToExit(["--profile", profileDirectory]).ExitCode);
            Assert.True(Wait.UntilTrue(() => HasVisibleWindow(process), AppSession.DefaultFindTimeout));
        }
        finally
        {
            if (process is { HasExited: false })
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(AppSession.DefaultCloseTimeout);
            }

            process?.Dispose();
            try
            {
                Directory.Delete(profileDirectory, recursive: true);
            }
            catch (IOException)
            {
                // 檔案控制代碼還沒釋放；暫存目錄由系統清理
            }
        }
    }

    /// <summary>行程有沒有顯示中的主視窗；視窗隱藏時這個控制代碼是零。</summary>
    private static bool HasVisibleWindow(Process process)
    {
        process.Refresh();
        return process.MainWindowHandle != nint.Zero;
    }
}
