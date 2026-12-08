using System.Diagnostics;
using System.Globalization;
using FlaUI.Core.AutomationElements;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests.Performance;

/// <summary>
/// 介面執行緒的停頓：在搜尋框連續輸入、清單快速捲動、開關獨立閱讀與撰寫視窗三個情境中，
/// 由產品內建的停頓監測（本次啟動以環境變數開啟）記錄超過門檻的停頓，再由日誌讀回來分情境彙整。
/// 初次同步與 AI 串流回應的停頓在需要伺服器的量測中涵蓋。只在明確要求時執行。
/// </summary>
[Collection(PerfSerial.Name)]
public sealed class StallMeasurements
{
    private const int ThresholdMilliseconds = 100;
    private const string Evidence = "ui-stalls.jsonl";
    private const string ReaderWindowId = "MailDesk.ReaderWindow";
    private const string ComposeWindowId = "MailDesk.ComposeWindow";
    private const string OpenInNewWindow = "reading.openInNewWindow";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Fact(Explicit = true)]
    public void Interface_stalls_in_typing_scrolling_and_window_scenarios_are_measured()
    {
        MachineLoad load = MachineLoad.Start();
        using PerfLaunch app = PerfLaunch.Start(stallThresholdMilliseconds: ThresholdMilliseconds);
        var scenarios = new List<object>();
        try
        {
            AutomationElement rows = app.Session.FindElement(ShellIds.ListRows, TimeSpan.FromSeconds(60));
            Assert.True(Wait.UntilTrue(() => PerfUi.FirstRowName(rows) is not null, TimeSpan.FromSeconds(60)), "The list did not show any rows.");
            Assert.Contains(PerfEnvironment.StallMonitoringStarted, app.ReadLog(), StringComparison.Ordinal);

            // 開始量測之前先讓啟動期間的工作沉澱，啟動本身的停頓不算進情境裡
            Thread.Sleep(3000);
            scenarios.Add(Run(app, "reader-window", () => OpenAndCloseReaderWindows(app)));
            scenarios.Add(Run(app, "compose-window", () => OpenAndCloseComposeWindows(app)));
            scenarios.Add(Run(app, "search-typing", () => TypeInSearchBox(app)));

            // 兩種捲動分開量：輔助技術的捲動要求本身會讓應用程式建立並維護整個樹的自動化對等項，
            // 滾輪訊息則完全不碰輔助技術，兩者相減就是量測自己造成的負擔
            System.Drawing.Rectangle listBounds = rows.BoundingRectangle;
            // 捲動位置在標記的範圍之外讀取：確認滾輪訊息真的捲動了清單，否則這個對照沒有意義
            double wheelStart = rows.Patterns.Scroll.Pattern.VerticalScrollPercent.Value;
            scenarios.Add(Run(app, "list-scroll-wheel", () => ScrollWithWheel(app, listBounds)));
            double wheelEnd = rows.Patterns.Scroll.Pattern.VerticalScrollPercent.Value;
            scenarios.Add(Run(app, "list-scroll", () => ScrollToEnd(rows)));
            load.Observe();

            var stalls = PerfUi.Stalls(app.ReadLog());
            PerfReport.Append(Evidence, new
            {
                check = "interface stalls",
                environment = PerfReport.Environment(),
                load = load.ToRecord(),
                corpus = new { messages = PerfCorpus.MessageCount, accounts = PerfCorpus.AccountCount },
                thresholdMilliseconds = ThresholdMilliseconds,
                scenarios,
                wheelScrollPercent = new { before = Math.Round(wheelStart, 1), after = Math.Round(wheelEnd, 1) },
                allStalls = stalls.Select(stall => new { milliseconds = stall.Milliseconds, activity = stall.Activity }),
            });

            Assert.True(wheelEnd > wheelStart, string.Create(CultureInfo.InvariantCulture, $"The wheel messages did not scroll the list ({wheelStart:0.0} % to {wheelEnd:0.0} %)."));
            (long Milliseconds, string Activity)[] measured = [.. stalls.Where(stall => stall.Activity != UiActivityUnlabelled)];
            string detail = string.Join(", ", measured.Select(stall => string.Create(CultureInfo.InvariantCulture, $"{stall.Activity} {stall.Milliseconds} ms")));
            Assert.True(
                measured.Length == 0,
                string.Create(CultureInfo.InvariantCulture, $"The interface stalled {measured.Length} time(s) over {ThresholdMilliseconds} ms: {detail}"));
            Assert.Equal(0, app.Session.Close());
        }
        catch
        {
            app.Session.TryCaptureDiagnosticScreenshot("ui-stalls");
            throw;
        }
    }

    /// <summary>監測記錄沒有標籤時用的名稱；本量測把啟動與情境之間的停頓歸在它底下。</summary>
    private const string UiActivityUnlabelled = "unlabelled";

    private static object Run(PerfLaunch app, string activity, Action scenario)
    {
        app.Control.Activity(activity);
        var watch = Stopwatch.StartNew();
        scenario();
        watch.Stop();

        // 停頓是在它結束之後才記下的，所以情境做完再讓監測多取樣幾次
        Thread.Sleep(1000);
        app.Control.Activity("between-scenarios");
        long[] stalls = [.. PerfUi.Stalls(app.ReadLog()).Where(stall => stall.Activity == activity).Select(stall => stall.Milliseconds)];
        return new
        {
            scenario = activity,
            seconds = Math.Round(watch.Elapsed.TotalSeconds, 1),
            stalls = stalls.Length,
            longestMilliseconds = stalls.Length == 0 ? 0 : stalls.Max(),
            milliseconds = stalls,
        };
    }

    /// <summary>連續輸入：逐字加長搜尋欄的文字，每一步都是一次真正的文字改變（建議與說明跟著重新計算）。</summary>
    private static void TypeInSearchBox(PerfLaunch app)
    {
        const string Query = "會議 invoice 報價單";
        for (int length = 1; length <= Query.Length; length++)
        {
            PerfUi.TypeInSearchBox(app.Session, Query[..length]);
            Thread.Sleep(120);
        }

        PerfUi.TypeInSearchBox(app.Session, string.Empty);
        Thread.Sleep(500);
    }

    /// <summary>以滾輪訊息連續捲動清單，期間不呼叫輔助技術。</summary>
    private static void ScrollWithWheel(PerfLaunch app, System.Drawing.Rectangle list)
    {
        int x = list.Left + (list.Width / 2);
        int y = list.Top + (list.Height / 2);
        for (int step = 0; step < 400; step++)
        {
            PerfUi.ScrollWithWheel(app.Session.MainWindowHandle, x, y, notches: 3);
            Thread.Sleep(50);
        }
    }

    /// <summary>快速捲動：每一步是滾輪一格，一直捲到底（清單會沿途載入後續的頁面）。</summary>
    private static void ScrollToEnd(AutomationElement rows)
    {
        for (int step = 0; step < 2000; step++)
        {
            if (PerfUi.ScrollOneNotch(rows))
            {
                return;
            }
        }
    }

    /// <summary>開關獨立閱讀視窗三次。</summary>
    private static void OpenAndCloseReaderWindows(PerfLaunch app)
    {
        for (int round = 0; round < 3; round++)
        {
            // 叫用而不是選取：清單已有選取時，選取的模式會把列加入選取而形成多選
            app.Shell.OpenRow(round);
            Assert.True(
                Wait.UntilTrue(() => PerfUi.ReadingSubject(app.Session) is { Length: > 0 }, Timeout),
                "The reading pane did not show the selected thread.");
            AutomationElement? button = Wait.Until(
                () => app.Session.FindElement(ShellIds.ReadingPane).FindFirstDescendant(condition => condition.ByAutomationId(OpenInNewWindow)),
                Timeout);
            Assert.True(button is not null, "The reading pane header has no 'open in new window' button.");
            button!.Patterns.Invoke.Pattern.Invoke();
            AutomationElement window = Wait.Until(() => app.Session.TryFindElement(ReaderWindowId, TimeSpan.Zero), Timeout)
                ?? throw new InvalidOperationException("No standalone reading window appeared.");
            window.Patterns.Window.Pattern.Close();
            Assert.True(
                Wait.UntilTrue(() => app.Session.TryFindElement(ReaderWindowId, TimeSpan.Zero) is null, Timeout),
                "The standalone reading window did not close.");
        }
    }

    /// <summary>開關撰寫視窗兩次，以第二次啟動帶 <c>mailto:</c> 交給執行中的執行個體開啟。</summary>
    private static void OpenAndCloseComposeWindows(PerfLaunch app)
    {
        for (int round = 0; round < 2; round++)
        {
            (int exitCode, string error) = AppSession.RunToExit(["--profile", app.ProfileDirectory, "mailto:someone@example.org"]);
            Assert.True(exitCode == 0, "The second launch did not hand over its arguments: " + error);
            AutomationElement compose = Wait.Until(() => app.Session.TryFindElement(ComposeWindowId, TimeSpan.Zero), Timeout)
                ?? throw new InvalidOperationException("No compose window opened.");
            compose.Patterns.Window.Pattern.Close();
            Assert.True(
                Wait.UntilTrue(() => app.Session.TryFindElement(ComposeWindowId, TimeSpan.Zero) is null, Timeout),
                "The compose window did not close.");
        }
    }
}
