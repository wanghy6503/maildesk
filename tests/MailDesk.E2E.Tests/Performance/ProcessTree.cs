using System.Diagnostics;

namespace MailDesk.E2E.Tests.Performance;

/// <summary>
/// 一次對整個行程樹（MailDesk 與它的瀏覽器元件子程序）的取樣：記憶體、控制代碼、GDI 與 USER 物件、
/// 執行緒數與累計的處理器時間。只有數量，不碰行程的任何內容。
/// </summary>
internal sealed record ProcessTreeSample(
    int Processes,
    long PrivateBytes,
    long WorkingSetBytes,
    int Handles,
    int GdiObjects,
    int UserObjects,
    int Threads,
    TimeSpan ProcessorTime)
{
    public static ProcessTreeSample Of(int rootProcessId)
    {
        int processes = 0;
        long privateBytes = 0;
        long workingSet = 0;
        int handles = 0;
        int gdi = 0;
        int user = 0;
        int threads = 0;
        TimeSpan processorTime = TimeSpan.Zero;
        foreach (int id in new[] { rootProcessId }.Concat(PerfNative.Descendants(rootProcessId)))
        {
            try
            {
                using Process process = Process.GetProcessById(id);
                processes++;
                privateBytes += process.PrivateMemorySize64;
                workingSet += process.WorkingSet64;
                handles += process.HandleCount;
                threads += process.Threads.Count;
                processorTime += process.TotalProcessorTime;
                gdi += (int)PerfNative.GetGuiResources(process.Handle, PerfNative.GdiObjects);
                user += (int)PerfNative.GetGuiResources(process.Handle, PerfNative.UserObjects);
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // 子程序在列舉與讀取之間結束；少算一個行程不影響「是否持續增加」的判斷
            }
        }

        return new ProcessTreeSample(processes, privateBytes, workingSet, handles, gdi, user, threads, processorTime);
    }

    /// <summary>兩次取樣之間的處理器使用率（相對一顆核心的百分比）。</summary>
    public double ProcessorPercentSince(ProcessTreeSample earlier, TimeSpan elapsed)
    {
        ArgumentNullException.ThrowIfNull(earlier);
        return elapsed <= TimeSpan.Zero ? 0 : (ProcessorTime - earlier.ProcessorTime).TotalMilliseconds / elapsed.TotalMilliseconds * 100;
    }

    public object ToRecord() => new
    {
        processes = Processes,
        privateMegabytes = Math.Round(PrivateBytes / 1024d / 1024d, 1),
        workingSetMegabytes = Math.Round(WorkingSetBytes / 1024d / 1024d, 1),
        handles = Handles,
        gdiObjects = GdiObjects,
        userObjects = UserObjects,
        threads = Threads,
        processorSeconds = Math.Round(ProcessorTime.TotalSeconds, 1),
    };
}
