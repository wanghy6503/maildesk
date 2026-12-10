using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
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
public sealed partial class CalendarStallMeasurements(ITestOutputHelper output)
{
    private const double BudgetMilliseconds = 100;

    /// <summary>檢視互換的順序：繞一圈時每一種檢視都切換到其他每一種各一次。</summary>
    private static readonly CalendarViewMode[] ModeCycle =
    [
        CalendarViewMode.Week, CalendarViewMode.Day, CalendarViewMode.Month, CalendarViewMode.Agenda,
        CalendarViewMode.Week, CalendarViewMode.Month, CalendarViewMode.Day, CalendarViewMode.Agenda,
        CalendarViewMode.Month, CalendarViewMode.Week, CalendarViewMode.Agenda, CalendarViewMode.Day,
    ];

    /// <summary>合成資料中沒有任何事件的一週。</summary>
    private static readonly DateOnly EmptyWeek = new(2027, 3, 1);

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
            await using (CalendarScreen screen = await CalendarScreen.OpenAsync(WeekData()))
            {
                results.Add(await MeasureAsync("week-500 switch", screen, async step =>
                {
                    NextOrPrevious(screen.Calendar, step);
                    await screen.SettleAsync();
                }, 1, 16));

                var scroll = (ScrollViewer)screen.View.FindName("TimeScroll");
                results.Add(await MeasureAsync("week-500 scroll", screen, async step =>
                {
                    scroll.ScrollToVerticalOffset(step * 48 % (24 * 48));
                    await Rendered();
                }, 1, 48));

                // 日、週、月、議程互換（月包含三週各 500 個事件）；先繞一圈暖機，每一種互換都量一次
                results.Add(await MeasureAsync("week-500 modes", screen, async step =>
                {
                    screen.Calendar.Mode = ModeCycle[step % ModeCycle.Length];
                    await screen.SettleAsync();
                }, ModeCycle.Length, ModeCycle.Length));
            }

            await using (CalendarScreen screen = await CalendarScreen.OpenAsync(MonthData()))
            {
                screen.Calendar.Mode = CalendarViewMode.Month;
                await screen.SettleAsync();
                results.Add(await MeasureAsync("month-2000 switch", screen, async step =>
                {
                    NextOrPrevious(screen.Calendar, step);
                    await screen.SettleAsync();
                }, 1, 12));

                screen.Calendar.Mode = CalendarViewMode.Agenda;
                screen.Calendar.GoToDate(new DateOnly(2026, 12, 1));
                await screen.SettleAsync();
                ScrollViewer agenda = AuditHost.Descendants((DependencyObject)screen.View.FindName("Agenda")).OfType<ScrollViewer>().First();
                results.Add(await MeasureAsync("agenda-2000 scroll", screen, async step =>
                {
                    agenda.PageDown();
                    await Rendered();
                }, 1, 60));
            }

