using System.Globalization;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests.Performance;

/// <summary>
/// 冷啟動：兩個帳號一萬封的資料集，同一份設定檔連續啟動並關閉十次，量程序啟動到主視窗出現、
/// 到外殼可以操作、到清單第一頁顯示。只在明確要求時執行；結果寫進建置輸出的 <c>e2e/perf</c>。
/// </summary>
/// <remarks>
/// 數字受同時進行的建置與測試影響，證據中附上期間的處理器使用率與建置相關行程數。
/// 不送出作業系統層級的輸入，也不主動把視窗帶到前景；每次啟動時視窗會照常出現。
/// </remarks>
public sealed class ColdStartMeasurements
{
    private const int Launches = 10;
    private const string Evidence = "cold-start.jsonl";

    /// <summary>冷啟動的目標：約三秒內可以操作。</summary>
    private const double TargetMilliseconds = 3000;

    [Fact(Explicit = true)]
    public void Cold_start_with_two_accounts_and_ten_thousand_messages_is_measured()
    {
        string profile = Path.Combine(Path.GetTempPath(), "MailDesk.Perf", "cold-" + Guid.NewGuid().ToString("N"));
        PerfCorpus.Prepare(profile);
        MachineLoad load = MachineLoad.Start();
        var window = new List<double>();
        var folders = new List<double>();
        var interactive = new List<double>();
        var reading = new List<double>();
        var rows = new List<double>();
        var firstLog = new List<double>();
        var shellStarted = new List<double>();
        try
        {
            for (int launch = 0; launch < Launches; launch++)
            {
                ColdStart measured = ColdStartProbe.Measure(BuildOutput.ExecutablePath, profile);
                window.Add(measured.Window);
                folders.Add(measured.Folders);
                interactive.Add(measured.Interactive);
                reading.Add(measured.ReadingPane);
                rows.Add(measured.FirstRows);
                firstLog.Add(measured.FirstLogLine);
                shellStarted.Add(measured.ShellStarted);
                load.Observe();
            }
        }
        finally
        {
            PerfFiles.Delete(profile);
        }

        PerfSummary interactiveSummary = PerfSummary.Of(interactive);
        PerfReport.Append(Evidence, new
        {
            check = "cold start",
            environment = PerfReport.Environment(),
            load = load.ToRecord(),
            corpus = new { messages = PerfCorpus.MessageCount, accounts = PerfCorpus.AccountCount },
            launches = Launches,
            firstLogLineMilliseconds = PerfSummary.Of(firstLog),
            shellStartedMilliseconds = PerfSummary.Of(shellStarted),
            mainWindowMilliseconds = PerfSummary.Of(window),
            folderPaneMilliseconds = PerfSummary.Of(folders),
            interactiveMilliseconds = interactiveSummary,
            readingPaneMilliseconds = PerfSummary.Of(reading),
            firstPageMilliseconds = PerfSummary.Of(rows),
            targetMilliseconds = TargetMilliseconds,
            samples = new
            {
                firstLogLine = firstLog.Select(value => Math.Round(value, 1)),
                shellStarted = shellStarted.Select(value => Math.Round(value, 1)),
                mainWindow = window.Select(value => Math.Round(value, 1)),
                folderPane = folders.Select(value => Math.Round(value, 1)),
                interactive = interactive.Select(value => Math.Round(value, 1)),
                readingPane = reading.Select(value => Math.Round(value, 1)),
                firstPage = rows.Select(value => Math.Round(value, 1)),
            },
        });

        Assert.Equal(Launches, interactive.Count);
        Assert.True(
            interactiveSummary.P95 <= TargetMilliseconds,
            string.Create(CultureInfo.InvariantCulture, $"The p95 of becoming interactive was {interactiveSummary.P95:0} ms; the target is {TargetMilliseconds:0} ms."));
    }
}
