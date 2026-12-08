using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests.Performance;

/// <summary>
/// 介面停頓監測的開關與日誌內容：沒有設定環境變數、也沒有開啟詳細記錄時完全不啟動；以環境變數或啟動時仍在時限內的
/// 詳細記錄開啟時才啟動，而且停頓的記錄只有毫秒數與活動標籤，日誌中找不到資料集的主旨、寄件者與位址。
/// 是否開啟在啟動時決定一次。
/// </summary>
/// <remarks>
/// 以三百封的合成信箱啟動真正的執行檔。開啟的情形把門檻設得很低，啟動期間一定會記到停頓，
/// 內容的檢查因此確實檢查到停頓的記錄，而不是在沒有任何記錄時空泛地通過。
/// 只使用 UI Automation 讀取元素，不送出鍵盤或滑鼠輸入、不把視窗帶到前景。
/// </remarks>
[Collection(PerfSerial.Name)]
public sealed partial class StallMonitorTests
{
    private const int Messages = 300;

    /// <summary>開啟時的門檻：比任何一次版面配置都短，啟動期間一定有超過它的停頓。</summary>
    private const int LowThresholdMilliseconds = 10;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    [Fact]
    public void Without_the_environment_variable_or_verbose_logging_the_monitor_does_not_start()
    {
        string log = RunAndReadLog(stallThresholdMilliseconds: null, verboseLogging: false, waitForStall: false);

        Assert.DoesNotContain(PerfEnvironment.StallMonitoringStarted, log, StringComparison.Ordinal);
        Assert.DoesNotContain(PerfEnvironment.StallEntry, log, StringComparison.Ordinal);
    }

    [Fact]
    public void The_environment_variable_starts_the_monitor_and_stall_entries_carry_no_mail_content()
    {
        string log = RunAndReadLog(LowThresholdMilliseconds, verboseLogging: false, waitForStall: true);

        Assert.Contains(PerfEnvironment.StallMonitoringStarted, log, StringComparison.Ordinal);
        AssertStallEntriesCarryNoContent(log);
    }

    [Fact]
    public void Verbose_logging_still_active_at_startup_starts_the_monitor_with_the_default_threshold()
    {
        string log = RunAndReadLog(stallThresholdMilliseconds: null, verboseLogging: true, waitForStall: false);

        Assert.Contains(PerfEnvironment.StallMonitoringStarted + ": threshold 100 ms", log, StringComparison.Ordinal);
        AssertNoMailContent(log);
    }

    /// <summary>
    /// 以合成信箱啟動、等清單出現；<paramref name="waitForStall"/> 時再等到日誌記下至少一筆停頓。
    /// 正常關閉之後讀回整份日誌。
    /// </summary>
    private static string RunAndReadLog(int? stallThresholdMilliseconds, bool verboseLogging, bool waitForStall)
    {
        using PerfLaunch app = PerfLaunch.Start(
            directory =>
            {
                ProfileSettings settings = ProfileSettings.InChinese().ManualMarkRead().Window(40, 40, 1280, 860);
                if (verboseLogging)
                {
                    // 詳細記錄的結束時間保存在設定檔；還在時限內時，啟動就以詳細記錄繼續
                    settings = settings.With("diagnostics", new { verboseUntil = DateTimeOffset.UtcNow.AddHours(1) });
                }

                settings.WriteTo(directory);
                SyntheticMailbox.Create(directory, Messages);
            },
            stallThresholdMilliseconds,
            control: false);
        try
        {
            AutomationElement rows = app.Session.FindElement(ShellIds.ListRows, Timeout);
            Assert.True(Wait.UntilTrue(() => PerfUi.FirstRowName(rows) is not null, Timeout), "The list did not show any rows.");
            if (waitForStall)
            {
                Assert.True(
                    Wait.UntilTrue(() => app.ReadLog().Contains(PerfEnvironment.StallEntry, StringComparison.Ordinal), Timeout),
                    "The monitor recorded no stall although its threshold is far below a single layout pass.");
            }
            else
            {
                // 讓監測若是錯誤地開啟了，有足夠的時間取樣並寫下它的記錄
                Thread.Sleep(2000);
            }

            Assert.Equal(0, app.Session.Close());
            return app.ReadLog();
        }
        catch
        {
            app.Session.TryCaptureDiagnosticScreenshot("stall-monitor");
            throw;
        }
    }

    private static void AssertStallEntriesCarryNoContent(string log)
    {
        string[] entries = [.. log.Split('\n').Where(line => line.Contains(PerfEnvironment.StallEntry, StringComparison.Ordinal))];
        Assert.NotEmpty(entries);
        foreach (string entry in entries)
        {
            // 記錄的訊息部分只能是毫秒數與只由英數字、連字號、底線與句點組成的標籤
            Assert.Matches(StallMessage(), entry);
        }

        AssertNoMailContent(log);
    }

    /// <summary>日誌中沒有資料集的主旨、寄件者名稱、位址與內文。</summary>
    private static void AssertNoMailContent(string log)
    {
        Assert.DoesNotContain(SyntheticMailbox.AccountAddress, log, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("@example.", log, StringComparison.OrdinalIgnoreCase);
        for (int thread = 0; thread < Messages / 3; thread++)
        {
            Assert.DoesNotContain(SyntheticMailbox.Subject(thread), log, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(SyntheticMailbox.Body(0), log, StringComparison.Ordinal);
    }

    [GeneratedRegex(@"UI stall of \d+ ms during '[A-Za-z0-9._-]+'\s*$")]
    private static partial Regex StallMessage();
}
