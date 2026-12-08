using System.Diagnostics;
using System.Globalization;
using FlaUI.Core.AutomationElements;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests.Performance;

/// <summary>
/// 整個行程樹（MailDesk 與它的瀏覽器元件子程序）的記憶體與處理器：啟動後閒置、開過五十封之後、
/// 一輪搜尋之後。閒置時的處理器使用率以一段閒置期間的累計時間計算，應該接近零。只在明確要求時執行。
/// </summary>
public sealed class ResourceMeasurements
{
    private const int Opens = 50;
    private const string Evidence = "resources.jsonl";

    /// <summary>閒置時整個行程樹允許的處理器使用率（相對一顆核心的百分比）。</summary>
    private const double IdleProcessorPercent = 5;

    private static readonly TimeSpan IdleWindow = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Fact(Explicit = true)]
    public void Memory_and_processor_use_of_the_whole_process_tree_are_measured()
    {
        MachineLoad load = MachineLoad.Start();
        using PerfLaunch app = PerfLaunch.Start();
        try
        {
            app.Control.Activity("idle");
            AutomationElement rows = app.Session.FindElement(ShellIds.ListRows, TimeSpan.FromSeconds(60));
            Assert.True(Wait.UntilTrue(() => PerfUi.FirstRowName(rows) is not null, TimeSpan.FromSeconds(60)), "The list did not show any rows.");

            // 啟動後的背景工作（索引補上、維護、健康檢查）先讓它們做完，再量閒置
            Thread.Sleep(30_000);
            ProcessTreeSample before = ProcessTreeSample.Of(app.Session.ProcessId);
            var idleWatch = Stopwatch.StartNew();
            Thread.Sleep(IdleWindow);
            idleWatch.Stop();
            ProcessTreeSample idle = ProcessTreeSample.Of(app.Session.ProcessId);
            double idlePercent = idle.ProcessorPercentSince(before, idleWatch.Elapsed);
            PerfStats idleStats = app.Control.Stats();

            app.Control.Activity("open-fifty");
            OpenThreads(app, rows);
            ProcessTreeSample afterOpens = ProcessTreeSample.Of(app.Session.ProcessId);
            PerfStats afterOpenStats = app.Control.Stats();

            app.Control.Activity("search-sweep");
            foreach ((string name, string _) in PerfCorpus.Queries)
            {
                PerfUi.RequireNavItem(app.Session, PerfUi.UnifiedInbox).Patterns.Invoke.Pattern.Invoke();
                Wait.UntilTrue(() => !PerfUi.IsPresent(app.Session, PerfUi.SearchStatus), Timeout);
                PerfUi.RequireNavItem(app.Session, name).Patterns.Invoke.Pattern.Invoke();
                Wait.UntilTrue(() => PerfUi.IsPresent(app.Session, PerfUi.SearchStatus), Timeout);
            }

            ProcessTreeSample afterSearch = ProcessTreeSample.Of(app.Session.ProcessId);
            PerfStats afterSearchStats = app.Control.Stats();
            load.Observe();

            PerfReport.Append(Evidence, new
            {
                check = "process tree memory and processor",
                environment = PerfReport.Environment(),
                load = load.ToRecord(),
                corpus = new { messages = PerfCorpus.MessageCount, accounts = PerfCorpus.AccountCount },
                idle = new
                {
                    tree = idle.ToRecord(),
                    inProcess = idleStats.ToRecord(),
                    seconds = Math.Round(idleWatch.Elapsed.TotalSeconds, 1),
                    processorPercentOfOneCore = Math.Round(idlePercent, 2),
                },
                afterOpeningFifty = new { tree = afterOpens.ToRecord(), inProcess = afterOpenStats.ToRecord() },
                afterSearching = new { tree = afterSearch.ToRecord(), inProcess = afterSearchStats.ToRecord() },
                stalls = PerfUi.Stalls(app.ReadLog()).Select(stall => new { milliseconds = stall.Milliseconds, activity = stall.Activity }),
            });

            Assert.True(
                idlePercent <= IdleProcessorPercent,
                string.Create(CultureInfo.InvariantCulture, $"The idle process tree used {idlePercent:0.00} % of one core; the budget is {IdleProcessorPercent:0} %."));
            Assert.Equal(0, app.Session.Close());
        }
        catch
        {
            app.Session.TryCaptureDiagnosticScreenshot("resources");
            throw;
        }
    }

    private static void OpenThreads(PerfLaunch app, AutomationElement rows)
    {
        var opened = new HashSet<string>(StringComparer.Ordinal);
        while (opened.Count < Opens)
        {
            foreach (AutomationElement row in PerfUi.Rows(rows))
            {
                if (opened.Count >= Opens)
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
                Wait.UntilTrue(() => PerfUi.ReadingSubject(app.Session) is { Length: > 0 }, Timeout);
                Thread.Sleep(150);
            }

            if (PerfUi.ScrollOnePage(rows))
            {
                break;
            }
        }
    }
}