            after = await BaselineAsync();
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"baseline after the scenarios: {after:0} ms"));
        });

        await WriteAsync("calendar-stalls.json", new { budgetMilliseconds = BudgetMilliseconds, processors = Environment.ProcessorCount, baselineMilliseconds = Math.Round(baseline, 1), baselineAfterMilliseconds = Math.Round(after, 1), results });
    }

    /// <summary>
    /// 切換期間停頓的組成。每一步拆成：觸發（介面執行緒上開始查詢的部分）、套用（換上結果並通知繫結；舊元素的拆除在這裡）、
    /// 版面配置（新元素的建立、範本、繫結、量測與排列）與其餘的工作（繪製的準備與載入事件），並數出新建立與移除的事件按鈕。
    /// 另外以「滿的一週換到空的一週」（只有拆除）、「空的換到滿的」（只有建立）與「相同的資料重新查詢」把拆除與建立分開。
    /// </summary>
    [Fact(Explicit = true)]
    public async Task Switching_stalls_are_broken_down_by_phase()
    {
        List<object> results = [];
        double baseline = 0;
        double baselineMegacycles = 0;
        await RegionApp.InvokeAsync(async _ =>
        {
            await BaselineAsync();
            double cycles = Megacycles();
            baseline = await BaselineAsync();
            baselineMegacycles = Megacycles() - cycles;
            await using (CalendarScreen screen = await CalendarScreen.OpenAsync(WeekData()))
            {
                DateOnly full = screen.Calendar.DisplayedPeriod.Start;
                results.Add(await BreakdownAsync("week-500 next/previous", screen, step =>
                {
                    NextOrPrevious(screen.Calendar, step);
                    return Task.CompletedTask;
                }, 1, 8));
                results.Add(await BreakdownAsync("week-500 to and from an empty week", screen, step =>
                {
                    screen.Calendar.GoToDate(step % 2 == 0 ? EmptyWeek : full);
                    return Task.CompletedTask;
                }, 2, 8));
                results.Add(await BreakdownAsync("week-500 same data queried again", screen, async step =>
                {
                    screen.Fakes.Query.RaiseChanged();
                    await Dispatcher.Yield(DispatcherPriority.Background);
                }, 1, 6));
                results.Add(await BreakdownAsync("week-500 modes", screen, step =>
                {
                    screen.Calendar.Mode = ModeCycle[step % ModeCycle.Length];
                    return Task.CompletedTask;
                }, ModeCycle.Length, ModeCycle.Length));
            }

            await using (CalendarScreen screen = await CalendarScreen.OpenAsync(MonthData()))
            {
                screen.Calendar.Mode = CalendarViewMode.Month;
                await screen.SettleAsync();
                results.Add(await BreakdownAsync("month-2000 next/previous", screen, step =>
                {
                    NextOrPrevious(screen.Calendar, step);
                    return Task.CompletedTask;
                }, 1, 8));
            }
        });

        await WriteAsync("calendar-stall-phases.json", new { processors = Environment.ProcessorCount, baselineMilliseconds = Math.Round(baseline, 1), baselineMegacycles = Math.Round(baselineMegacycles, 1), results });
    }

    /// <summary>每週 500 個事件，連續 4 週（12 月 20 日、27 日、1 月 3 日與 12 月 13 日起的週）。</summary>
    private static List<CalendarOccurrence> WeekData() =>
    [
        .. CalendarScreen.Synthetic(new DateOnly(2026, 12, 20), 7, 500),
        .. Shift(CalendarScreen.Synthetic(new DateOnly(2026, 12, 27), 7, 500), 1_000),
        .. Shift(CalendarScreen.Synthetic(new DateOnly(2027, 1, 3), 7, 500), 2_000),
        .. Shift(CalendarScreen.Synthetic(new DateOnly(2026, 12, 13), 7, 500), 3_000),
    ];

    /// <summary>每月 2,000 個事件，連續 3 個月（月的格線各自的日子）。</summary>
    private static List<CalendarOccurrence> MonthData() =>
    [
        .. CalendarScreen.Synthetic(new DateOnly(2026, 11, 29), 35, 2000),
        .. Shift(CalendarScreen.Synthetic(new DateOnly(2027, 1, 3), 35, 2000), 10_000),
        .. Shift(CalendarScreen.Synthetic(new DateOnly(2026, 11, 1), 28, 2000), 20_000),
    ];

    /// <summary>下一段、下一段、上一段、上一段，如此循環。</summary>
    private static void NextOrPrevious(CalendarViewModel calendar, int step)
    {
        if (step % 4 < 2)
        {
            calendar.GoNext();
        }
        else
        {
            calendar.GoPrevious();
        }
    }

    private async Task<object> BreakdownAsync(string scenario, CalendarScreen screen, Func<int, Task> change, int warmup, int steps)
    {
        var hooks = new LongestOperation();
        for (int index = 0; index < warmup; index++)
        {
            await change(index);
            await screen.SettleAsync();
        }

        HashSet<Button> before = EventButtons(screen);
        List<object> rows = [];
        List<double> stalls = [];
        for (int index = warmup; index < warmup + steps; index++)
        {
            double cycles = Megacycles();
            long begin = Stopwatch.GetTimestamp();
            Task changing = change(index);
            double start = Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
            double apply = await hooks.LongestWhileAsync(async () =>
            {
                await changing;
                await screen.Calendar.CurrentLoad;
            });
            begin = Stopwatch.GetTimestamp();
            screen.Window.UpdateLayout();
            double layout = Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
            double other = await hooks.LongestWhileAsync(screen.SettleAsync);
            cycles = Megacycles() - cycles;
            HashSet<Button> after = EventButtons(screen);
            rows.Add(new
            {
                start = Math.Round(start, 1),
                apply = Math.Round(apply, 1),
                layout = Math.Round(layout, 1),
                other = Math.Round(other, 1),
                megacycles = Math.Round(cycles, 1),
                created = after.Count(button => !before.Contains(button)),
                removed = before.Count(button => !after.Contains(button)),
                buttons = after.Count,
            });
            stalls.Add(Math.Max(Math.Max(start, apply), Math.Max(layout, other)));
            before = after;
        }

        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{scenario}: longest phase per step {string.Join(", ", stalls.Select(stall => stall.ToString("0", CultureInfo.InvariantCulture)))} ms"));
        return new { scenario, steps = rows };
    }

    /// <summary>檢視中所有事件的按鈕（包括收起來備用的）。</summary>
    private static HashSet<Button> EventButtons(CalendarScreen screen) =>
        [.. AuditHost.Descendants(screen.View).OfType<Button>().Where(button => AutomationProperties.GetAutomationId(button) == "MailDesk.Calendar.Event")];

    /// <summary>
    /// 執行一個情境的每一步，記錄每一步中介面執行緒上最長的一個工作（Dispatcher 的工作，包括版面配置與繪製的準備）。
    /// 前 <paramref name="warmup"/> 步暖機（範本、繫結與 JIT），不計入。
    /// </summary>
    private async Task<object> MeasureAsync(string scenario, CalendarScreen screen, Func<int, Task> step, int warmup, int steps)
    {
        var hooks = new LongestOperation();
        for (int index = 0; index < warmup; index++)
        {
            await step(index);
        }

        List<double> stalls = [];
        for (int index = warmup; index < warmup + steps; index++)
        {
            stalls.Add(await hooks.LongestWhileAsync(() => step(index)));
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

    /// <summary>
    /// 介面執行緒到目前為止用掉的處理器週期（百萬）：不受其他行程搶走處理器的影響，電腦忙碌時用來比較改善前後的工作量
    /// （同一台電腦上與校準的週期數對照）。
    /// </summary>
    private static double Megacycles() => QueryThreadCycleTime(GetCurrentThread(), out ulong cycles) ? cycles / 1e6 : double.NaN;

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryThreadCycleTime(nint thread, out ulong cycles);

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentThread();

    private static async Task Rendered()
    {
        await Dispatcher.Yield(DispatcherPriority.Render);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private async Task WriteAsync(string name, object value)
    {
        string json = JsonSerializer.Serialize(value, Indented);
        output.WriteLine(json);
        string directory = Path.Combine(RepositoryRoot, "artifacts", "perf");
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, name), json, TestContext.Current.CancellationToken);
    }

    private static IEnumerable<CalendarOccurrence> Shift(IEnumerable<CalendarOccurrence> items, long offset) =>
        items.Select(item => item with { Resource = new CalendarResourceId(item.Resource.Value + offset), Uid = item.Uid + "-" + offset.ToString(CultureInfo.InvariantCulture) });

    private static string RepositoryRoot =>
        typeof(CalendarStallMeasurements).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(attribute => attribute.Key == "RepositoryRoot").Value!;

    /// <summary>
    /// 以 Dispatcher 的掛勾記錄一段等待期間介面執行緒上最長的一個工作。等待結束之後的程式碼所在的工作那時還沒結束，不計入。
    /// </summary>
    private sealed class LongestOperation
    {
        private readonly Dictionary<DispatcherOperation, long> _started = [];
        private double _longest;

        public async Task<double> LongestWhileAsync(Func<Task> wait)
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            _longest = 0;
            _started.Clear();
            dispatcher.Hooks.OperationStarted += OnStarted;
            dispatcher.Hooks.OperationCompleted += OnCompleted;
            try
            {
                await wait();
            }
            finally
            {
                dispatcher.Hooks.OperationStarted -= OnStarted;
                dispatcher.Hooks.OperationCompleted -= OnCompleted;
            }

            return _longest;
        }

        private void OnStarted(object? sender, DispatcherHookEventArgs e) => _started[e.Operation] = Stopwatch.GetTimestamp();

        private void OnCompleted(object? sender, DispatcherHookEventArgs e)
        {
            if (_started.Remove(e.Operation, out long begin))
            {
                _longest = Math.Max(_longest, Stopwatch.GetElapsedTime(begin).TotalMilliseconds);
            }
        }
    }
}
