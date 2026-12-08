using System.Globalization;
using FlaUI.Core.AutomationElements;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests.Performance;

/// <summary>
/// 已索引的本機搜尋：兩個帳號一萬封的資料集，四種查詢（常見字、罕見字、兩個詞、沒有結果）各執行二十次，
/// 量從送出查詢到第一頁結果顯示。每次量測之前先回到統一收件匣，量到的都是「從一般檢視切換到搜尋結果」；回到收件匣的時間另外記錄。
/// 時間在應用程式行程內量（切換到搜尋的檢視到清單載入結果的第一頁、並做完這一輪的版面配置與繪製），經量測控制通道讀回；
/// 從外面反覆查詢輔助技術的樹來判斷會量到查詢自己的成本。只在明確要求時執行。
/// </summary>
/// <remarks>
/// 查詢以事先建立的已儲存搜尋叫用送出，不以鍵盤輸入：量測不得送出作業系統層級的輸入。
/// 送出之後走的是與按下 Enter 完全相同的查詢與清單載入路徑；搜尋欄連續輸入造成的負擔另外在停頓的量測中涵蓋。
/// </remarks>
[Collection(PerfSerial.Name)]
public sealed class SearchMeasurements
{
    private const int Repeats = 20;
    private const string Evidence = "search.jsonl";

    /// <summary>搜尋進行中說明列那一行的取消動作。</summary>
    private const string SearchCancel = "search.cancel";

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
            AutomationElement rows = app.Session.FindElement(ShellIds.ListRows, TimeSpan.FromSeconds(60));
            Assert.True(Wait.UntilTrue(() => PerfUi.FirstRowName(rows) is not null, TimeSpan.FromSeconds(60)), "The list did not show any rows.");

            // 資料夾窗格的項目只找一次：每一輪都從外面搜尋整棵樹，搜尋本身會佔用介面執行緒而被算成停頓
            var items = new Dictionary<string, AutomationElement>(StringComparer.Ordinal);
            AutomationElement Item(string name) => items.TryGetValue(name, out AutomationElement? found) ? found : items[name] = PerfUi.RequireNavItem(app.Session, name);
            void InvokeItem(string name)
            {
                try
                {
                    Item(name).Patterns.Invoke.Pattern.Invoke();
                }
                catch (Exception exception) when (exception is System.Runtime.InteropServices.COMException or FlaUI.Core.Exceptions.ElementNotAvailableException)
                {
                    // 項目在切換檢視時被重新建立：重新找一次
                    items.Remove(name);
                    Item(name).Patterns.Invoke.Pattern.Invoke();
                }
            }

            var results = new List<object>();
            var failures = new List<string>();
            bool inSearch = false;
            for (int index = 0; index < PerfCorpus.Queries.Length; index++)
            {
                (string name, string query) = PerfCorpus.Queries[index];
                var samples = new List<double>();
                var returns = new List<double>();
                for (int round = 0; round < Repeats && failures.Count == 0; round++)
                {
                    // 停頓分開標記：回到收件匣的那一段與每個查詢各自的那一段（標籤只能是英數字，所以用序號）
                    if (inSearch)
                    {
                        app.Control.Activity("search-return");
                        (int views, double _) = app.Control.Timing("view");
                        InvokeItem(PerfUi.UnifiedInbox);
                        if (app.Control.WaitForTiming("view", views, Timeout) is not { } back)
                        {
                            failures.Add($"The unified inbox did not come back within {Timeout.TotalSeconds:0} s.");
                            break;
                        }

                        returns.Add(back);
                        inSearch = false;
                    }

                    app.Control.Activity(string.Create(CultureInfo.InvariantCulture, $"search-q{index + 1}"));
                    (int before, double _) = app.Control.Timing("search");
                    InvokeItem(name);
                    if (app.Control.WaitForTiming("search", before, Timeout) is not { } shown)
                    {
                        failures.Add($"'{name}' did not show its first page within {Timeout.TotalSeconds:0} s.");
                        break;
                    }

                    samples.Add(shown);
                    inSearch = true;
                    Thread.Sleep(300);
                    load.Observe();
                }

                // 結果確實顯示：說明列不再是搜尋中，有結果的第一列或空狀態（每個查詢最後檢查一次，不算進時間與停頓）
                app.Control.Activity("search-check");
                int hits = -1;
                if (failures.Count == 0)
                {
                    if (Wait.UntilTrue(() => IsShowingResults(app.Session, rows), Timeout))
                    {
                        hits = PerfUi.Rows(rows).Length;
                    }
                    else
                    {
                        failures.Add($"'{name}' finished loading but its results are not shown.");
                    }
                }

                results.Add(new
                {
                    query = name,
                    text = query,
                    rowsOnFirstPage = hits,
                    milliseconds = PerfSummary.Of(samples),
                    returnToInboxMilliseconds = PerfSummary.Of(returns),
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

    /// <summary>
    /// 結果的第一頁已經顯示：說明列在、而且不再是「搜尋中」（它帶著取消的動作），有結果時第一列在，沒有結果時清單顯示空狀態。
    /// 搜尋進行中說明列就會出現，只看說明列會把切換檢視誤當成結果送達；清單在結果的第一頁加入之後才結束載入。
    /// </summary>
    private static bool IsShowingResults(AppSession session, AutomationElement rows) =>
        PerfUi.IsPresent(session, PerfUi.SearchStatus)
        && !PerfUi.IsPresent(session, SearchCancel)
        && (PerfUi.FirstRowName(rows) is not null || PerfUi.IsPresent(session, ShellIds.ListEmpty));
}
