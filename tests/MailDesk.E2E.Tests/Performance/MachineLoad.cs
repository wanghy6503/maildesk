using System.Diagnostics;

namespace MailDesk.E2E.Tests.Performance;

/// <summary>
/// 量測期間整台機器的負載。數字會受同時進行的建置與測試影響，所以每份結果都附上這段期間的處理器使用率
/// 與當時正在執行的建置相關行程數，之後比較時才知道條件。
/// </summary>
internal sealed class MachineLoad
{
    private static readonly string[] BuildProcessNames = ["dotnet", "MSBuild", "VBCSCompiler", "node", "msedgewebview2", "docker"];

    private readonly Stopwatch _elapsed = Stopwatch.StartNew();
    private readonly long _idle;
    private readonly long _kernel;
    private readonly long _user;
    private int _otherBuildProcesses;

    private MachineLoad(long idle, long kernel, long user)
    {
        _idle = idle;
        _kernel = kernel;
        _user = user;
        _otherBuildProcesses = CountBuildProcesses();
    }

    public static MachineLoad Start()
    {
        PerfNative.GetSystemTimes(out long idle, out long kernel, out long user);
        return new MachineLoad(idle, kernel, user);
    }

    /// <summary>再取一次正在執行的建置相關行程數，取期間的最大值。</summary>
    public void Observe() => _otherBuildProcesses = Math.Max(_otherBuildProcesses, CountBuildProcesses());

    /// <summary>從開始到現在的平均處理器使用率（整台機器的百分比）與期間看到的建置相關行程數。</summary>
    public object ToRecord()
    {
        PerfNative.GetSystemTimes(out long idle, out long kernel, out long user);
        // kernel 的時間已經包含閒置時間，所以總時間是 kernel + user，忙碌時間是總時間減去閒置
        double total = (kernel - _kernel) + (user - _user);
        double busy = total - (idle - _idle);
        return new
        {
            seconds = Math.Round(_elapsed.Elapsed.TotalSeconds, 1),
            machineProcessorPercent = total <= 0 ? 0 : Math.Round(busy / total * 100, 1),
            processors = Environment.ProcessorCount,
            buildRelatedProcesses = _otherBuildProcesses,
        };
    }

    private static int CountBuildProcesses()
    {
        int count = 0;
        foreach (string name in BuildProcessNames)
        {
            Process[] processes = Process.GetProcessesByName(name);
            count += processes.Length;
            foreach (Process process in processes)
            {
                process.Dispose();
            }
        }

        return count;
    }
}
