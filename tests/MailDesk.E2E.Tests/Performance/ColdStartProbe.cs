using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests.Performance;

/// <summary>一次冷啟動的各個時間點（毫秒）。</summary>
/// <param name="Window">主視窗出現（從 <see cref="Process.Start(ProcessStartInfo)"/> 之前起算）。</param>
/// <param name="Interactive">
/// 可以操作：主視窗顯示之後介面執行緒第一次能處理輸入，比輸入優先的工作（版面配置、繪製、資料繫結）都做完了。
/// 由應用程式在行程內記下（從程序啟動起算），經量測控制通道讀回。
/// </param>
/// <param name="FirstRows">清單的第一頁載入並繪製完成（從程序啟動起算，行程內記下）。</param>
/// <param name="FirstLogLine">
/// 應用程式寫下第一行日誌：在這之前是執行階段載入、參數解析、安裝掛鉤的處理、前置檢查、單一執行個體與日誌的建立。
/// </param>
/// <param name="ShellStarted">啟動完成的那一行日誌，緊接著就是顯示主視窗。</param>
internal sealed record ColdStart(double Window, double Interactive, double FirstRows, double FirstLogLine, double ShellStarted);

/// <summary>
/// 量測一次冷啟動：直接啟動指定的執行檔（也可以是自足式發行的輸出），主視窗以視窗控制代碼判斷，
/// 之後的時間點由應用程式在行程內記下、經量測控制通道讀回，量完就關閉。
/// 不從外面查詢輔助技術的樹：第一次深入查詢會讓應用程式在介面執行緒上建立整棵樹（含瀏覽器元件），
/// 量到的是查詢的成本而不是啟動。不送出任何作業系統層級的輸入，也不主動把視窗帶到前景。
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

        string pipe = PerfControl.NewPipeName();
        startInfo.Environment[PerfEnvironment.ControlVariable] = pipe;
        startInfo.Environment.Remove(PerfEnvironment.StallVariable);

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

            // 行程內記下的兩個時間點；只經控制通道查詢，不佔用應用程式的介面執行緒
            double interactive = -1;
            double rows = -1;
            using (PerfControl control = PerfControl.Connect(pipe, Timeout))
            {
                var polling = Stopwatch.StartNew();
                while ((interactive < 0 || rows < 0) && polling.Elapsed < Timeout)
                {
                    (interactive, rows) = Startup(control.Send("startup"));
                    Thread.Sleep(20);
                }
            }

            Assert.True(interactive >= 0, "The application did not report when it became interactive.");
            Assert.True(rows >= 0, "The application did not report when the list showed its first page.");

            DateTime launched = process.StartTime;
            Close(process, handle);
            (double first, double started) = LogMarks(profileDirectory, launched);
            return new ColdStart(windowAt, interactive, rows, first, started);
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

    /// <summary>控制通道 <c>startup</c> 的回覆：可以操作與清單第一頁的毫秒數，還沒到的是 -1。</summary>
    private static (double Interactive, double FirstRows) Startup(string reply)
    {
        Dictionary<string, double> values = reply
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2))
            .Where(pair => pair.Length == 2)
            .ToDictionary(pair => pair[0], pair => double.Parse(pair[1], System.Globalization.CultureInfo.InvariantCulture), StringComparer.Ordinal);
        return (values["inputReadyMs"], values["firstPageMs"]);
    }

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
