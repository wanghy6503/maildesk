using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MailDesk.Core.Calendar;
using MailDesk.Presentation.Calendar;
using MailDesk.WebView.Tests.Accessibility;
using MailDesk.WebView.Tests.WebRegion;

namespace MailDesk.WebView.Tests.Calendar;

/// <summary>
/// 行事曆檢視的介面停頓：一週 500 個事件與一個月 2,000 個事件時，切換期間與捲動的每一步中，介面執行緒上最長的一個工作的時間。
/// 以行程內承載的檢視與合成資料的假查詢服務量測（展開與查詢本身不在介面執行緒上）；以 Dispatcher 的掛勾計時每一個工作，
/// 不依賴計時器的解析度。結果寫入建置輸出的效能資料夾。只在明確要求時執行，不與端對端測試同時跑。
/// </summary>
public sealed class CalendarStallMeasurements(ITestOutputHelper output)
{
    private const double BudgetMilliseconds = 100;

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    [Fact(Explicit = true)]
    public async Task Switching_periods_and_scrolling_stay_within_the_stall_budget()
    {
        List<object> results = [];
        double baseline = 0;
        double after = 0;
        await RegionApp.InvokeAsync(async _ =>
        {
            // 第一次包含第一個視窗與文字排版的暖機，取第二次
            await BaselineAsync();
            baseline = await BaselineAsync();
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"baseline: 2,000 text blocks laid out in {baseline:0} ms"));
            // 每週 500 個事件，連續 6 週；每月 2,000 個事件，連續 3 個月
            var weeks = CalendarScreen.Synthetic(new DateOnly(2026, 12, 20), 7, 500)
                .Concat(Shift(CalendarScreen.Synthetic(new DateOnly(2026, 12, 27), 7, 500), 1_000))
                .Concat(Shift(CalendarScreen.Synthetic(new DateOnly(2027, 1, 3), 7, 500), 2_000))
                .Concat(Shift(CalendarScreen.Synthetic(new DateOnly(2026, 12, 13), 7, 500), 3_000))
                .ToList();
            await using (CalendarScreen screen = await CalendarScreen.OpenAsync(weeks))
            {
                results.Add(await MeasureAsync("week-500 switch", screen, async step =>
                {
                    if (step % 4 < 2)
                    {
                        screen.Calendar.GoNext();
                    }
                    else
                    {
                        screen.Calendar.GoPrevious();
                    }

                    await screen.SettleAsync();
                }, 16));

                var scroll = (ScrollViewer)screen.View.FindName("TimeScroll");
                results.Add(await MeasureAsync("week-500 scroll", screen, async step =>
                {
                    scroll.ScrollToVerticalOffset(step * 48 % (24 * 48));
                    await Rendered();
                }, 48));
            }

            var months = CalendarScreen.Synthetic(new DateOnly(2026, 11, 29), 35, 2000)
                .Concat(Shift(CalendarScreen.Synthetic(new DateOnly(2027, 1, 3), 35, 2000), 10_000))
                .Concat(Shift(CalendarScreen.Synthetic(new DateOnly(2026, 11, 1), 28, 2000), 20_000))
                .ToList();
            await using (CalendarScreen screen = await CalendarScreen.OpenAsync(months))
            {
                screen.Calendar.Mode = CalendarViewMode.Month;
                await screen.SettleAsync();
                results.Add(await MeasureAsync("month-2000 switch", screen, async step =>
                {
                    if (step % 4 < 2)
                    {
                        screen.Calendar.GoNext();
                    }
                    else
                    {
                        screen.Calendar.GoPrevious();
                    }

                    await screen.SettleAsync();
                }, 12));

                screen.Calendar.Mode = CalendarViewMode.Agenda;
                screen.Calendar.GoToDate(new DateOnly(2026, 12, 1));
                await screen.SettleAsync();
                ScrollViewer agenda = AuditHost.Descendants((DependencyObject)screen.View.FindName("Agenda")).OfType<ScrollViewer>().First();
                results.Add(await MeasureAsync("agenda-2000 scroll", screen, async step =>
                {
                    agenda.PageDown();
                    await Rendered();
                }, 60));
            }

            after = await BaselineAsync();
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"baseline after the scenarios: {after:0} ms"));
        });

        string json = JsonSerializer.Serialize(new { budgetMilliseconds = BudgetMilliseconds, processors = Environment.ProcessorCount, baselineMilliseconds = Math.Round(baseline, 1), baselineAfterMilliseconds = Math.Round(after, 1), results }, Indented);
        output.WriteLine(json);
        string directory = Path.Combine(RepositoryRoot, "artifacts", "perf");
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "calendar-stalls.json"), json, TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// 執行一個情境的每一步，記錄每一步中介面執行緒上最長的一個工作（Dispatcher 的工作，包括版面配置與繪製的準備）。
    /// </summary>
    private async Task<object> MeasureAsync(string scenario, CalendarScreen screen, Func<int, Task> step, int steps)
    {
        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        var timer = new Stopwatch();
        var started = new Dictionary<DispatcherOperation, long>();
        double longest = 0;
        void OnStarted(object? sender, DispatcherHookEventArgs e) => started[e.Operation] = Stopwatch.GetTimestamp();
        void OnCompleted(object? sender, DispatcherHookEventArgs e)
        {
            if (started.Remove(e.Operation, out long begin))
            {
                longest = Math.Max(longest, Stopwatch.GetElapsedTime(begin).TotalMilliseconds);
            }
        }

        // 第一步暖機（範本、繫結與 JIT），不計入
        await step(0);
        List<double> stalls = [];
        dispatcher.Hooks.OperationStarted += OnStarted;
        dispatcher.Hooks.OperationCompleted += OnCompleted;
        try
        {
            for (int index = 1; index <= steps; index++)
            {
                longest = 0;
                started.Clear();
                await step(index);
                stalls.Add(longest);
            }
        }
        finally
        {
            dispatcher.Hooks.OperationStarted -= OnStarted;
            dispatcher.Hooks.OperationCompleted -= OnCompleted;
        }

        stalls.Sort();
        double median = stalls[stalls.Count / 2];
        double p95 = stalls[Math.Min(stalls.Count - 1, (int)Math.Ceiling(stalls.Count * 0.95) - 1)];
        double max = stalls[^1];
        int events = screen.Calendar.Items.Count;
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{scenario}: events in view {events}, median {median:0.0} ms, p95 {p95:0.0} ms, max {max:0.0} ms"));
        return new { scenario, steps, eventsInView = events, medianMilliseconds = Math.Round(median, 1), p95Milliseconds = Math.Round(p95, 1), maxMilliseconds = Math.Round(max, 1) };
    }

    /// <summary>
    /// 校準：同一台電腦在量測當下排版 2,000 個簡單文字區塊的時間（閒置的開發機約數十毫秒）。電腦忙碌時這個值會放大，
    /// 情境的停頓要以它對照解讀。
    /// </summary>
    private static async Task<double> BaselineAsync()
    {
        var panel = new StackPanel();
        var window = new Window { Content = panel, Width = 400, Height = 800 };
        AuditHost host = AuditHost.ForWindowsOnly();
        await host.ShowAsync(window);
        var timer = Stopwatch.StartNew();
        for (int index = 0; index < 2000; index++)
        {
            panel.Children.Add(new TextBlock { Text = string.Create(CultureInfo.InvariantCulture, $"Event {index}") });
        }

        window.UpdateLayout();
        double elapsed = timer.Elapsed.TotalMilliseconds;
        await host.DisposeAsync();
        return elapsed;
    }

    private static async Task Rendered()
    {
        await Dispatcher.Yield(DispatcherPriority.Render);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private static IEnumerable<CalendarOccurrence> Shift(IEnumerable<CalendarOccurrence> items, long offset) =>
        items.Select(item => item with { Resource = new CalendarResourceId(item.Resource.Value + offset), Uid = item.Uid + "-" + offset.ToString(CultureInfo.InvariantCulture) });

    private static string RepositoryRoot =>
        typeof(CalendarStallMeasurements).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(attribute => attribute.Key == "RepositoryRoot").Value!;
}
