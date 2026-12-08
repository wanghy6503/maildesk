using System.Globalization;
using FlaUI.Core.AutomationElements;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests.Performance;

/// <summary>
/// 已索引的本機搜尋：兩個帳號一萬封的資料集，四種查詢（常見字、罕見字、兩個詞、沒有結果）各執行二十次，
/// 量從送出查詢到第一頁結果顯示。每次量測之前先回到統一收件匣，量到的都是「從一般檢視切換到搜尋結果」。
/// 只在明確要求時執行。
/// </summary>
/// <remarks>
/// 查詢以事先建立的已儲存搜尋叫用送出，不以鍵盤輸入：量測不得送出作業系統層級的輸入。
/// 送出之後走的是與按下 Enter 完全相同的查詢與清單載入路徑；搜尋欄連續輸入造成的負擔另外在停頓的量測中涵蓋。
/// </remarks>
public sealed class SearchMeasurements
{
    private const int Repeats = 20;
    private const string Evidence = "search.jsonl";

    /// <summary>已索引搜尋的 p95 目標。</summary>
    private const double TargetP95Milliseconds = 500;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Fact(Explicit = true)]
    public void Searching_an_indexed_mailbox_is_measured()
    {
        MachineLoad load = MachineLoad.Start();
        using PerfLaunch app = PerfLaunch.Start();
        try
        {
            app.Control.Activity("search");
            AutomationElement rows = app.Session.FindElement(ShellIds.ListRows, TimeSpan.FromSeconds(60));
            Assert.True(Wait.UntilTrue(() => PerfUi.FirstRowName(rows) is not null, TimeSpan.FromSeconds(60)), "The list did not show any rows.");

            var results = new List<object>();
            var failures = new List<string>();
            foreach ((string name, string query) in PerfCorpus.Queries)
            {
                var samples = new List<double>();
                int hits = -1;
                for (int round = 0; round < Repeats; round++)
                {
                    ReturnToInbox(app.Session, rows);
                    PerfUi.RequireNavItem(app.Session, name).Patterns.Invoke.Pattern.Invoke();
                    double? shown = PerfUi.Measure(() => IsShowingResults(app.Session, rows), Timeout);
                    if (shown is null)
                    {
                        failures.Add($"'{name}' did not show its first page within {Timeout.TotalSeconds:0} s.");
                        break;
                    }

                    samples.Add(shown.Value);
                    hits = PerfUi.Rows(rows).Length;
                    load.Observe();
                }

                results.Add(new
                {
                    query = name,
                    text = query,
                    rowsOnFirstPage = hits,
                    milliseconds = PerfSummary.Of(samples),
                    samples = samples.Select(value => Math.Round(value, 1)),
                });
            }

            PerfReport.Append(Evidence, new
            {
                check = "indexed local search",
                environment = PerfReport.Environment(),
                load = load.ToRecord(),
                corpus = new { messages = PerfCorpus.MessageCount, accounts = PerfCorpus.AccountCount },
                repeats = Repeats,
                targetP95Milliseconds = TargetP95Milliseconds,
                queries = results,
                failures,
                stalls = PerfUi.Stalls(app.ReadLog()).Select(stall => new { milliseconds = stall.Milliseconds, activity = stall.Activity }),
            });

            Assert.Empty(failures);
            Assert.Equal(0, app.Session.Close());
        }
        catch
        {
            app.Session.TryCaptureDiagnosticScreenshot("search");
            throw;
        }
    }

    /// <summary>結果的第一頁已經顯示：有結果時說明列與第一列都在，沒有結果時清單顯示空狀態。</summary>
    private static bool IsShowingResults(AppSession session, AutomationElement rows) =>
        PerfUi.IsPresent(session, PerfUi.SearchStatus)
        && (PerfUi.FirstRowName(rows) is not null || PerfUi.IsPresent(session, ShellIds.ListEmpty));

    private static void ReturnToInbox(AppSession session, AutomationElement rows)
    {
        PerfUi.RequireNavItem(session, PerfUi.UnifiedInbox).Patterns.Invoke.Pattern.Invoke();
        Assert.True(
            Wait.UntilTrue(() => !PerfUi.IsPresent(session, PerfUi.SearchStatus) && PerfUi.FirstRowName(rows) is not null, Timeout),
            string.Create(CultureInfo.InvariantCulture, $"The unified inbox did not come back within {Timeout.TotalSeconds:0} s."));
    }
}
