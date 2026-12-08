using System.Diagnostics;
using System.Windows.Threading;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Performance;

/// <summary>
/// 介面執行緒的停頓監測。背景執行緒定期把一件空工作排進介面佇列，量它從排入到執行之間的延遲：
/// 介面執行緒正忙於別的工作時這段延遲就是使用者看得到的停頓。超過門檻的記一筆日誌（毫秒數與當時的標籤）。
/// 工作以與使用者輸入相同的優先序排入：延遲多久，使用者這時按下去就要等多久。比它低的優先序在連續捲動
/// 這類持續繪製的情況下會被排到後面，量到的是飢餓而不是停頓。
/// 預設關閉；關閉時連執行緒都不建立。
/// </summary>
internal sealed class UiStallMonitor(PerformanceSettings settings, ILogger<UiStallMonitor> logger) : IHostedService, IDisposable
{
    private readonly CancellationTokenSource _stopping = new();
    private Task? _loop;
    private long _samples;
    private long _stalls;
    private long _longestMilliseconds;

    /// <summary>至今量到的停頓次數。</summary>
    public long Stalls => Interlocked.Read(ref _stalls);

    /// <summary>至今最長的一次停頓（毫秒）。</summary>
    public long LongestMilliseconds => Interlocked.Read(ref _longestMilliseconds);

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (settings.StallThresholdMilliseconds is not { } threshold)
        {
            return Task.CompletedTask;
        }

        Dispatcher dispatcher = System.Windows.Application.Current?.Dispatcher
            ?? throw new InvalidOperationException("UI stall monitoring needs the application's dispatcher, which does not exist yet.");
        PerformanceLog.StallMonitoringStarted(logger, threshold, (int)PerformanceSettings.SampleInterval.TotalMilliseconds);
        _loop = Task.Factory.StartNew(
            () => SampleAsync(dispatcher, threshold, _stopping.Token),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default).Unwrap();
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
        long samples = Interlocked.Read(ref _samples);
        long stalls = Stalls;
        long longest = LongestMilliseconds;
        PerformanceLog.StallMonitoringStopped(logger, samples, stalls, longest);
    }

    public void Dispose() => _stopping.Dispose();

    private async Task SampleAsync(Dispatcher dispatcher, int thresholdMilliseconds, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(PerformanceSettings.SampleInterval, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (dispatcher.HasShutdownStarted)
            {
                return;
            }

            long start = Stopwatch.GetTimestamp();
            try
            {
                // 空的委派：排入與取出之外不佔用介面執行緒，量到的延遲就是等待的時間
                await dispatcher.InvokeAsync(static () => { }, DispatcherPriority.Input, cancellationToken);
            }
            catch (Exception exception) when (exception is OperationCanceledException or TaskCanceledException)
            {
                return;
            }

            long elapsed = (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Interlocked.Increment(ref _samples);
            if (elapsed < thresholdMilliseconds)
            {
                continue;
            }

            Interlocked.Increment(ref _stalls);
            if (elapsed > Interlocked.Read(ref _longestMilliseconds))
            {
                Interlocked.Exchange(ref _longestMilliseconds, elapsed);
            }

            PerformanceLog.Stall(logger, elapsed, UiActivity.Current);
        }
    }
}
