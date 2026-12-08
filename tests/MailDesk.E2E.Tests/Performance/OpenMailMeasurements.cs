using System.Globalization;
using FlaUI.Core.AutomationElements;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests.Performance;

/// <summary>
/// 已快取的開信：兩個帳號一萬封的資料集，依序選取五十個不同的討論串，量從選取到閱讀區顯示它。
/// 先開幾個暖身，之後每個討論串都只開一次，所以不會命中剛才開過的內容。只在明確要求時執行。
/// </summary>
/// <remarks>
/// 「閱讀區顯示它」以閱讀區標頭的主旨換成新的討論串為準：這是應用程式從清單的選取到閱讀模型載入、
/// 標頭繪製的完整路徑。郵件框架載入完成的時間由瀏覽器層的量測（已快取的開信時間）涵蓋，
/// 在這裡以「內容穩定」另外記一個上界，上界包含輪詢輔助技術樹本身的成本。
/// </remarks>
public sealed class OpenMailMeasurements
{
    private const int WarmUp = 5;
    private const int Measured = 50;
    private const string Evidence = "open-mail.jsonl";

    /// <summary>已快取開信的 p95 目標。</summary>
    private const double TargetP95Milliseconds = 300;

    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(20);

    [Fact(Explicit = true)]
    public void Opening_cached_threads_from_the_list_is_measured()
    {
        MachineLoad load = MachineLoad.Start();
        using PerfLaunch app = PerfLaunch.Start();
        try
        {
            app.Control.Activity("open-mail");
            AutomationElement rows = app.Session.FindElement(ShellIds.ListRows, TimeSpan.FromSeconds(60));
            Assert.True(Wait.UntilTrue(() => PerfUi.FirstRowName(rows) is not null, TimeSpan.FromSeconds(60)), "The list did not show any rows.");

            var header = new List<double>();
            var settled = new List<double>();
            var opened = new HashSet<string>(StringComparer.Ordinal);
            string? previous = null;
            int skipped = 0;
            while (header.Count < WarmUp + Measured)
            {
                AutomationElement[] visible = PerfUi.Rows(rows);
                foreach (AutomationElement row in visible)
                {
                    if (header.Count >= WarmUp + Measured)
                    {
                        break;
                    }

                    string name = row.Properties.Name.ValueOrDefault ?? string.Empty;
                    if (name.Length == 0 || !opened.Add(name))
                    {
                        continue;
                    }

                    // 叫用而不是選取：清單已有選取時，選取的模式會把列加入選取而形成多選
                    row.Patterns.Invoke.Pattern.Invoke();
                    string? before = previous;
                    double? shown = PerfUi.Measure(
                        () => PerfUi.ReadingSubject(app.Session) is { Length: > 0 } subject && subject != before,
                        OpenTimeout);
                    if (shown is null)
                    {
                        // 新的討論串與上一個同名時無法由主旨分辨，這一次不計入
                        skipped++;
                        continue;
                    }

                    double stable = SettleMilliseconds(app.Session, shown.Value);
                    previous = PerfUi.ReadingSubject(app.Session);
                    if (header.Count >= WarmUp)
                    {
                        header.Add(shown.Value);
                        settled.Add(stable);
                    }
                    else
                    {
                        header.Add(shown.Value);
                    }

                    load.Observe();
                }

                if (PerfUi.ScrollOnePage(rows))
                {
                    break;
                }
            }

            List<double> measured = [.. header.Skip(WarmUp)];
            PerfSummary summary = PerfSummary.Of(measured);
            PerfReport.Append(Evidence, new
            {
                check = "cached thread open",
                environment = PerfReport.Environment(),
                load = load.ToRecord(),
                corpus = new { messages = PerfCorpus.MessageCount, accounts = PerfCorpus.AccountCount },
                warmUp = WarmUp,
                opens = measured.Count,
                skippedBecauseTheSubjectRepeated = skipped,
                readingHeaderMilliseconds = summary,
                contentSettledUpperBoundMilliseconds = PerfSummary.Of(settled),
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
    /// 閱讀頁的輔助技術節點數連續三次不變時視為內容已經穩定；回傳從選取起算的毫秒數。
    /// 輪詢整棵樹本身要花時間，所以這是上界而不是實際的繪製完成時間。
    /// </summary>
    private static double SettleMilliseconds(AppSession session, double alreadyElapsed)
    {
        AutomationElement page = session.FindElement(ShellIds.ReadingPage);
        int last = -1;
        int stable = 0;
        double? reached = PerfUi.Measure(
            () =>
            {
                int count = page.FindAllDescendants().Length;
                stable = count > 2 && count == last ? stable + 1 : 0;
                last = count;
                return stable >= 2;
            },
            OpenTimeout);
        return alreadyElapsed + (reached ?? OpenTimeout.TotalMilliseconds);
    }
}
