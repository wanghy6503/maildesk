using System.Runtime.CompilerServices;
using FlaUI.Core.AutomationElements;
using MailDesk.E2E.Tests.Harness;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Proxy;
using MailDesk.ProtocolTesting.Smtp;
using MailKit;

namespace MailDesk.E2E.Tests;

/// <summary>
/// 還沒送到伺服器的變更與失敗的變更，對真實的 IMAP 伺服器（Dovecot）：離線時狀態列說明有變更等待送出、
/// 清單列與閱讀區標頭出現待同步圖示，恢復後送出而它們消失；失敗時標題列的需要處理出現，
/// 閱讀區的行內通知可以重試，活動明細說明不能重試的原因並可以放棄。每一步都以 IMAP 查詢伺服器上的結果。需要 Docker。
/// </summary>
/// <remarks>
/// 連線以代理在送出命令之前切斷，帳號因此離線並依退避重新連線；失敗以「變更排入之後伺服器才改變」造成。
/// 只使用 UI Automation 的樣式，不送出鍵盤或滑鼠輸入、不把視窗帶到前景；截圖只擷取受測視窗自己的畫面。
/// </remarks>
public sealed class ActivityJourneyTests(AccountWizardDovecot dovecot) : IClassFixture<AccountWizardDovecot>
{
    private const string Project = "專案";
    private const string NotSent = "這個變更還沒有送到伺服器";

