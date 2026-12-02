using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Patterns;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests;

/// <summary>
/// 連續捲動整個範例清單的量測。不設門檻，數值寫進 artifacts 供之後比較。
/// 每一步都是一次 UI Automation 的捲動要求，呼叫回來時應用程式已經處理完那一步，
/// 因此最長的一步就是從外部看得到的最長停頓。
/// </summary>
public sealed class ShellScrollPerformanceTests
{
    private const int MaxSteps = 2000;

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    [Fact]
    public void Scrolling_the_sample_list_to_the_end_is_measured_and_recorded()
    {
        var options = new AppLaunchOptions
        {
            Theme = AppTheme.Light,
            ExtraArguments = ["--sample-data"],
            PrepareProfile = ProfileSettings.InChinese().Window(20, 20, 1440, 900).Prepare,
        };

        using AppSession session = AppSession.Launch(options);
        var shell = new Shell(session);
        try
        {
            AutomationElement rows = session.FindElement(ShellIds.ListRows);
            Assert.NotEmpty(shell.Rows());
            IScrollPattern scroll = rows.Patterns.Scroll.Pattern;

            // 可見範圍佔內容的比例：清單載入更多之後內容變長，這個比例跟著變小
            double viewSizeAtStart = scroll.VerticalViewSize.Value;

            var total = Stopwatch.StartNew();
            var step = new Stopwatch();
            double longestStep = 0;
            int steps = 0;
            // 每一步都是滾輪一格的距離，接近使用者連續捲動的樣子
            while (steps < MaxSteps)
            {
                step.Restart();
                scroll.Scroll(ScrollAmount.NoAmount, ScrollAmount.SmallIncrement);
                bool atEnd = scroll.VerticalScrollPercent.Value >= 100;
                step.Stop();
                longestStep = Math.Max(longestStep, step.Elapsed.TotalMilliseconds);
                steps++;
                if (atEnd)
                {
                    break;
                }
            }

            total.Stop();

            double viewSizeAtEnd = scroll.VerticalViewSize.Value;
            var measurement = new
            {
                viewSizeAtStart = Math.Round(viewSizeAtStart, 4),
                viewSizeAtEnd = Math.Round(viewSizeAtEnd, 4),
                steps,
                totalMilliseconds = Math.Round(total.Elapsed.TotalMilliseconds, 1),
                longestStepMilliseconds = Math.Round(longestStep, 1),
                averageStepMilliseconds = steps == 0 ? 0 : Math.Round(total.Elapsed.TotalMilliseconds / steps, 1),
                finalScrollPercent = Math.Round(scroll.VerticalScrollPercent.Value, 1),
                reachedEnd = scroll.VerticalScrollPercent.Value >= 100,
            };

            string path = Path.Combine(BuildOutput.ArtifactsPath, "e2e", "perf", "list-scroll.json");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(measurement, Indented));
            TestContext.Current.TestOutputHelper?.WriteLine(
                string.Create(CultureInfo.InvariantCulture, $"{steps} steps, total {total.Elapsed.TotalMilliseconds:0.0} ms, longest step {longestStep:0.0} ms"));

            // 清單必須真的捲到底，而且途中載入了後續的頁面，否則量到的只是第一頁
            Assert.True(measurement.reachedEnd, "The list did not reach the end within the step limit.");
            Assert.True(
                viewSizeAtEnd < viewSizeAtStart * 0.6,
                $"The list did not grow while scrolling (view size {viewSizeAtStart:0.000} to {viewSizeAtEnd:0.000}).");

            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("scroll-performance");
            throw;
        }
    }

}
