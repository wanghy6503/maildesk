using System.Globalization;
using FlaUI.Core.AutomationElements;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests.Performance;

/// <summary>
/// 已快取的開信：兩個帳號一萬封的資料集，依序選取五十個不同的討論串，量從選取到閱讀區顯示它。
/// 先開幾個暖身，之後每個討論串都只開一次，所以不會命中剛才開過的內容。只在明確要求時執行。
/// </summary>
/// <remarks>
/// 時間在應用程式行程內量（選取改變到閱讀區顯示選取的討論串、並做完這一輪的版面配置與繪製），經量測控制通道讀回。
/// 從外面反覆查詢輔助技術的樹來判斷「顯示了沒有」不可行：那些查詢由介面執行緒回答，在一萬封的清單與閱讀頁上
/// 每次要數百毫秒，量到的主要是查詢自己，查詢還會造成要量的停頓。
/// 閱讀頁內郵件框架的載入時間由瀏覽器層的量測（已快取的開信時間）涵蓋。
/// </remarks>
[Collection(PerfSerial.Name)]
public sealed class OpenMailMeasurements
{
    private const int WarmUp = 5;
    private const int Measured = 50;
    private const string Evidence = "open-mail.jsonl";

    /// <summary>已快取開信的 p95 目標。</summary>
    private const double TargetP95Milliseconds = 300;

    /// <summary>兩次開信之間的間隔：讓閱讀頁把上一封畫完，接近使用者逐封閱讀的節奏。</summary>
    private static readonly TimeSpan Between = TimeSpan.FromMilliseconds(400);

    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(20);

    [Fact(Explicit = true)]
    public void Opening_cached_threads_from_the_list_is_measured()
    {
        MachineLoad load = MachineLoad.Start();
        using PerfLaunch app = PerfLaunch.Start();
        try
        {
            AutomationElement rows = app.Session.FindElement(ShellIds.ListRows, TimeSpan.FromSeconds(60));
            Assert.True(Wait.UntilTrue(() => PerfUi.FirstRowName(rows) is not null, TimeSpan.FromSeconds(60)), "The list did not show any rows.");

            // 啟動期間的背景工作先沉澱，啟動本身的停頓不算進開信
            Thread.Sleep(3000);
            app.Control.Activity("open-mail");
            List<double> samples = OpenDistinctThreads(app, rows, WarmUp + Measured, OpenTimeout, Between, out int timedOut);

            List<double> measured = [.. samples.Skip(WarmUp)];
            PerfSummary summary = PerfSummary.Of(measured);
            PerfReport.Append(Evidence, new
            {
                check = "cached thread open",
                environment = PerfReport.Environment(),
                load = load.ToRecord(),
                corpus = new { messages = PerfCorpus.MessageCount, accounts = PerfCorpus.AccountCount },
                warmUp = WarmUp,
                opens = measured.Count,
                timedOut,
                inProcessMilliseconds = summary,
                targetP95Milliseconds = TargetP95Milliseconds,
                stalls = PerfUi.Stalls(app.ReadLog()).Select(stall => new { milliseconds = stall.Milliseconds, activity = stall.Activity }),
                samples = measured.Select(value => Math.Round(value, 1)),
            });

            Assert.Equal(Measured, measured.Count);
            Assert.True(
                summary.P95 <= TargetP95Milliseconds,
                string.Create(CultureInfo.InvariantCulture, $"The p95 of opening a cached thread was {summary.P95:0.0} ms; the target is {TargetP95Milliseconds:0} ms."));
            Assert.Equal(0, app.Session.Close());
        }
        catch
        {
            app.Session.TryCaptureDiagnosticScreenshot("open-mail");
            throw;
        }
    }

    /// <summary>
    /// 依序叫用 <paramref name="count"/> 個不同的討論串，每一個等行程內的開信次數增加，回傳每一次的毫秒數；
    /// 逾時的不計入，次數放在 <paramref name="timedOut"/>。
    /// </summary>
    internal static List<double> OpenDistinctThreads(PerfLaunch app, AutomationElement rows, int count, TimeSpan timeout, TimeSpan between, out int timedOut)
    {
        var samples = new List<double>();
        var opened = new HashSet<string>(StringComparer.Ordinal);
        timedOut = 0;
        while (samples.Count < count)
        {
            foreach (AutomationElement row in PerfUi.Rows(rows))
            {
                if (samples.Count >= count)
                {
                    break;
                }

                string name = row.Properties.Name.ValueOrDefault ?? string.Empty;
                if (name.Length == 0 || !opened.Add(name))
                {
                    continue;
                }

                (int before, double _) = app.Control.Timing("open");

                // 叫用而不是選取：清單已有選取時，選取的模式會把列加入選取而形成多選
                row.Patterns.Invoke.Pattern.Invoke();
                if (app.Control.WaitForTiming("open", before, timeout) is { } elapsed)
                {
                    samples.Add(elapsed);
                }
                else
                {
                    timedOut++;
                }

                Thread.Sleep(between);
            }

            if (PerfUi.ScrollOnePage(rows))
            {
                break;
            }
        }

        return samples;
    }
}
