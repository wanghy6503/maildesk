using System.Diagnostics;
using System.Globalization;
using FlaUI.Core.AutomationElements;
using MailDesk.E2E.Tests.Harness;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Proxy;
using MailDesk.ProtocolTesting.Smtp;

namespace MailDesk.E2E.Tests.Performance;

/// <summary>
/// 長時間執行：對真實的 IMAP 伺服器（Docker 上的 Dovecot）的帳號，一輪又一輪地模擬系統從睡眠恢復、在伺服器端切斷
/// 等待通知（<c>IDLE</c>）的連線、開關一次獨立閱讀視窗，每一輪結束後在靜止的時間點取樣：伺服器上的連線數、
/// 整個行程樹的控制代碼、GDI 與 USER 物件、記憶體、強制回收後的受管理堆積、變更集的訂閱數、視窗數與瀏覽器元件的子程序數。
/// 持續增加的就是洩漏。需要 Docker；只在明確要求時執行。
/// </summary>
/// <remarks>
/// 持續時間預設三十分鐘，以環境變數 <c>MAILDESK_PERF_ENDURANCE_MINUTES</c>（分鐘，可以有小數）改變。
/// 睡眠恢復走應用程式在系統恢復事件中呼叫的同一條路（經量測控制通道觸發），不讓這台電腦睡眠。
/// 前兩輪是暖身，不列入比較的基準。只使用 UI Automation 的設值與叫用，不送出作業系統層級的輸入、不把視窗帶到前景。
/// </remarks>
[Collection(PerfSerial.Name)]
public sealed class EnduranceMeasurements(AccountWizardDovecot dovecot) : IClassFixture<AccountWizardDovecot>
{
    public const string DurationVariable = "MAILDESK_PERF_ENDURANCE_MINUTES";

    private const double DefaultMinutes = 30;
    private const int Messages = 300;
    private const int WarmUpCycles = 2;
    private const string Evidence = "endurance.jsonl";
    private const string ReaderWindowId = "MailDesk.ReaderWindow";
    private const string OpenInNewWindow = "reading.openInNewWindow";

