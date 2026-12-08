using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests.Performance;

/// <summary>一次冷啟動的三個時間點（毫秒），從 <see cref="Process.Start(ProcessStartInfo)"/> 之前起算。</summary>
/// <param name="Window">主視窗出現在輔助技術的樹中。</param>
/// <param name="Interactive">可以操作：主視窗的執行緒已經在處理訊息，使用者的操作會有反應。</param>
/// <param name="Folders">資料夾窗格出現在輔助技術的樹中；第一次深入查詢會把整棵樹建起來，這個時間含那段成本。</param>
/// <param name="ReadingPane">閱讀窗格出現在輔助技術的樹中（它內含瀏覽器元件，比其他窗格晚）。</param>
/// <param name="FirstRows">清單的第一頁顯示：第一列出現（沒有郵件時是清單的空狀態）。</param>
/// <param name="FirstLogLine">
/// 應用程式寫下第一行日誌：在這之前是執行階段載入、參數解析、單一執行個體、日誌與相依注入的建立、
/// 郵件資料庫的移轉與應用程式物件的初始化。
/// </param>
/// <param name="ShellStarted">啟動完成的那一行日誌，緊接著就是顯示主視窗。</param>
internal sealed record ColdStart(double Window, double Folders, double Interactive, double ReadingPane, double FirstRows, double FirstLogLine, double ShellStarted);

/// <summary>
/// 量測一次冷啟動：直接啟動指定的執行檔（也可以是自足式發行的輸出），以 UI Automation 等待各個時間點，
/// 量完就關閉。不送出任何作業系統層級的輸入，也不主動把視窗帶到前景。
/// </summary>
internal static class ColdStartProbe
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan RespondTimeout = TimeSpan.FromMilliseconds(200);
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
            // 主視窗出現的時間以視窗本身為準，不走輔助技術的桌面列舉：那個列舉要走過桌面上所有程式的視窗，
            // 在忙碌的機器上本身就要好幾秒，會被誤算成應用程式的啟動時間
            nint handle = 0;
            Window? window = null;
            var waiting = Stopwatch.StartNew();
            while (window is null && waiting.Elapsed < Timeout && !process.HasExited)
            {
                process.Refresh();
                handle = process.MainWindowHandle;
                if (handle == 0)
                {
                    continue;
                }

                // 由視窗控制代碼直接取得元素，不走桌面的列舉；識別碼還讀不到時代表視窗才剛建立，繼續等
                AutomationElement element = automation.FromHandle(handle);
                if (element.Properties.AutomationId.ValueOrDefault == ShellIds.MainWindow)
                {
                    window = element.AsWindow();
                }
            }

            if (window is null)
            {
                throw new AppLaunchException(
                    $"MailDesk (pid {process.Id}) did not show its main window within {Timeout.TotalSeconds:0} s.",
                    process.Id,
                    profileDirectory);
            }

            double windowAt = Elapsed(start);

            // 可以操作：視窗的執行緒已經在處理訊息，使用者按下去會有反應
            var responding = Stopwatch.StartNew();
            while (!PerfNative.RespondsToMessages(handle, RespondTimeout) && responding.Elapsed < Timeout)
            {
            }

            double interactiveAt = Elapsed(start);

            // 第一次深入查詢輔助技術的樹時，整棵樹（含瀏覽器元件）才被建立，這段成本屬於量測而不是應用程式
            Find(window, ShellIds.FolderPane);
            double foldersAt = Elapsed(start);
            AutomationElement list = Find(window, ShellIds.ListRows);
            Find(window, ShellIds.ReadingPane);
            double readingAt = Elapsed(start);

            bool shown = Wait.UntilTrue(
                () => list.FindFirstDescendant(condition => condition.ByClassName("MailRow")) is not null
                    || window.FindFirstDescendant(condition => condition.ByAutomationId(ShellIds.ListEmpty)) is not null,
                Timeout);
            double rowsAt = Elapsed(start);
            Assert.True(shown, "The list did not show its first page.");

            DateTime launched = process.StartTime;
            Close(process, handle);
            (double first, double started) = LogMarks(profileDirectory, launched);
            return new ColdStart(windowAt, foldersAt, interactiveAt, readingAt, rowsAt, first, started);
        }
        finally
        {
            Close(process, 0);
        }
    }

    /// <summary>
    /// 本次啟動寫下第一行日誌與「已啟動」那一行的時間（從程序啟動起算的毫秒）；讀不到時為 -1。
    /// 日誌的時間戳記只到毫秒，足以分辨啟動的各個階段。
    /// </summary>
    private static (double FirstLine, double Started) LogMarks(string profileDirectory, DateTime launched)
    {
        string logs = Path.Combine(profileDirectory, "logs");
        if (!Directory.Exists(logs))
        {
            return (-1, -1);
        }

        double first = -1;
        double started = -1;
        foreach (string file in Directory.GetFiles(logs, "*.log").Order(StringComparer.Ordinal))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                if (!TryReadTimestamp(line, out DateTime stamp) || stamp < launched)
                {
                    continue;
                }

                double elapsed = (stamp - launched).TotalMilliseconds;
                if (first < 0)
                {
                    first = elapsed;
                }

                if (line.Contains("MailDesk.Startup", StringComparison.Ordinal) && line.Contains(" started; profile ", StringComparison.Ordinal))
                {
                    started = elapsed;
                }
            }
        }

        return (first, started);
    }

    /// <summary>日誌每一行以 <c>yyyy-MM-dd HH:mm:ss.fff zzz</c> 開頭。</summary>
    private static bool TryReadTimestamp(string line, out DateTime stamp)
    {
        stamp = default;
        int end = line.IndexOf(" [", StringComparison.Ordinal);
        if (end <= 0)
        {
            return false;
        }

        if (!DateTimeOffset.TryParse(line[..end], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out DateTimeOffset parsed))
        {
            return false;
        }

        stamp = parsed.LocalDateTime;
        return true;
    }

    private static AutomationElement Find(Window window, string automationId) =>
        Wait.Until(() => window.FindFirstDescendant(condition => condition.ByAutomationId(automationId)), Timeout)
        ?? throw new TimeoutException($"'{automationId}' did not appear within {Timeout.TotalSeconds:0} s.");

    private static double Elapsed(long start) => Stopwatch.GetElapsedTime(start).TotalMilliseconds;

    private static void Close(Process process, nint window)
    {
        if (!process.HasExited && window != 0)
        {
            NativeMethods.PostMessage(window, NativeMethods.WmSysCommand, NativeMethods.ScClose, 0);
        }

        if (!process.WaitForExit(CloseTimeout))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(CloseTimeout);
        }
    }
}