    /// <summary>離線之後重新連線要等帳號的退避（從 5 秒起倍增），所以比一般的伺服器等待長。</summary>
    private static readonly TimeSpan ReconnectTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_change_made_offline_waits_with_a_status_bar_count_and_pending_icons_and_is_sent_after_reconnecting()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.AppendAsync("INBOX", OperationJourneyTests.Messages("offline", "離線變更", account, 2), _cancellationToken);
        }

        string second = OperationJourneyTests.Subject("離線變更", 2);

        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        await using FaultProxy imap = FaultProxy.Start(dovecot.Server.Host, dovecot.Server.Port, ProxyProtocol.Imap);
        using AppSession session = AppSession.Launch(Options());
        var shell = new Shell(session);
        try
        {
            MailAccountSetup.Add(session, account, "離線", imap.Port, smtp);
            OperationJourneyTests.WaitForRows(shell, [second]);
            OperationJourneyTests.OpenRow(shell, second);

            // 1. 連線在送出旗標之前被切斷：帳號離線，狀態列說明有一個變更等待送出
            var cutting = new StrongBox<bool>(true);
            ProxyRule cut = imap.AddRule(CutWhile(cutting, "UID STORE"));
            OperationJourneyTests.InvokeCommand(session, "mail.toggleStar");
            await cut.Fired.WaitAsync(Timeout, _cancellationToken);
            AssertStatus(session, "1 個變更等待送出");

            // 2. 建立 3 秒之後仍未送出：清單列與閱讀區標頭顯示待同步，說明含帳號的狀態
            Assert.True(
                Wait.UntilTrue(() => OperationJourneyTests.RowNamed(shell, second)?.Name.Contains(NotSent, StringComparison.Ordinal) == true, Timeout),
                "The row did not show that its change is not sent: " + OperationJourneyTests.RowNamed(shell, second)?.Name);
            AutomationElement icon = session.FindElement("MailDesk.ReadingPane.PendingSync", Timeout);
            Assert.Contains(NotSent, icon.Name, StringComparison.Ordinal);
            shell.Capture("activity-offline");

            // 3. 活動明細列出等待中的變更，沒有重試與放棄
            session.FindElement("StatusBar.Status").Patterns.Invoke.Pattern.Invoke();
            AutomationElement batch = session.FindElement("MailDesk.Activity.Batch", Timeout);
            Assert.Contains("加上星號", batch.Name, StringComparison.Ordinal);
            Assert.Null(batch.FindFirstDescendant(condition => condition.ByAutomationId("MailDesk.Activity.Retry")));
            shell.Capture("activity-panel-pending", "ActivityPanel", reopen: () => session.FindElement("StatusBar.Status").Patterns.Invoke.Pattern.Invoke());
            CloseActivityPanel(session);

            // 4. 恢復連線：變更自動送出，狀態列與兩個圖示都消失
            Volatile.Write(ref cutting.Value, false);
            await WaitForServerAsync(account, "INBOX", state => IsFlagged(state, OperationJourneyTests.Id("offline", 2)), "flagged after reconnecting", ReconnectTimeout);
            Assert.True(
                Wait.UntilTrue(() => !session.FindElement("StatusBar.Status").Name.Contains("等待送出", StringComparison.Ordinal), Timeout),
                "The status bar still shows changes waiting: " + session.FindElement("StatusBar.Status").Name);
            Assert.True(
                Wait.UntilTrue(() => OperationJourneyTests.RowNamed(shell, second)?.Name.Contains(NotSent, StringComparison.Ordinal) == false, Timeout),
                "The row still shows that its change is not sent.");
            Assert.True(
                Wait.UntilTrue(() => session.TryFindElement("MailDesk.ReadingPane.PendingSync", TimeSpan.FromMilliseconds(200)) is null, Timeout),
                "The reading pane header still shows the pending icon.");

            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("activity-offline");
            throw;
        }

        Assert.DoesNotContain(imap.Transcript.ClientCommands(), command => command.Trim().Equals("EXPUNGE", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Failed_changes_raise_attention_the_reading_pane_retries_and_the_activity_list_explains_and_abandons()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.CreateFolderAsync(Project, _cancellationToken);
            await seeder.AppendAsync(Project, OperationJourneyTests.Messages("failed", "失敗變更", account, 2), _cancellationToken);
        }

        string first = OperationJourneyTests.Subject("失敗變更", 1);
        string second = OperationJourneyTests.Subject("失敗變更", 2);

        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        await using FaultProxy imap = FaultProxy.Start(dovecot.Server.Host, dovecot.Server.Port, ProxyProtocol.Imap);
        using AppSession session = AppSession.Launch(Options());
        var shell = new Shell(session);
        try
        {
            MailAccountSetup.Add(session, account, "失敗", imap.Port, smtp);
            OperationJourneyTests.NavigateTo(session, Project);
            OperationJourneyTests.WaitForRows(shell, [first, second]);
            OperationJourneyTests.OpenRow(shell, second);

            // 1. 星號排入之後資料夾在伺服器上被重建：恢復連線後失敗，標題列出現需要處理
            var cuttingStore = new StrongBox<bool>(true);
            ProxyRule storeCut = imap.AddRule(CutWhile(cuttingStore, "UID STORE"));
            OperationJourneyTests.InvokeCommand(session, "mail.toggleStar");
            await storeCut.Fired.WaitAsync(Timeout, _cancellationToken);
            AssertStatus(session, "1 個變更等待送出");
            await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
            {
                await seeder.ForceUidValidityChangeAsync(Project, _cancellationToken);
            }

            Volatile.Write(ref cuttingStore.Value, false);
            Assert.True(
                Wait.UntilTrue(() => session.TryFindElement(ShellIds.Attention, TimeSpan.FromMilliseconds(200)) is not null, ReconnectTimeout),
                "The failed change did not raise attention.");

            // 2. 閱讀區的行內通知說明動作與原因；重試之後在新的資料夾中完成，通知與需要處理消失
            if (session.FindElement(ShellIds.ReadingSubject).Name != second)
            {
                OperationJourneyTests.OpenRow(shell, second);
            }

            AutomationElement notice = session.FindElement("MailDesk.ReadingPane.ActivityNotice", Timeout);
            Assert.True(
                Wait.UntilTrue(() => notice.Name.Contains("加上星號", StringComparison.Ordinal) && notice.Name.Contains("資料夾在伺服器上被重建", StringComparison.Ordinal), Timeout),
                "The inline notice did not explain the failure: " + notice.Name);
            shell.Capture("activity-reading-notice");
            Within(notice, "MailDesk.ActivityNotice.Retry").Patterns.Invoke.Pattern.Invoke();
            await WaitForServerAsync(account, Project, state => IsFlagged(state, OperationJourneyTests.Id("failed", 2)), "flagged after retrying", Timeout);
            Assert.True(
                Wait.UntilTrue(() => session.TryFindElement("MailDesk.ReadingPane.ActivityNotice", TimeSpan.FromMilliseconds(200)) is null, Timeout),
                "The inline notice stayed after the retry completed.");
            Assert.True(
                Wait.UntilTrue(() => session.TryFindElement(ShellIds.Attention, TimeSpan.FromMilliseconds(200)) is null, Timeout),
                "Attention stayed after the retry completed.");

            // 3. 封存排入之後伺服器不再宣告 MOVE 與 UIDPLUS：失敗而且不能重試
            OperationJourneyTests.OpenRow(shell, first);
            var cuttingMove = new StrongBox<bool>(true);
            ProxyRule moveCut = imap.AddRule(CutWhile(cuttingMove, "UID MOVE"));
            OperationJourneyTests.InvokeCommand(session, "mail.archive");
            await moveCut.Fired.WaitAsync(Timeout, _cancellationToken);
            imap.HideCapabilities("MOVE", "UIDPLUS");
            Volatile.Write(ref cuttingMove.Value, false);
            AutomationElement attention = Wait.Until(() => session.TryFindElement(ShellIds.Attention, TimeSpan.FromMilliseconds(200)), ReconnectTimeout)
                ?? throw new InvalidOperationException("The unsupported change did not raise attention.");

            // 4. 從需要處理中心打開活動明細：失敗的一列說明原因；重試說明為什麼不能，放棄之後郵件回到資料夾
            OpenActivityFromAttention(session, attention);
            AutomationElement batch = session.FindElement("MailDesk.Activity.Batch", Timeout);
            Assert.Contains("封存", batch.Name, StringComparison.Ordinal);
            Assert.Contains("伺服器沒有安全完成這個變更所需的功能", batch.Name, StringComparison.Ordinal);
            AutomationElement retry = Within(batch, "MailDesk.Activity.Retry");
            Assert.Equal("這個變更不能重試；放棄它，或在伺服器上處理之後重做一次。", retry.Properties.HelpText.ValueOrDefault);
            shell.Capture("activity-panel-failed", "ActivityPanel", reopen: () => OpenActivityFromAttention(session, attention));
            retry.Patterns.Invoke.Pattern.Invoke();
            OperationJourneyTests.AssertToast(session, "這個變更不能重試；放棄它，或在伺服器上處理之後重做一次。", withUndo: false);

            batch = session.FindElement("MailDesk.Activity.Batch", Timeout);
            Within(batch, "MailDesk.Activity.Abandon").Patterns.Invoke.Pattern.Invoke();
            Assert.True(
                Wait.UntilTrue(() => session.TryFindElement("MailDesk.Activity.Batch", TimeSpan.FromMilliseconds(200)) is null, Timeout),
                "The abandoned change stayed in the activity list.");
            CloseActivityPanel(session);
            Assert.True(
                Wait.UntilTrue(() => session.TryFindElement(ShellIds.Attention, TimeSpan.FromMilliseconds(200)) is null, Timeout),
                "Attention stayed after abandoning.");
            Assert.True(
                Wait.UntilTrue(() => OperationJourneyTests.RowNamed(shell, first) is not null, Timeout),
                "The abandoned archive did not bring the conversation back to the folder.");

            FolderState folder = await ServerMailbox.ReadAsync(account, Project, _cancellationToken);
            FolderState archive = await ServerMailbox.ReadAsync(account, "Archive", _cancellationToken);
            Assert.True(ServerMailbox.Contains(folder, OperationJourneyTests.Id("failed", 1)), "Folder: " + ServerMailbox.Describe(folder));
            Assert.Empty(archive.Messages);

            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("activity-failed");
            throw;
        }

        string[] commands = [.. imap.Transcript.ClientCommands()];
        Assert.DoesNotContain(commands, command => command.Trim().Equals("EXPUNGE", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(commands, command => command.StartsWith("UID EXPUNGE", StringComparison.OrdinalIgnoreCase));
    }

    private static AppLaunchOptions Options() => new()
    {
        Theme = AppTheme.Light,
        PrepareProfile = ProfileSettings.InChinese().ManualMarkRead().Window(20, 20, 1440, 900).Prepare,
    };

    /// <summary>開關為真的期間，每一次這個命令都在送到伺服器之前被切斷。</summary>
    private static ProxyRule CutWhile(StrongBox<bool> cutting, string command) =>
        new(text => Volatile.Read(ref cutting.Value) && text.StartsWith(command, StringComparison.OrdinalIgnoreCase), ProxyAction.CutBeforeCommand)
        {
            Repeat = true,
        };

    private static AutomationElement Within(AutomationElement parent, string automationId) =>
        Wait.Until(() => parent.FindFirstDescendant(condition => condition.ByAutomationId(automationId)), Timeout)
        ?? throw new InvalidOperationException($"No '{automationId}' inside '{parent.Name}'.");

    private static bool IsFlagged(FolderState state, string messageId) =>
        ServerMailbox.Find(state, messageId) is { } message && message.Flags.HasFlag(MessageFlags.Flagged);

    private static void AssertStatus(AppSession session, string text) =>
        Assert.True(
            Wait.UntilTrue(() => session.FindElement("StatusBar.Status").Name == text, Timeout),
            $"The status bar showed '{session.FindElement("StatusBar.Status").Name}' instead of '{text}'.");

    /// <summary>狀態按鈕是開關；面板還開著時再按一次收起它（彈出層可能已經自行收起，這時不再按）。</summary>
    private static void CloseActivityPanel(AppSession session)
    {
        if (session.TryFindElement("ActivityPanel", TimeSpan.FromMilliseconds(300)) is not null)
        {
            session.FindElement("StatusBar.Status").Patterns.Invoke.Pattern.Invoke();
        }
    }

    /// <summary>標題列的數量開啟需要處理中心；失敗的變更那一列的主要動作打開活動明細。</summary>
    private static void OpenActivityFromAttention(AppSession session, AutomationElement attention)
    {
        attention.Patterns.Invoke.Pattern.Invoke();
        AutomationElement list = session.FindElement("MailDesk.AttentionCenter.List", Timeout);
        AutomationElement action = Wait.Until(
            () => list.FindAllDescendants(condition => condition.ByAutomationId("MailDesk.AttentionCenter.Action"))
                .FirstOrDefault(candidate => candidate.Name.StartsWith("開啟活動明細", StringComparison.Ordinal)),
            Timeout) ?? throw new InvalidOperationException("The center does not list the failed change.");
        action.Patterns.Invoke.Pattern.Invoke();
    }

    private async Task WaitForServerAsync(ImapTestAccount account, string folder, Func<FolderState, bool> condition, string step, TimeSpan timeout)
    {
        (FolderState state, bool satisfied) = await ServerMailbox.WaitForAsync(account, folder, condition, timeout, _cancellationToken);
        Assert.True(satisfied, $"The server did not reach the expected state ({step}) in {folder}: {ServerMailbox.Describe(state)}");
    }
}
