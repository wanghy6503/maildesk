using FlaUI.Core.AutomationElements;
using MailDesk.E2E.Tests.Harness;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;
using MailDesk.ProtocolTesting.Smtp;
using Microsoft.Data.Sqlite;

namespace MailDesk.E2E.Tests;

/// <summary>
/// 郵件操作的旅程，對真實的 IMAP 伺服器（Dovecot）：每日整理（自動標已讀、標為未讀、封存與移除後前進、
/// 短暫通知的復原、待同步到完成）與跨帳號批次（多選、批次面板、不可用的命令與原因、略過的數量與原因、復原）。
/// 每一步都直接以 IMAP 查詢伺服器上的結果。需要 Docker。
/// </summary>
/// <remarks>
/// 只使用 UI Automation 的樣式（叫用、選取、設定數值），不送出鍵盤或滑鼠輸入、不把視窗帶到前景；
/// 截圖只擷取受測視窗自己的畫面。需要鍵盤的路徑在 <see cref="OperationKeyboardTests"/>。
/// </remarks>
public sealed class OperationJourneyTests(AccountWizardDovecot dovecot) : IClassFixture<AccountWizardDovecot>
{
    private const string Undo = "復原";
    private const string PendingSync = "待同步";

    private static readonly TimeSpan SyncTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ServerTimeout = TimeSpan.FromSeconds(30);

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task J01_daily_tidying_marks_archives_and_undoes_with_the_results_on_the_server()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        TestMessage[] inbox = Messages("j01", "每日整理", account, 5);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.AppendAsync("INBOX", inbox, _cancellationToken);
        }

        // 清單由新到舊：五、四、三、二、一
        string second = Subject("每日整理", 2);
        string first = Subject("每日整理", 1);
        string fourth = Subject("每日整理", 4);
        string third = Subject("每日整理", 3);

        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        await using FaultProxy imap = FaultProxy.Start(dovecot.Server.Host, dovecot.Server.Port, ProxyProtocol.Imap);
        using AppSession session = AppSession.Launch(Options());
        var shell = new Shell(session);
        try
        {
            MailAccountSetup.Add(session, account, "整理", imap.Port, smtp);
            WaitForRows(shell, [.. Enumerable.Range(1, 5).Select(index => Subject("每日整理", index))]);

            // 1. 閱讀區顯示一個討論串 0.5 秒後自動標為已讀；不顯示通知、不加入復原
            OpenRow(shell, second);
            await WaitForServerAsync(account, "INBOX", state => ServerMailbox.IsSeen(state, Id("j01", 2)), "auto mark read");
            Assert.DoesNotContain("已讀", ToastText(session) ?? string.Empty, StringComparison.Ordinal);

            // 2. 標為未讀：送出明確的值；同一次顯示中不再自動標已讀
            InvokeCommand(session, "mail.markUnread");
            AssertToast(session, "已將 1 個討論串標為未讀", withUndo: true);
            await WaitForServerAsync(account, "INBOX", state => !ServerMailbox.IsSeen(state, Id("j01", 2)), "mark unread");
            (FolderState stillUnread, bool remarked) = await ServerMailbox.WaitForAsync(
                account, "INBOX", state => ServerMailbox.IsSeen(state, Id("j01", 2)), TimeSpan.FromSeconds(3), _cancellationToken);
            Assert.False(remarked, "The conversation was marked read again while it stayed on screen: " + ServerMailbox.Describe(stillUnread));

            // 3. 封存：通知帶「復原」
            InvokeCommand(session, "mail.archive");
            AutomationElement undo = AssertToast(session, "已封存 1 個討論串", withUndo: true)!;

            // 4. 短暫通知的「復原」：伺服器上回到收件匣（搬移已送出時以反向搬移，還沒送出時取消）。
            // 通知 5 秒後消失，期間每一次 UI Automation 查詢都要零點幾秒，所以確認通知之後立即按下；
            // 封存後列離開清單、選取前進到原位置之後的討論串，在步驟 5 檢查，這裡只確認復原後選取仍停在那裡
            undo.Patterns.Invoke.Pattern.Invoke();
            AssertToast(session, "已復原 1 個討論串的封存", withUndo: false);
            Assert.True(Wait.UntilTrue(() => RowNamed(shell, second) is not null, ServerTimeout), "The undone conversation did not come back to the list.");
            AssertSelectedAndShown(shell, first);
            await WaitForServerAsync(account, "INBOX", state => ServerMailbox.Contains(state, Id("j01", 2)), "undo archive: back in the inbox");
            await WaitForServerAsync(account, "Archive", state => !ServerMailbox.Contains(state, Id("j01", 2)), "undo archive: not in the archive");

            // 5. 再封存另一封並讓它送達：伺服器上移到封存資料夾，選取前進
            OpenRow(shell, fourth);
            InvokeCommand(session, "mail.archive");
            AssertToast(session, "已封存 1 個討論串", withUndo: true);
            Assert.True(Wait.UntilTrue(() => RowNamed(shell, fourth) is null, ServerTimeout), "The archived conversation stayed in the list.");
            AssertSelectedAndShown(shell, third);
            await WaitForServerAsync(account, "Archive", state => ServerMailbox.Contains(state, Id("j01", 4)), "archive: in the archive");
            await WaitForServerAsync(account, "INBOX", state => !ServerMailbox.Contains(state, Id("j01", 4)), "archive: out of the inbox");

            // 6. 待同步到完成：封存資料夾中的這一列在操作完成之後不再標示待同步
            NavigateTo(session, "封存");
            Assert.True(
                Wait.UntilTrue(() => RowNamed(shell, fourth) is { } row && !row.Name.Contains(PendingSync, StringComparison.Ordinal), SyncTimeout),
                "The archived conversation did not finish syncing: " + string.Join(" | ", shell.Rows().Select(row => row.Name)));
            shell.Capture("j01-archive-synced");

            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("j01");
            throw;
        }

        // 搬移以 MOVE 送出；整段沒有一般的 EXPUNGE
        string[] commands = [.. imap.Transcript.ClientCommands()];
        Assert.Contains(commands, command => command.StartsWith("UID MOVE", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(commands, command => command.Trim().Equals("EXPUNGE", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task J02_a_batch_across_accounts_explains_what_is_unavailable_skips_with_the_reason_and_undoes()
    {
        ImapTestAccount work = dovecot.Server.CreateAccount();
        ImapTestAccount home = dovecot.Server.CreateAccount();
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(work, _cancellationToken))
        {
            await seeder.AppendAsync("INBOX", Messages("j02w", "工作批次", work, 2), _cancellationToken);
        }

        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(home, _cancellationToken))
        {
            await seeder.AppendAsync("INBOX", Messages("j02h", "家裡批次", home, 2, hoursOffset: 10), _cancellationToken);
        }

        string work1 = Subject("工作批次", 1);
        string work2 = Subject("工作批次", 2);
        string home1 = Subject("家裡批次", 1);
        string home2 = Subject("家裡批次", 2);

        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        using AppSession setup = AppSession.Launch(Options());
        try
        {
            // 精靈關閉後清單顯示新帳號的收件匣，所以每新增一個帳號就等它的郵件出現
            var setupShell = new Shell(setup);
            MailAccountSetup.Add(setup, work, "工作", dovecot.Server.Port, smtp);
            WaitForRows(setupShell, [work1, work2]);
            MailAccountSetup.Add(setup, home, "家裡", dovecot.Server.Port, smtp, first: false);
            WaitForRows(setupShell, [home1, home2]);
            Assert.Equal(0, setup.Close());
        }
        catch
        {
            setup.TryCaptureDiagnosticScreenshot("j02-setup");
            throw;
        }

        // 停用「家裡」：郵件仍然顯示，但不能操作；停用帳號的介面在設定中心完成之前，直接寫入郵件資料庫
        DisableAccount(setup.ProfileDirectory, home.UserName);

        using AppSession session = setup.Relaunch(Options());
        var shell = new Shell(session);
        try
        {
            WaitForRows(shell, [work1, work2, home1, home2]);

            // 1. 跨帳號多選：批次面板顯示數量與帳號數
            Toggle(shell, work1);
            Toggle(shell, home1);
            AutomationElement batch = session.FindElement(ShellIds.ReadingBatch);
            Assert.True(Wait.UntilTrue(() => HasText(batch, "已選取 2 個討論串") && HasText(batch, "來自 2 個帳號"), ServerTimeout), "The batch panel did not show the count and the accounts.");

            // 2. 移動與標籤不可用：命令列與批次面板說明同一個原因
            Assert.Equal("請先只選取同一個帳號的郵件", Reason(session.FindElement("mail.move")));
            Assert.Equal("請先只選取同一個帳號的郵件", Reason(Within(batch, "mail.move")));
            Assert.Equal("選取的郵件都不屬於使用標籤的帳號", Reason(Within(batch, "mail.label")));
            Assert.Null(Reason(Within(batch, "mail.archive")));
            shell.Capture("j02-batch");

            // 3. 封存：可以操作的帳號處理，停用的帳號略過並說明原因；立即以通知的「復原」還原
            Within(batch, "mail.archive").Patterns.Invoke.Pattern.Invoke();
            AssertToast(session, "已封存 1 個討論串；略過 1 個：帳號目前無法操作", withUndo: true);
            session.FindElement("Toast.Action").Patterns.Invoke.Pattern.Invoke();
            AssertToast(session, "已復原 1 個討論串的封存", withUndo: false);
            await WaitForServerAsync(work, "INBOX", state => ServerMailbox.Contains(state, Id("j02w", 1)), "undo: back in the work inbox");
            await WaitForServerAsync(work, "Archive", state => !ServerMailbox.Contains(state, Id("j02w", 1)), "undo: not in the work archive");

            // 4. 只剩停用帳號的討論串：郵件操作不可用，原因是帳號的狀態
            Assert.True(Wait.UntilTrue(() => SelectedNames(shell) is [var only] && only.Contains(home1, StringComparison.Ordinal), ServerTimeout), "Selection: " + string.Join(" | ", SelectedNames(shell)));
            Assert.True(
                Wait.UntilTrue(() => Reason(session.FindElement("mail.archive")) == "選取的郵件所屬的帳號都已停用", ServerTimeout),
                "Archive reason: " + Reason(session.FindElement("mail.archive")));

            // 5. 再一次跨帳號封存並讓它送達：伺服器上只有可以操作的帳號改變
            Toggle(shell, home1);
            Toggle(shell, work2);
            Toggle(shell, home2);
            InvokeCommand(session, "mail.archive");
            AssertToast(session, "已封存 1 個討論串；略過 1 個：帳號目前無法操作", withUndo: true);
            await WaitForServerAsync(work, "Archive", state => ServerMailbox.Contains(state, Id("j02w", 2)), "archive: in the work archive");
            await WaitForServerAsync(work, "INBOX", state => !ServerMailbox.Contains(state, Id("j02w", 2)), "archive: out of the work inbox");
            FolderState homeInbox = await ServerMailbox.ReadAsync(home, "INBOX", _cancellationToken);
            FolderState homeArchive = await ServerMailbox.ReadAsync(home, "Archive", _cancellationToken);
            Assert.True(ServerMailbox.Contains(homeInbox, Id("j02h", 1)) && ServerMailbox.Contains(homeInbox, Id("j02h", 2)), "Home inbox: " + ServerMailbox.Describe(homeInbox));
            Assert.Empty(homeArchive.Messages);
            Assert.NotNull(RowNamed(shell, home2));
            shell.Capture("j02-after");

            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("j02");
            throw;
        }
    }

    internal static AppLaunchOptions Options() => new()
    {
        Theme = AppTheme.Light,
        PrepareProfile = ProfileSettings.InChinese().Window(20, 20, 1440, 900).Prepare,
    };

    internal static string Subject(string stem, int index) => $"{stem} {index}";

    internal static string Id(string prefix, int index) => $"{prefix}-{index}@example.com";

    /// <summary>收件匣的郵件：編號越大越新，全部未讀，Message-ID 依前綴與編號。</summary>
    internal static TestMessage[] Messages(string prefix, string stem, ImapTestAccount account, int count, int hoursOffset = 0)
    {
        DateTimeOffset now = DateTimeOffset.Now;
        return
        [
            .. Enumerable.Range(1, count).Select(index => new TestMessageBuilder(index + 100)
                .WithSubject(Subject(stem, index))
                .WithFrom("同事" + index, $"colleague{index}@example.org")
                .WithTo("收件者", account.UserName)
                .WithMessageId(Id(prefix, index))
                .WithTextBody("內文 " + index)
                .WithDate(now.AddHours(-hoursOffset - 10 + index))
                .Build()),
        ];
    }

    internal static void WaitForRows(Shell shell, IReadOnlyList<string> subjects) =>
        Assert.True(
            Wait.UntilTrue(() => subjects.All(subject => RowNamed(shell, subject) is not null), SyncTimeout),
            "List rows: " + string.Join(" | ", shell.Rows().Select(row => row.Name)));

    internal static AutomationElement? RowNamed(Shell shell, string subject) =>
        shell.Rows().FirstOrDefault(row => row.Name.Contains(subject, StringComparison.Ordinal));

    /// <summary>叫用一列：只選取它並開啟，等閱讀區顯示它。</summary>
    internal static void OpenRow(Shell shell, string subject)
    {
        AutomationElement row = RowNamed(shell, subject) ?? throw new InvalidOperationException($"'{subject}' is not in the list.");
        row.Patterns.Invoke.Pattern.Invoke();
        AutomationElement shown = shell.Session.FindElement(ShellIds.ReadingSubject);
        Assert.True(Wait.UntilTrue(() => shown.Name == subject, ServerTimeout), $"The reading pane showed '{shown.Name}' instead of '{subject}'.");
    }

    /// <summary>以輔助技術的選取切換一列（Ctrl 加點擊、勾選方塊）。</summary>
    internal static void Toggle(Shell shell, string subject)
    {
        AutomationElement row = RowNamed(shell, subject) ?? throw new InvalidOperationException($"'{subject}' is not in the list.");
        if (row.Patterns.SelectionItem.Pattern.IsSelected.Value)
        {
            row.Patterns.SelectionItem.Pattern.RemoveFromSelection();
        }
        else
        {
            row.Patterns.SelectionItem.Pattern.AddToSelection();
        }
    }

    internal static string[] SelectedNames(Shell shell) =>
        [.. shell.Rows().Where(row => row.Patterns.SelectionItem.Pattern.IsSelected.Value).Select(row => row.Name)];

    /// <summary>選取只有這一列，而且閱讀區顯示它。</summary>
    internal static void AssertSelectedAndShown(Shell shell, string subject)
    {
        AutomationElement shown = shell.Session.FindElement(ShellIds.ReadingSubject);
        Assert.True(
            Wait.UntilTrue(() => shown.Name == subject && SelectedNames(shell) is [var only] && only.Contains(subject, StringComparison.Ordinal), ServerTimeout),
            $"Expected only '{subject}' to be selected and shown; shown '{shown.Name}', selected: {string.Join(" | ", SelectedNames(shell))}");
    }

    /// <summary>叫用命令列上的命令按鈕；命令的識別字就是按鈕的自動化識別碼。</summary>
    internal static void InvokeCommand(AppSession session, string commandId) =>
        session.FindElement(commandId).Patterns.Invoke.Pattern.Invoke();

    internal static string? ToastText(AppSession session) => session.TryFindElement(ShellIds.Toast, TimeSpan.FromMilliseconds(300))?.Name;

    /// <summary>等通知出現並檢查它有沒有「復原」；回傳找到的「復原」按鈕（沒有時為 <see langword="null"/>），讓呼叫端不必再查詢一次。</summary>
    internal static AutomationElement? AssertToast(AppSession session, string message, bool withUndo)
    {
        // 記下等待期間出現過的每則通知與通知列，失敗時才知道實際顯示了什麼
        var seen = new List<string>();
        bool shown = Wait.UntilTrue(
            () =>
            {
                string? text = ToastText(session);
                if (text is { Length: > 0 } && !seen.Contains(text))
                {
                    seen.Add(text);
                }

                return text == message;
            },
            ServerTimeout);
        // 通知列的文字只在失敗時讀取：讀取它是一次完整的 UI Automation 查詢，成功時白白吃掉通知顯示時間的一部分
        if (!shown)
        {
            Assert.Fail($"The notice '{message}' did not appear; notices seen: [{string.Join(" | ", seen)}]; notification bar: [{NotificationText(session)}].");
        }

        AutomationElement? action = session.TryFindElement("Toast.Action", TimeSpan.FromMilliseconds(500));
        bool hasUndo = action is not null && !action.Properties.IsOffscreen.ValueOrDefault && action.Name == Undo;
        Assert.True(withUndo == hasUndo, $"The notice '{message}' {(withUndo ? "had no" : "had an")} undo button.");
        return action;
    }

    private static string NotificationText(AppSession session) =>
        session.TryFindElement(ShellIds.Notifications, TimeSpan.FromMilliseconds(300)) is { } bar
            ? string.Join(" ", bar.FindAllDescendants().Select(element => element.Properties.Name.ValueOrDefault).Where(name => !string.IsNullOrWhiteSpace(name)))
            : string.Empty;

    /// <summary>叫用資料夾窗格中標籤是 <paramref name="name"/> 的項目；有未讀時輔助名稱在標籤之後加上數量。</summary>
    internal static void NavigateTo(AppSession session, string name)
    {
        AutomationElement folders = session.FindElement(ShellIds.FolderPane);
        AutomationElement item = Wait.Until(
            () => folders.FindAllDescendants(condition => condition.ByClassName("NavItem"))
                .FirstOrDefault(element => element.Name == name || element.Name.StartsWith(name + "，", StringComparison.Ordinal) || element.Name.StartsWith(name + " ", StringComparison.Ordinal)),
            ServerTimeout) ?? throw new InvalidOperationException($"The folder pane has no item named '{name}'.");
        item.Patterns.Invoke.Pattern.Invoke();
        Assert.True(
            Wait.UntilTrue(() => session.FindElement(ShellIds.ListTitle).Name.Contains(name, StringComparison.Ordinal), ServerTimeout),
            $"The list did not switch to '{name}'.");
    }

    private static string? Reason(AutomationElement element) =>
        element.Properties.HelpText.ValueOrDefault is { Length: > 0 } text ? text : null;

    private static AutomationElement Within(AutomationElement parent, string automationId) =>
        Wait.Until(() => parent.FindFirstDescendant(condition => condition.ByAutomationId(automationId)), ServerTimeout)
        ?? throw new InvalidOperationException($"No '{automationId}' inside '{parent.Properties.AutomationId.ValueOrDefault}'.");

    /// <summary>
    /// 元素之下有沒有這段文字。元件範本中的文字在控制項檢視中沒有名稱，所以走原始檢視。
    /// </summary>
    private static bool HasText(AutomationElement parent, string text)
    {
        var walker = parent.Automation.TreeWalkerFactory.GetRawViewWalker();
        var pending = new Stack<AutomationElement>([parent]);
        while (pending.TryPop(out AutomationElement? node))
        {
            if (node.Properties.Name.ValueOrDefault == text)
            {
                return true;
            }

            for (AutomationElement? child = walker.GetFirstChild(node); child is not null; child = walker.GetNextSibling(child))
            {
                pending.Push(child);
            }
        }

        return false;
    }

    private static void DisableAccount(string profileDirectory, string address)
    {
        using (var connection = new SqliteConnection($"Data Source={Path.Combine(profileDirectory, "mail.db")}"))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE account SET enabled = 0 WHERE address = $address";
            command.Parameters.AddWithValue("$address", address);
            Assert.Equal(1, command.ExecuteNonQuery());
        }

        SqliteConnection.ClearAllPools();
    }

    private async Task WaitForServerAsync(ImapTestAccount account, string folder, Func<FolderState, bool> condition, string step)
    {
        (FolderState state, bool satisfied) = await ServerMailbox.WaitForAsync(account, folder, condition, ServerTimeout, _cancellationToken);
        Assert.True(satisfied, $"The server did not reach the expected state ({step}) in {folder}: {ServerMailbox.Describe(state)}");
    }
}
