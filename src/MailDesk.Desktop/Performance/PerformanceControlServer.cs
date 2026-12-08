using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Windows.Threading;
using MailDesk.Core.Scheduling;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Performance;

/// <summary>
/// 量測工具用的控制通道：只在環境變數指定管道名稱時建立，一次服務一個連線，每行一個命令、每行一個回覆。
/// 回覆只有數量與毫秒數，沒有任何郵件內容、位址或路徑。支援的命令：
/// <list type="bullet">
///   <item><c>activity &lt;標籤&gt;</c>：設定停頓記錄要附上的標籤。</item>
///   <item><c>resume</c>：走系統從睡眠恢復時的同一條路（重設退避、捨棄連線、重新評估本機排程），
///   讓量測不必真的讓電腦睡眠。</item>
///   <item><c>stats</c>：強制回收後的受管理堆積、各世代的回收次數、變更集的訂閱數、視窗數與停頓的統計。</item>
///   <item><c>timing open</c>、<c>timing search</c>、<c>timing view</c>：行程內量到的開信、搜尋與檢視切換次數及最後一次的毫秒數（見 <see cref="InteractionTimings"/>）；
///   外殼的工作區、閱讀區與清單不在容器中時回傳錯誤。</item>
///   <item><c>startup</c>：啟動時介面第一次能處理輸入與清單第一頁繪製完成的時間（從程序啟動起算的毫秒）。</item>
/// </list>
/// </summary>
internal sealed class PerformanceControlServer(
    PerformanceSettings settings,
    UiStallMonitor monitor,
    ILogger<PerformanceControlServer> logger,
    IMailSyncService? sync = null,
    ILocalScheduler? scheduler = null,
    IChangeSetFeed? changes = null,
    Func<Dispatcher, InteractionTimings?>? createTimings = null) : IHostedService, IDisposable
{
    private static readonly TimeSpan DispatcherTimeout = TimeSpan.FromSeconds(5);

    private readonly CancellationTokenSource _stopping = new();
    private Task? _loop;
    private InteractionTimings? _timings;
    private bool _timingsPending;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (settings.ControlPipeName is not { } name)
        {
            return Task.CompletedTask;
        }

        Dispatcher dispatcher = System.Windows.Application.Current?.Dispatcher
            ?? throw new InvalidOperationException("The measurement control channel needs the application's dispatcher, which does not exist yet.");
        // 行程內計時要訂閱外殼的工作區、閱讀區與清單。主機服務啟動時外殼還沒建立，介面執行緒的同步內容也還沒裝上：
        // 這時取用它們會提早建立整組外殼物件，讓它們擷取到錯誤的同步內容。所以排到訊息迴圈開始之後才建立；
        // 同一優先序依排入的順序執行，因此早於外殼第一次載入清單的接續動作，啟動的時間點不會漏掉
        if (createTimings is not null)
        {
            _timingsPending = true;
            dispatcher.BeginInvoke(DispatcherPriority.Normal, () => Volatile.Write(ref _timings, createTimings(dispatcher)));
        }

        PerformanceLog.ControlStarted(logger);
        _loop = Task.Run(() => ListenAsync(name, dispatcher, _stopping.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_loop is null)
        {
            return;
        }

        await _stopping.CancelAsync();
        await _loop.WaitAsync(cancellationToken);
    }

    public void Dispose()
    {
        _timings?.Dispose();
        _stopping.Dispose();
    }

    private async Task ListenAsync(string name, Dispatcher dispatcher, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await pipe.WaitForConnectionAsync(cancellationToken);
                await ServeAsync(pipe, dispatcher, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                PerformanceLog.ControlFailed(logger, exception);
                return;
            }
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, Dispatcher dispatcher, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(pipe, leaveOpen: true);
        using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
        while (!cancellationToken.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                return;
            }

            await writer.WriteLineAsync(await ExecuteAsync(line.Trim(), dispatcher, cancellationToken));
        }
    }

    private async Task<string> ExecuteAsync(string line, Dispatcher dispatcher, CancellationToken cancellationToken)
    {
        int space = line.IndexOf(' ', StringComparison.Ordinal);
        string command = space < 0 ? line : line[..space];
        string argument = space < 0 ? string.Empty : line[(space + 1)..];
        switch (command)
        {
            case "activity":
                return "ok " + UiActivity.Set(argument);

            case "resume":
                // 系統從睡眠恢復時走的就是這兩條；在介面執行緒上呼叫，與事件處理常式相同
                await dispatcher.InvokeAsync(
                    () =>
                    {
                        sync?.SystemResumed();
                        scheduler?.Reevaluate();
                    },
                    DispatcherPriority.Normal,
                    cancellationToken);
                return "ok";

            case "stats":
                return await StatsAsync(dispatcher, cancellationToken);

            // 計時在訊息迴圈開始之後才建立，在那之前回覆「還沒有任何一次」，量測工具照常等待
            case "timing":
                return Volatile.Read(ref _timings)?.Report(argument) ?? (_timingsPending ? "ok count=0 lastMs=-1" : "error timings unavailable");

            case "startup":
                return Volatile.Read(ref _timings)?.StartupReport() ?? (_timingsPending ? "ok inputReadyMs=-1 firstPageMs=-1" : "error timings unavailable");

            default:
                return "error unknown command";
        }
    }

    private async Task<string> StatsAsync(Dispatcher dispatcher, CancellationToken cancellationToken)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long managed = GC.GetTotalMemory(forceFullCollection: false);
        int windows = await WindowCountAsync(dispatcher, cancellationToken);
        int subscriptions = changes is StorageWriter writer ? writer.SubscriptionCount : -1;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"ok managedBytes={managed} gen0={GC.CollectionCount(0)} gen1={GC.CollectionCount(1)} gen2={GC.CollectionCount(2)} "
            + $"changeSetSubscriptions={subscriptions} windows={windows} stalls={monitor.Stalls} longestStallMs={monitor.LongestMilliseconds}");
    }

    /// <summary>視窗數只能在介面執行緒上讀；介面執行緒正被佔住時回傳 -1，量測據此記為未知而不是卡住。</summary>
    private static async Task<int> WindowCountAsync(Dispatcher dispatcher, CancellationToken cancellationToken)
    {
        try
        {
            return await dispatcher
                .InvokeAsync(static () => System.Windows.Application.Current?.Windows.Count ?? 0, DispatcherPriority.Normal, cancellationToken)
                .Task.WaitAsync(DispatcherTimeout, cancellationToken);
        }
        catch (TimeoutException)
        {
            return -1;
        }
    }
}
