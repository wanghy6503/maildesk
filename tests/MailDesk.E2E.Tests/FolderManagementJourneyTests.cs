using System.Runtime.CompilerServices;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using MailDesk.E2E.Tests.Harness;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Proxy;
using MailDesk.ProtocolTesting.Smtp;
using MailKit;

namespace MailDesk.E2E.Tests;

/// <summary>
/// 資料夾與標籤管理，對真實的 IMAP 伺服器（Dovecot，階層分隔字元是 <c>/</c>）：資料夾窗格的右鍵選單與快捷鍵建立、
/// 重新命名、刪除資料夾，清空垃圾桶、全部標為已讀與復原、指定用途（之後的同步不覆蓋），以及移動選擇器的「建立並移動」。
/// 每一步都直接以 IMAP 查詢伺服器上的結果。需要 Docker。
/// </summary>
/// <remarks>
/// 右鍵選單鍵、F2、Delete 與 Ctrl+Shift+E 需要真正的鍵盤輸入與前景，在有人使用的桌面上會打斷對方，
/// 所以這兩個旅程標為明確執行（<c>--explicit only</c>）：只在開始時要求一次前景，每送出一個按鍵之前都確認前景仍然是受測視窗，
/// 不是時立刻停止並標為無法驗證。移動選擇器的旅程只使用 UI Automation 的樣式，不送出按鍵、不把視窗帶到前景。
/// </remarks>
public sealed class FolderManagementJourneyTests(AccountWizardDovecot dovecot) : IClassFixture<AccountWizardDovecot>
{
    private const string ItemMenu = "MailDesk.FolderPane.ItemMenu";
    private const string NameDialog = "MailDesk.FolderName";
    private const string NameBox = "MailDesk.FolderName.Name";
    private const string RoleDialog = "MailDesk.FolderRole";

