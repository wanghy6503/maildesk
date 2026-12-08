using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests.Performance;

/// <summary>一次冷啟動的三個時間點（毫秒），從 <see cref="Process.Start(ProcessStartInfo)"/> 之前起算。</summary>
/// <param name="Window">主視窗出現在輔助技術的樹中。</param>
/// <param name="Interactive">外殼可以操作：資料夾窗格、清單窗格與閱讀窗格都已建立。</param>
/// <param name="FirstRows">清單的第一頁顯示：第一列出現（沒有郵件時是清單的空狀態）。</param>
internal sealed record ColdStart(double Window, double Interactive, double FirstRows);

/// <summary>
/// 量測一次冷啟動：直接啟動指定的執行檔（也可以是自足式發行的輸出），以 UI Automation 等待各個時間點，
/// 量完就關閉。不送出任何作業系統層級的輸入，也不主動把視窗帶到前景。
/// </summary>
internal static class ColdStartProbe
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(20);

    /// <summary>以 <paramref name="profileDirectory"/> 啟動 <paramref name="executable"/> 一次並量測；設定檔目錄必須已經備妥。</summary>
    public static ColdStart Measure(string executable, string profileDirectory)
    {
        DpiAwareness.Ensure();
        ProfileSettings.EnsureCloseExits(profileDirectory);
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        foreach (string argument in new[] { "--profile", profileDirectory, "--theme", "light", "--unattended" })
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var automation = new UIA3Automation();
        long start = Stopwatch.GetTimestamp();
        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Process.Start returned no process for {executable}.");
        try
        {
            Window window = Wait.Until(
                () => automation.GetDesktop()
                    .FindAllChildren(condition => condition.ByProcessId(process.Id))
                    .Select(element => element.AsWindow())
                    .FirstOrDefault(found => found.Properties.AutomationId.ValueOrDefault == ShellIds.MainWindow),
                Timeout,
                giveUp: () => process.HasExited)
                ?? throw new AppLaunchException(
                    $"MailDesk (pid {process.Id}) did not show its main window within {Timeout.TotalSeconds:0} s.",
                    process.Id,
                    profileDirectory);
            double windowAt = Elapsed(start);

            AutomationElement list = Find(window, ShellIds.ListRows);
            Find(window, ShellIds.FolderPane);
            Find(window, ShellIds.ReadingPane);
            double interactiveAt = Elapsed(start);

            bool shown = Wait.UntilTrue(
                () => list.FindFirstDescendant(condition => condition.ByClassName("MailRow")) is not null
                    || window.FindFirstDescendant(condition => condition.ByAutomationId(ShellIds.ListEmpty)) is not null,
                Timeout);
            double rowsAt = Elapsed(start);
            Assert.True(shown, "The list did not show its first page.");

            return new ColdStart(windowAt, interactiveAt, rowsAt);
        }
        finally
        {
            Close(process, automation);
        }
    }

    private static AutomationElement Find(Window window, string automationId) =>
        Wait.Until(() => window.FindFirstDescendant(condition => condition.ByAutomationId(automationId)), Timeout)
        ?? throw new TimeoutException($"'{automationId}' did not appear within {Timeout.TotalSeconds:0} s.");

    private static double Elapsed(long start) => Stopwatch.GetElapsedTime(start).TotalMilliseconds;

    private static void Close(Process process, UIA3Automation automation)
    {
        if (!process.HasExited
            && automation.GetDesktop().FindAllChildren(condition => condition.ByProcessId(process.Id)).FirstOrDefault() is { } anyWindow
            && anyWindow.Properties.NativeWindowHandle.ValueOrDefault is { } handle
            && handle != 0)
        {
            NativeMethods.PostMessage(handle, NativeMethods.WmSysCommand, NativeMethods.ScClose, 0);
        }

        if (!process.WaitForExit(CloseTimeout))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(CloseTimeout);
        }
    }
}