    /// <summary>切斷之後依退避重新連線（從 5 秒起）所需的時間。</summary>
    private static readonly TimeSpan AfterCut = TimeSpan.FromSeconds(20);

    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Fact(Explicit = true)]
    public async Task Repeated_resumes_and_server_disconnects_over_a_long_run_leave_no_growing_resources()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        TimeSpan duration = Duration();
        ImapTestAccount account = dovecot.Server.CreateAccount();
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, cancellationToken))
        {
            await seeder.AppendAsync("INBOX", Messages, 1, cancellationToken);
        }

        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        await using FaultProxy imap = FaultProxy.Start(dovecot.Server.Host, dovecot.Server.Port, ProxyProtocol.Imap);
        MachineLoad load = MachineLoad.Start();
        using PerfLaunch app = PerfLaunch.Start(ProfileSettings.InChinese().ManualMarkRead().Window(40, 40, 1440, 900).Prepare);
        var samples = new List<EnduranceSample>();
        try
        {
            app.Control.Activity("account-setup");
            MailAccountSetup.Add(app.Session, account, "長時間量測", imap.Port, smtp);
            PerfServer.WaitForStoredMessages(app.ProfileDirectory, Messages, TimeSpan.FromSeconds(20), TimeSpan.FromMinutes(5));
            AutomationElement rows = app.Session.FindElement(ShellIds.ListRows, Timeout);
            Assert.True(Wait.UntilTrue(() => PerfUi.FirstRowName(rows) is not null, Timeout), "The list did not show any rows.");

            var run = Stopwatch.StartNew();
            for (int cycle = 0; run.Elapsed < duration; cycle++)
            {
                // 規則要在恢復之前加入：恢復時應用程式捨棄連線、重新連線並重新進入等待通知，規則只比對加入之後送出的命令；
                // 等待通知一旦開始就會持續很久，之後才加入的規則等不到下一次
                ProxyRule cut = imap.AddRule(new ProxyRule("IDLE", ProxyAction.CutAfterReplyLines(1)));
                app.Control.Activity("endurance-resume");
                app.Control.Resume();

                // 恢復之後的重新連線進入等待通知時被切斷，應用程式依退避再重新連線
                app.Control.Activity("endurance-disconnect");
                bool cutFired = await cut.Fired.WaitAsync(IdleTimeout, cancellationToken).ContinueWith(task => task.IsCompletedSuccessfully, TaskScheduler.Default);
                Thread.Sleep(AfterCut);

                app.Control.Activity("endurance-reader-window");
                OpenAndCloseReaderWindow(app, cycle % 5);

                app.Control.Activity("endurance-settle");
                Thread.Sleep(Settle);
                samples.Add(new EnduranceSample(
                    cycle,
                    run.Elapsed,
                    cutFired,
                    PerfServer.OpenConnections(imap.Port),
                    ProcessTreeSample.Of(app.Session.ProcessId),
                    app.Control.Stats()));
                load.Observe();
            }

            EnduranceSample[] measured = [.. samples.Skip(WarmUpCycles)];
            PerfReport.Append(Evidence, new
            {
                check = "endurance",
                environment = PerfReport.Environment(),
                load = load.ToRecord(),
                minutes = Math.Round(duration.TotalMinutes, 1),
                cycles = samples.Count,
                warmUpCycles = WarmUpCycles,
                idleCutsFired = samples.Count(sample => sample.CutFired),
                trends = measured.Length < 2 ? null : Trends(measured),
                samples = samples.Select(sample => sample.ToRecord()),
                stalls = PerfUi.Stalls(app.ReadLog()).Select(stall => new { milliseconds = stall.Milliseconds, activity = stall.Activity }),
            });

            Assert.True(measured.Length >= 2, $"The run was too short to compare: {samples.Count} cycle(s) with {WarmUpCycles} warm-up cycle(s).");

            // 不連續的數量直接比：最後幾輪的最小值不得超過暖身後前幾輪的最大值。瀏覽器元件的子程序數與連線數會在相鄰的兩個值之間起伏，
            // 取最後幾輪的最小值才不會把一次起伏當成增加。控制代碼與記憶體會隨快取起伏，只在證據中以前後的差與斜率呈現，由報告判讀
            int window = Math.Min(3, measured.Length);
            EnduranceSample[] baseline = [.. measured.Take(window)];
            EnduranceSample[] end = [.. measured.TakeLast(window)];
            AssertNotAbove("change-set subscriptions", end.Min(sample => sample.Stats.ChangeSetSubscriptions), baseline.Max(sample => sample.Stats.ChangeSetSubscriptions));
            AssertNotAbove("windows", end.Min(sample => sample.Stats.Windows), baseline.Max(sample => sample.Stats.Windows));
            AssertNotAbove("processes in the tree", end.Min(sample => sample.Tree.Processes), baseline.Max(sample => sample.Tree.Processes));
            AssertNotAbove("server connections", end.Min(sample => sample.Connections), baseline.Max(sample => sample.Connections));
            Assert.Equal(0, app.Session.Close());
        }
        catch
        {
            app.Session.TryCaptureDiagnosticScreenshot("endurance");
            throw;
        }
    }

    private static TimeSpan Duration()
    {
        string? configured = Environment.GetEnvironmentVariable(DurationVariable);
        return double.TryParse(configured, NumberStyles.Float, CultureInfo.InvariantCulture, out double minutes) && minutes > 0
            ? TimeSpan.FromMinutes(minutes)
            : TimeSpan.FromMinutes(DefaultMinutes);
    }

    private static void AssertNotAbove(string name, long last, long baseline) =>
        Assert.True(
            last <= baseline,
            string.Create(CultureInfo.InvariantCulture, $"The {name} grew over the run: at least {last} over the last cycles, at most {baseline} after warming up."));

    /// <summary>每一項的暖身後第一輪、最後一輪、差與最小平方法的斜率（每十分鐘）。</summary>
    private static object Trends(EnduranceSample[] samples)
    {
        object Trend(Func<EnduranceSample, double> value)
        {
            double[] x = [.. samples.Select(sample => sample.Elapsed.TotalMinutes)];
            double[] y = [.. samples.Select(value)];
            double meanX = x.Average();
            double meanY = y.Average();
            double denominator = x.Sum(item => (item - meanX) * (item - meanX));
            double slope = denominator == 0 ? 0 : x.Zip(y).Sum(pair => (pair.First - meanX) * (pair.Second - meanY)) / denominator;
            return new { first = y[0], last = y[^1], change = Math.Round(y[^1] - y[0], 1), slopePerTenMinutes = Math.Round(slope * 10, 2) };
        }

        return new
        {
            serverConnections = Trend(sample => sample.Connections),
            processes = Trend(sample => sample.Tree.Processes),
            handles = Trend(sample => sample.Tree.Handles),
            gdiObjects = Trend(sample => sample.Tree.GdiObjects),
            userObjects = Trend(sample => sample.Tree.UserObjects),
            threads = Trend(sample => sample.Tree.Threads),
            privateMegabytes = Trend(sample => Math.Round(sample.Tree.PrivateBytes / 1024d / 1024d, 1)),
            workingSetMegabytes = Trend(sample => Math.Round(sample.Tree.WorkingSetBytes / 1024d / 1024d, 1)),
            managedMegabytes = Trend(sample => Math.Round(sample.Stats.ManagedBytes / 1024d / 1024d, 1)),
            changeSetSubscriptions = Trend(sample => sample.Stats.ChangeSetSubscriptions),
            windows = Trend(sample => sample.Stats.Windows),
        };
    }

    /// <summary>開一次獨立閱讀視窗再關掉：建立與處置瀏覽器元件、閱讀頁與視窗的路徑。</summary>
    private static void OpenAndCloseReaderWindow(PerfLaunch app, int row)
    {
        app.Shell.OpenRow(row);
        Assert.True(
            Wait.UntilTrue(() => PerfUi.ReadingSubject(app.Session) is { Length: > 0 }, Timeout),
            "The reading pane did not show the selected thread.");
        AutomationElement button = Wait.Until(
            () => app.Session.FindElement(ShellIds.ReadingPane).FindFirstDescendant(condition => condition.ByAutomationId(OpenInNewWindow)),
            Timeout) ?? throw new InvalidOperationException("The reading pane header has no 'open in new window' button.");
        button.Patterns.Invoke.Pattern.Invoke();
        AutomationElement window = Wait.Until(() => app.Session.TryFindElement(ReaderWindowId, TimeSpan.Zero), Timeout)
            ?? throw new InvalidOperationException("No standalone reading window appeared.");
        window.Patterns.Window.Pattern.Close();
        Assert.True(
            Wait.UntilTrue(() => app.Session.TryFindElement(ReaderWindowId, TimeSpan.Zero) is null, Timeout),
            "The standalone reading window did not close.");
    }

    private sealed record EnduranceSample(int Cycle, TimeSpan Elapsed, bool CutFired, int Connections, ProcessTreeSample Tree, PerfStats Stats)
    {
        public object ToRecord() => new
        {
            cycle = Cycle,
            minutes = Math.Round(Elapsed.TotalMinutes, 2),
            idleCutFired = CutFired,
            serverConnections = Connections,
            tree = Tree.ToRecord(),
            inProcess = Stats.ToRecord(),
        };
    }
}
