using System.Diagnostics;
using MailDesk.E2E.Tests.Harness;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Proxy;
using MailDesk.ProtocolTesting.Smtp;

namespace MailDesk.E2E.Tests.Performance;

/// <summary>
/// 對真實的 IMAP 伺服器（Docker 上的 Dovecot）初次同步數千封郵件：期間的介面停頓（產品內建的監測），
/// 以及同步完成、背景工作沉澱之後整個行程樹的記憶體與閒置的處理器使用率。需要 Docker；只在明確要求時執行。
/// </summary>
/// <remarks>
/// 帳號以新增精靈加入：填寫的步驟另外標記；按下「新增」之後連線檢查、精靈關閉與初次同步都標記為同步，
/// 因為同步在精靈關閉之前就開始了。同步的進度以唯讀方式讀取應用程式的郵件資料庫判斷。
/// 只使用 UI Automation 的設值與叫用，不送出作業系統層級的輸入、不把視窗帶到前景。
/// </remarks>
[Collection(PerfSerial.Name)]
public sealed class InitialSyncMeasurements(AccountWizardDovecot dovecot) : IClassFixture<AccountWizardDovecot>
{
    private const int Messages = 10_000;
    private const int ThresholdMilliseconds = 100;
    private const string Evidence = "initial-sync.jsonl";

    private static readonly TimeSpan SyncTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan SyncQuiet = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan IdleWindow = TimeSpan.FromSeconds(20);

    [Fact(Explicit = true)]
    public async Task Interface_stalls_and_resources_during_an_initial_sync_of_thousands_of_messages_are_measured()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        ImapTestAccount account = dovecot.Server.CreateAccount();
        var seeding = Stopwatch.StartNew();
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, cancellationToken))
        {
            await seeder.AppendAsync("INBOX", Messages, 1, cancellationToken);
        }

        seeding.Stop();

        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        await using FaultProxy imap = FaultProxy.Start(dovecot.Server.Host, dovecot.Server.Port, ProxyProtocol.Imap);
        MachineLoad load = MachineLoad.Start();
        using PerfLaunch app = PerfLaunch.Start(
            ProfileSettings.InChinese().ManualMarkRead().Window(40, 40, 1440, 900).Prepare,
            ThresholdMilliseconds);
        try
        {
            AddAccount(app, account, imap.Port, smtp);
            (int stored, bool complete, TimeSpan syncElapsed) = PerfServer.WaitForStoredMessages(app.ProfileDirectory, Messages, SyncQuiet, SyncTimeout);
            load.Observe();

            // 停頓是在它結束之後才記下的，再讓監測多取樣幾次才換標籤
            Thread.Sleep(1000);
            app.Control.Activity("after-sync");
            Thread.Sleep(Settle);
            ProcessTreeSample before = ProcessTreeSample.Of(app.Session.ProcessId);
            var idleWatch = Stopwatch.StartNew();
            Thread.Sleep(IdleWindow);
            idleWatch.Stop();
            ProcessTreeSample idle = ProcessTreeSample.Of(app.Session.ProcessId);
            PerfStats stats = app.Control.Stats();
            app.Control.Activity("after-sync-check");
            Assert.True(
                Wait.UntilTrue(() => app.Session.TryFindElement(WizardIds.Wizard, TimeSpan.Zero) is null, TimeSpan.FromSeconds(60)),
                "The wizard did not close after the account was added.");
            int connections = PerfServer.OpenConnections(imap.Port);

            (long Milliseconds, string Activity)[] stalls = PerfUi.Stalls(app.ReadLog());
            long[] syncStalls = [.. stalls.Where(stall => stall.Activity == "initial-sync").Select(stall => stall.Milliseconds)];
            PerfReport.Append(Evidence, new
            {
                check = "initial sync",
                environment = PerfReport.Environment(),
                load = load.ToRecord(),
                seededMessages = Messages,
                seedingSeconds = Math.Round(seeding.Elapsed.TotalSeconds, 1),
                storedMessages = stored,
                reachedAllMessages = complete,
                syncSeconds = Math.Round(syncElapsed.TotalSeconds, 1),
                thresholdMilliseconds = ThresholdMilliseconds,
                initialSyncStalls = new
                {
                    count = syncStalls.Length,
                    longestMilliseconds = syncStalls.Length == 0 ? 0 : syncStalls.Max(),
                    milliseconds = syncStalls,
                },
                afterSync = new
                {
                    tree = idle.ToRecord(),
                    inProcess = stats.ToRecord(),
                    idleSeconds = Math.Round(idleWatch.Elapsed.TotalSeconds, 1),
                    idleProcessorPercentOfOneCore = Math.Round(idle.ProcessorPercentSince(before, idleWatch.Elapsed), 2),
                    serverConnections = connections,
                },
                allStalls = stalls.Select(stall => new { milliseconds = stall.Milliseconds, activity = stall.Activity }),
            });

            Assert.True(stored > 0, "The initial sync stored no messages.");
            Assert.Equal(0, app.Session.Close());
        }
        catch
        {
            app.Session.TryCaptureDiagnosticScreenshot("initial-sync");
            throw;
        }
    }

    /// <summary>
    /// 以新增精靈的手動設定加入帳號；按下「新增」之前標記為填寫精靈，之後標記為初次同步。按下之後就回來，
    /// 不以輔助技術等精靈關閉：同步期間從外面查詢整棵樹會佔用介面執行緒而被算成同步的停頓，精靈是否關閉在同步之後才檢查。
    /// </summary>
    private static void AddAccount(PerfLaunch app, ImapTestAccount account, int imapPort, ScriptedSmtpServer smtp)
    {
        app.Control.Activity("account-setup");
        var wizard = new WizardAutomation(app.Session);
        app.Session.FindElement(WizardIds.EmptyStateAddAccount, TimeSpan.FromSeconds(30)).Patterns.Invoke.Pattern.Invoke();
        wizard.WaitForStep("Address");
        wizard.SetText(WizardIds.Address, account.UserName);
        wizard.SetText(WizardIds.DisplayName, "同步量測");
        wizard.Invoke(WizardIds.Next);
        wizard.WaitForStep("ManualSettings");
        wizard.SetServer("Incoming", MailAccountSetup.Loopback, imapPort);
        wizard.SetServer("Outgoing", smtp.Host, smtp.Port);
        wizard.SetText(WizardIds.Password, account.Password);
        app.Control.Activity("initial-sync");
        wizard.Invoke(WizardIds.Submit);
    }
}