    private static readonly TimeSpan ForegroundTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>離線之後重新連線要等帳號的退避（從 5 秒起倍增），所以比一般的伺服器等待長。</summary>
    private static readonly TimeSpan ReconnectTimeout = TimeSpan.FromSeconds(90);

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact(Explicit = true)]
    public async Task Folders_are_created_renamed_and_deleted_from_the_folder_pane_by_keyboard_with_the_results_on_the_server()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.AppendAsync("INBOX", OperationJourneyTests.Messages("folders", "資料夾管理", account, 1), _cancellationToken);
        }

        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        await using FaultProxy imap = FaultProxy.Start(dovecot.Server.Host, dovecot.Server.Port, ProxyProtocol.Imap);
        using AppSession session = AppSession.Launch(Options());
        var shell = new Shell(session);
        try
        {
            MailAccountSetup.Add(session, account, "管理", imap.Port, smtp);
            OperationJourneyTests.WaitForRows(shell, [OperationJourneyTests.Subject("資料夾管理", 1)]);
            WaitForItem(session, "收件匣");
            RequireForeground(session);

            // 1. 帳號節點的右鍵選單的資料夾命令只有「新增資料夾」（另外是帳號的寄件身分與中文顯示）；在帳號節點上建立的是最上層的資料夾
            AutomationElement menu = OpenMenu(session, "管理");
            Assert.Equal(["folder.create", "MailDesk.FolderPane.ManageIdentities", "MailDesk.FolderPane.ChineseDisplay"], MenuCommands(menu));
            shell.Capture("folder-account-menu", ItemMenu);
            InvokeMenuItem(menu, "folder.create");
            AssertNameDialog(session, "新增資料夾", "位置：管理 的最上層");
            session.FindElement(NameBox).Patterns.Value.Pattern.SetValue("專案");
            session.FindElement("MailDesk.FolderName.Submit").Patterns.Invoke.Pattern.Invoke();
            WaitForNameDialogToClose(session);
            OperationJourneyTests.AssertToast(session, "已建立資料夾「專案」", withUndo: false);
            await WaitForFolderAsync(account, "專案", exists: true, "create at the top level");
            WaitForItem(session, "專案");

            // 2. Ctrl+Shift+E 在焦點所在的資料夾之下建立子資料夾
            Focus(session, "專案");
            KeyboardInput.PressChord(session.MainWindowHandle, KeyboardInput.Control, KeyboardInput.Shift, KeyboardInput.E);
            AssertNameDialog(session, "新增資料夾", "位置：專案 之下");
            session.FindElement(NameBox).Patterns.Value.Pattern.SetValue("子項");
            session.FindElement("MailDesk.FolderName.Submit").Patterns.Invoke.Pattern.Invoke();
            WaitForNameDialogToClose(session);
            OperationJourneyTests.AssertToast(session, "已建立資料夾「子項」", withUndo: false);
            await WaitForFolderAsync(account, "專案/子項", exists: true, "create under a folder");
            Expand(session, "專案");
            WaitForItem(session, "子項");

            // 3. F2 重新命名：輸入框取得焦點並選取目前的名稱，直接輸入新名稱、Enter 送出；子資料夾一起改名
            Focus(session, "專案");
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.F2);
            AssertNameDialog(session, "重新命名資料夾", "目前的名稱：專案");
            Assert.True(
                Wait.UntilTrue(() => session.FocusedElement()?.Properties.AutomationId.ValueOrDefault == NameBox, Timeout),
                "The name box did not get the keyboard focus.");
            shell.Capture("folder-rename", NameDialog);
            KeyboardInput.TypeText(session.MainWindowHandle, "計畫");
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Enter);
            WaitForNameDialogToClose(session);
            OperationJourneyTests.AssertToast(session, "已重新命名為「計畫」", withUndo: false);
            await WaitForFolderAsync(account, "計畫", exists: true, "renamed");
            await WaitForFolderAsync(account, "計畫/子項", exists: true, "the child follows the rename");
            await WaitForFolderAsync(account, "專案", exists: false, "the old name is gone");
            Assert.True(Wait.UntilTrue(() => FindItem(session, "專案") is null, Timeout), "The old name stayed in the folder pane: " + ItemNames(session));
            Expand(session, "計畫");
            WaitForItem(session, "子項");

            // 4. 有子資料夾時 Delete 不開確認，只說明原因；伺服器不變
            Focus(session, "計畫");
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Delete);
            OperationJourneyTests.AssertToast(session, "請先刪除或移走其中的子資料夾", withUndo: false);
            Assert.Null(session.TryFindElement("Dialog", TimeSpan.FromSeconds(1)));
            await WaitForFolderAsync(account, "計畫", exists: true, "not deleted while it has a child");

            // 5. 刪除先確認：預設按鈕是取消（Enter 不刪除），主要按鈕說明結果
            Focus(session, "子項");
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Delete);
            AutomationElement dialog = session.FindElement("Dialog", Timeout);
            Assert.Equal("刪除資料夾「子項」？", dialog.Name);
            Assert.Equal("刪除資料夾與其中的郵件", session.FindElement("Dialog.Primary").Name);
            Assert.Contains("無法復原", dialog.Properties.HelpText.ValueOrDefault ?? string.Empty, StringComparison.Ordinal);
            Assert.True(
                Wait.UntilTrue(() => session.FocusedElement()?.Properties.AutomationId.ValueOrDefault == "Dialog.Cancel", Timeout),
                "The default button of the delete confirmation was not cancel; focus: " + session.FocusedElement()?.Properties.AutomationId.ValueOrDefault);
            shell.Capture("folder-delete-confirmation");
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Enter);
            Assert.True(Wait.UntilTrue(() => session.TryFindElement("Dialog", TimeSpan.FromMilliseconds(200)) is null, Timeout), "The confirmation stayed open after Enter.");
            await AssertFolderStaysAsync(account, "計畫/子項", "Enter on the default button deleted the folder");

            // 6. 確認之後刪除：伺服器上的資料夾消失，資料夾窗格隨之更新
            Focus(session, "子項");
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Delete);
            session.FindElement("Dialog.Primary", Timeout).Patterns.Invoke.Pattern.Invoke();
            OperationJourneyTests.AssertToast(session, "已刪除資料夾「子項」", withUndo: false);
            await WaitForFolderAsync(account, "計畫/子項", exists: false, "deleted");
            Assert.True(Wait.UntilTrue(() => FindItem(session, "子項") is null, Timeout), "The deleted folder stayed in the folder pane: " + ItemNames(session));
            await WaitForFolderAsync(account, "計畫", exists: true, "the parent stays");

            Assert.Equal(0, session.Close());
        }
        catch (ForegroundLostException exception)
        {
            Assert.Skip($"Not verified: {exception.Message}");
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("folder-management");
            throw;
        }

        // 建立兩次、重新命名一次；取消的那一次沒有送出刪除
        string[] commands = [.. imap.Transcript.ClientCommands()];
        Assert.Equal(2, commands.Count(command => command.StartsWith("CREATE ", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(1, commands.Count(command => command.StartsWith("RENAME ", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(1, commands.Count(command => command.StartsWith("DELETE ", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact(Explicit = true)]
    public async Task Trash_is_emptied_mail_is_marked_read_and_undone_and_a_chosen_role_survives_the_next_sync()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.CreateFolderAsync("收據", _cancellationToken);
            await seeder.AppendAsync("INBOX", OperationJourneyTests.Messages("tidy", "整理資料夾", account, 3), _cancellationToken);
            await seeder.AppendAsync("Trash", OperationJourneyTests.Messages("bin", "回收資料夾", account, 2), _cancellationToken);
        }

        string[] inboxIds = [.. Enumerable.Range(1, 3).Select(index => OperationJourneyTests.Id("tidy", index))];

        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        using AppSession session = AppSession.Launch(Options());
        var shell = new Shell(session);
        try
        {
            MailAccountSetup.Add(session, account, "用途", dovecot.Server.Port, smtp);
            OperationJourneyTests.WaitForRows(shell, [.. Enumerable.Range(1, 3).Select(index => OperationJourneyTests.Subject("整理資料夾", index))]);
            WaitForItem(session, "收據");
            WaitForItem(session, "垃圾桶");
            RequireForeground(session);

            // 1. 全部標為已讀是一個可以復原的批次：通知帶「復原」，復原後伺服器上回到未讀
            AutomationElement menu = OpenMenu(session, "收件匣");
            Assert.Contains("folder.markAllRead", MenuCommands(menu));
            InvokeMenuItem(menu, "folder.markAllRead");
            OperationJourneyTests.AssertToast(session, "已將 3 個討論串標為已讀", withUndo: true);
            await WaitForServerAsync(account, "INBOX", state => inboxIds.All(id => ServerMailbox.IsSeen(state, id)), "mark all read", Timeout);
            session.FindElement("Toast.Action").Patterns.Invoke.Pattern.Invoke();
            OperationJourneyTests.AssertToast(session, "已復原 3 個討論串的標為已讀", withUndo: false);
            await WaitForServerAsync(account, "INBOX", state => inboxIds.All(id => !ServerMailbox.IsSeen(state, id)), "undo mark all read", Timeout);

            // 2. 清空垃圾桶：系統資料夾不能改名（說明原因），清空先確認、預設按鈕是取消，確認後伺服器上的垃圾桶是空的
            menu = OpenMenu(session, "垃圾桶");
            Assert.Contains("folder.empty", MenuCommands(menu));
            Assert.Equal("有特定用途的資料夾不能重新命名或刪除", MenuItem(menu, "folder.rename").Properties.HelpText.ValueOrDefault);
            shell.Capture("folder-trash-menu", ItemMenu);
            InvokeMenuItem(menu, "folder.empty");
            AutomationElement dialog = session.FindElement("Dialog", Timeout);
            Assert.Equal("清空垃圾桶？", dialog.Name);
            Assert.Equal("永久刪除垃圾桶中的郵件", session.FindElement("Dialog.Primary").Name);
            Assert.True(
                Wait.UntilTrue(() => session.FocusedElement()?.Properties.AutomationId.ValueOrDefault == "Dialog.Cancel", Timeout),
                "The default button of the empty confirmation was not cancel.");
            session.FindElement("Dialog.Primary").Patterns.Invoke.Pattern.Invoke();
            OperationJourneyTests.AssertToast(session, "已清空垃圾桶", withUndo: false);
            await WaitForServerAsync(account, "Trash", state => state.Messages.Count == 0, "empty the trash", Timeout);

            // 3. 指定用途：開啟時反白目前的用途（不指定用途），上鍵移到「封存」、Enter 選擇；原本的封存資料夾改為一般
            menu = OpenMenu(session, "收據");
            InvokeMenuItem(menu, "folder.assignRole");
            AutomationElement choices = session.FindElement("MailDesk.FolderRole.Choices", Timeout);
            Assert.True(
                Wait.UntilTrue(() => SelectedIndex(choices) == 5 && session.FocusedElement()?.Properties.ControlType.ValueOrDefault == ControlType.ListItem, Timeout),
                "The role picker did not focus the current role.");
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Up);
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Up);
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Up);
            Assert.True(Wait.UntilTrue(() => SelectedIndex(choices) == 2, Timeout), "The highlight did not move to the archive role.");
            shell.Capture("folder-role", RoleDialog);
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Enter);
            Assert.True(Wait.UntilTrue(() => session.TryFindElement(RoleDialog, TimeSpan.FromMilliseconds(200)) is null, Timeout), "The role picker stayed open.");
            OperationJourneyTests.AssertToast(session, "已將「收據」指定為封存", withUndo: false);
            WaitForItem(session, "Archive");
            Assert.True(Wait.UntilTrue(() => FindItem(session, "收據") is null, Timeout), "The folder did not switch to the role name: " + ItemNames(session));

            // 4. 封存送到使用者指定的資料夾
            OperationJourneyTests.OpenRow(shell, OperationJourneyTests.Subject("整理資料夾", 1));
            OperationJourneyTests.InvokeCommand(session, "mail.archive");
            OperationJourneyTests.AssertToast(session, "已封存 1 個討論串", withUndo: true);
            await WaitForServerAsync(account, "收據", state => ServerMailbox.Contains(state, inboxIds[0]), "archive into the chosen folder", Timeout);
            FolderState archive = await ServerMailbox.ReadAsync(account, "Archive", _cancellationToken);
            Assert.Empty(archive.Messages);

            Assert.Equal(0, session.Close());
        }
        catch (ForegroundLostException exception)
        {
            Assert.Skip($"Not verified: {exception.Message}");
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("folder-role");
            throw;
        }

        // 5. 重新啟動、同步重新列出資料夾之後，使用者指定的用途仍然有效
        using AppSession relaunched = session.Relaunch(Options());
        var relaunchedShell = new Shell(relaunched);
        try
        {
            await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
            {
                await seeder.AppendAsync("INBOX", OperationJourneyTests.Messages("later", "之後的郵件", account, 1), _cancellationToken);
            }

            // 新郵件出現表示這次啟動的同步已經列出過資料夾。它的日期比清單中的每一列都舊，
            // 所以也確認：清單已全部載入、填不滿畫面時，排在最後一列之後的新討論串仍然會出現
            string later = OperationJourneyTests.Subject("之後的郵件", 1);
            OperationJourneyTests.WaitForRows(relaunchedShell, [later]);
            WaitForItem(relaunched, "Archive");
            OperationJourneyTests.OpenRow(relaunchedShell, later);
            OperationJourneyTests.InvokeCommand(relaunched, "mail.archive");
            OperationJourneyTests.AssertToast(relaunched, "已封存 1 個討論串", withUndo: true);
            await WaitForServerAsync(account, "收據", state => ServerMailbox.Contains(state, OperationJourneyTests.Id("later", 1)), "archive after relaunching", Timeout);
            FolderState archive = await ServerMailbox.ReadAsync(account, "Archive", _cancellationToken);
            Assert.Empty(archive.Messages);

            Assert.Equal(0, relaunched.Close());
        }
        catch
        {
            relaunched.TryCaptureDiagnosticScreenshot("folder-role-relaunched");
            throw;
        }
    }

    [Fact]
    public async Task The_move_picker_explains_why_it_cannot_create_while_offline_and_creates_and_moves_once_connected()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.AppendAsync("INBOX", OperationJourneyTests.Messages("picker", "建立並移動", account, 2), _cancellationToken);
        }

        string second = OperationJourneyTests.Subject("建立並移動", 2);
        string secondId = OperationJourneyTests.Id("picker", 2);

        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        await using FaultProxy imap = FaultProxy.Start(dovecot.Server.Host, dovecot.Server.Port, ProxyProtocol.Imap);
        using AppSession session = AppSession.Launch(Options());
        var shell = new Shell(session);
        try
        {
            MailAccountSetup.Add(session, account, "選擇器", imap.Port, smtp);
            OperationJourneyTests.WaitForRows(shell, [second]);
            OperationJourneyTests.OpenRow(shell, second);

            // 1. 連線在送出星號之前被切斷，帳號離線：建立列停用並說明原因
            var cutting = new StrongBox<bool>(true);
            ProxyRule cut = imap.AddRule(new ProxyRule(
                text => Volatile.Read(ref cutting.Value) && text.StartsWith("UID STORE", StringComparison.OrdinalIgnoreCase),
                ProxyAction.CutBeforeCommand)
            {
                Repeat = true,
            });
            OperationJourneyTests.InvokeCommand(session, "mail.toggleStar");
            await cut.Fired.WaitAsync(Timeout, _cancellationToken);

            OpenMovePicker(session, "收據");
            AutomationElement create = session.FindElement("MailDesk.MovePicker.Create", Timeout);
            Assert.True(
                Wait.UntilTrue(() => !create.Properties.IsEnabled.ValueOrDefault && create.Properties.HelpText.ValueOrDefault is { Length: > 0 }, Timeout),
                $"The create row was not disabled with a reason while offline: enabled {create.Properties.IsEnabled.ValueOrDefault}, reason '{create.Properties.HelpText.ValueOrDefault}'.");
            Assert.Equal("建立「收據」並移動", create.Name);
            Assert.Equal(create.Properties.HelpText.ValueOrDefault, session.FindElement("MailDesk.MovePicker.CreateReason").Name);
            shell.Capture("picker-create-offline", "MailDesk.MovePicker");
            CloseMovePicker(session);

            // 2. 恢復連線：等待中的星號送出後，建立列可以使用；建立之後立即移動，伺服器上郵件在新資料夾中
            Volatile.Write(ref cutting.Value, false);
            await WaitForServerAsync(
                account,
                "INBOX",
                state => ServerMailbox.Find(state, secondId) is { } message && message.Flags.HasFlag(MessageFlags.Flagged),
                "the star is sent after reconnecting",
                ReconnectTimeout);
            Assert.True(
                Wait.UntilTrue(
                    () =>
                    {
                        // 建立列的可用性在輸入時計算，所以每次重新開啟選擇器並輸入名稱
                        CloseMovePicker(session);
                        OpenMovePicker(session, "收據");
                        return session.FindElement("MailDesk.MovePicker.Create").Properties.IsEnabled.ValueOrDefault;
                    },
                    Timeout),
                "The create row stayed disabled after reconnecting: " + session.FindElement("MailDesk.MovePicker.Create").Properties.HelpText.ValueOrDefault);
            session.FindElement("MailDesk.MovePicker.Create").Patterns.Invoke.Pattern.Invoke();
            Assert.True(Wait.UntilTrue(() => session.TryFindElement("MailDesk.MovePicker", TimeSpan.FromMilliseconds(200)) is null, Timeout), "The move picker stayed open.");
            OperationJourneyTests.AssertToast(session, "已移動 1 個討論串", withUndo: true);
            await WaitForServerAsync(account, "收據", state => ServerMailbox.Contains(state, secondId), "moved into the new folder", Timeout);
            await WaitForServerAsync(account, "INBOX", state => !ServerMailbox.Contains(state, secondId), "out of the inbox", Timeout);
            WaitForItem(session, "收據");

            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("picker-create");
            throw;
        }

        // 先建立資料夾，再以 MOVE 移入；整段沒有一般的 EXPUNGE
        string[] commands = [.. imap.Transcript.ClientCommands()];
        int created = Array.FindIndex(commands, command => command.StartsWith("CREATE ", StringComparison.OrdinalIgnoreCase));
        int moved = Array.FindIndex(commands, command => command.StartsWith("UID MOVE", StringComparison.OrdinalIgnoreCase));
        Assert.True(created >= 0 && moved > created, "Expected CREATE before UID MOVE: " + string.Join(" | ", commands));
        Assert.DoesNotContain(commands, command => command.Trim().Equals("EXPUNGE", StringComparison.OrdinalIgnoreCase));
    }

    private static AppLaunchOptions Options() => new()
    {
        Theme = AppTheme.Light,
        PrepareProfile = ProfileSettings.InChinese().ManualMarkRead().Window(20, 20, 1440, 900).Prepare,
    };

    /// <summary>
    /// 把受測視窗帶到前景；系統拒絕時不送出任何按鍵，把結果標為無法驗證。這是整個測試唯一一次主動要求前景。
    /// </summary>
    private static void RequireForeground(AppSession session)
    {
        if (!KeyboardInput.TryBringToForeground(session.MainWindowHandle, ForegroundTimeout))
        {
            throw new ForegroundLostException("The window under test could not be brought to the foreground; the keyboard path was not run.");
        }
    }

    /// <summary>資料夾窗格中標籤是 <paramref name="name"/> 的項目；有未讀時輔助名稱在標籤之後加上數量。</summary>
    private static AutomationElement? FindItem(AppSession session, string name) =>
        session.FindElement(ShellIds.FolderPane)
            .FindAllDescendants(condition => condition.ByClassName("NavItem"))
            .FirstOrDefault(item => item.Name == name || item.Name.StartsWith(name + "，", StringComparison.Ordinal) || item.Name.StartsWith(name + " ", StringComparison.Ordinal));

    private static string ItemNames(AppSession session) =>
        string.Join(" | ", session.FindElement(ShellIds.FolderPane).FindAllDescendants(condition => condition.ByClassName("NavItem")).Select(item => item.Name));

    private static void WaitForItem(AppSession session, string name) =>
        Assert.True(Wait.UntilTrue(() => FindItem(session, name) is not null, Timeout), $"The folder pane has no item named '{name}': {ItemNames(session)}");

    /// <summary>讓項目取得鍵盤焦點：它成為資料夾命令的作用對象。</summary>
    private static void Focus(AppSession session, string name)
    {
        AutomationElement item = Wait.Until(() => FindItem(session, name), Timeout)
            ?? throw new InvalidOperationException($"The folder pane has no item named '{name}': {ItemNames(session)}");
        if (!KeyboardInput.IsForeground(session.MainWindowHandle))
        {
            throw new ForegroundLostException("The window under test is no longer in the foreground; the folder pane item was not focused.");
        }

        item.Focus();
        Assert.True(
            Wait.UntilTrue(() => session.FocusedElement() is { } focused && focused.Equals(FindItem(session, name)), Timeout),
            $"'{name}' did not get the keyboard focus; focused: {session.FocusedElement()?.Name}");
    }

    /// <summary>展開有子資料夾的項目；資料夾清單重新整理之後項目可能是新的元素，所以每次重新尋找。</summary>
    private static void Expand(AppSession session, string name) =>
        Assert.True(
            Wait.UntilTrue(
                () =>
                {
                    if (FindItem(session, name) is not { } item || !item.Patterns.ExpandCollapse.IsSupported)
                    {
                        return false;
                    }

                    var pattern = item.Patterns.ExpandCollapse.Pattern;
                    if (pattern.ExpandCollapseState.Value == ExpandCollapseState.Collapsed)
                    {
                        pattern.Expand();
                    }

                    return pattern.ExpandCollapseState.Value == ExpandCollapseState.Expanded;
                },
                Timeout),
            $"'{name}' could not be expanded: {ItemNames(session)}");

    /// <summary>以右鍵選單鍵開啟項目的選單（選單以當下的可用性產生）。</summary>
    private static AutomationElement OpenMenu(AppSession session, string name)
    {
        Focus(session, name);
        KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Apps);
        return session.FindElement(ItemMenu, Timeout);
    }

    /// <summary>選單中的命令；選單項目的自動化識別碼就是命令的識別字，分隔線不算。</summary>
    private static string[] MenuCommands(AutomationElement menu) =>
        [.. menu.FindAllChildren(condition => condition.ByControlType(ControlType.MenuItem)).Select(item => item.Properties.AutomationId.ValueOrDefault ?? string.Empty)];

    private static AutomationElement MenuItem(AutomationElement menu, string commandId) =>
        menu.FindFirstChild(condition => condition.ByAutomationId(commandId))
        ?? throw new InvalidOperationException($"The menu has no '{commandId}': {string.Join(" | ", MenuCommands(menu))}");

    private static void InvokeMenuItem(AutomationElement menu, string commandId) =>
        MenuItem(menu, commandId).Patterns.Invoke.Pattern.Invoke();

    private static void AssertNameDialog(AppSession session, string title, string description)
    {
        AutomationElement dialog = session.FindElement(NameDialog, Timeout);
        Assert.True(Wait.UntilTrue(() => dialog.Name == title, Timeout), $"The name dialog was '{dialog.Name}' instead of '{title}'.");
        Assert.Equal(description, session.FindElement("MailDesk.FolderName.Description").Name);
    }

    private static void WaitForNameDialogToClose(AppSession session) =>
        Assert.True(
            Wait.UntilTrue(() => session.TryFindElement(NameDialog, TimeSpan.FromMilliseconds(200)) is null, Timeout),
            "The name dialog stayed open: " + session.TryFindElement("MailDesk.FolderName.Error", TimeSpan.FromMilliseconds(200))?.Name);

    private static int SelectedIndex(AutomationElement list) =>
        Array.FindIndex(list.FindAllChildren(), item => item.Patterns.SelectionItem.IsSupported && item.Patterns.SelectionItem.Pattern.IsSelected.Value);

    /// <summary>以命令列的「移動」開啟選擇器並在搜尋框輸入名稱（設定數值，不送按鍵）。</summary>
    private static void OpenMovePicker(AppSession session, string search)
    {
        OperationJourneyTests.InvokeCommand(session, "mail.move");
        session.FindElement("MailDesk.MovePicker", Timeout);
        session.FindElement("MailDesk.MovePicker.Search").Patterns.Value.Pattern.SetValue(search);
    }

    private static void CloseMovePicker(AppSession session)
    {
        if (session.TryFindElement("MailDesk.MovePicker.Close", TimeSpan.FromMilliseconds(300)) is { } close)
        {
            close.Patterns.Invoke.Pattern.Invoke();
            Assert.True(Wait.UntilTrue(() => session.TryFindElement("MailDesk.MovePicker", TimeSpan.FromMilliseconds(200)) is null, Timeout), "The move picker stayed open.");
        }
    }

    private static async Task<bool> ExistsAsync(ImapTestAccount account, string path, CancellationToken cancellationToken)
    {
        try
        {
            await ServerMailbox.ReadAsync(account, path, cancellationToken);
            return true;
        }
        catch (FolderNotFoundException)
        {
            return false;
        }
    }

    private async Task WaitForFolderAsync(ImapTestAccount account, string path, bool exists, string step)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (await ExistsAsync(account, path, _cancellationToken) != exists)
        {
            Assert.True(stopwatch.Elapsed < Timeout, $"The folder '{path}' {(exists ? "does not exist" : "still exists")} on the server ({step}).");
            await Task.Delay(250, _cancellationToken);
        }
    }

    /// <summary>資料夾在一段時間內一直存在（例如取消之後確認沒有任何命令刪除它）。</summary>
    private async Task AssertFolderStaysAsync(ImapTestAccount account, string path, string message)
    {
        for (int i = 0; i < 8; i++)
        {
            Assert.True(await ExistsAsync(account, path, _cancellationToken), message);
            await Task.Delay(250, _cancellationToken);
        }
    }

    private async Task WaitForServerAsync(ImapTestAccount account, string folder, Func<FolderState, bool> condition, string step, TimeSpan timeout)
    {
        (FolderState state, bool satisfied) = await ServerMailbox.WaitForAsync(account, folder, condition, timeout, _cancellationToken);
        Assert.True(satisfied, $"The server did not reach the expected state ({step}) in {folder}: {ServerMailbox.Describe(state)}");
    }
}
