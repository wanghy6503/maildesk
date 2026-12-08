using System.Globalization;
using FlaUI.Core.AutomationElements;
using MailDesk.Core.Ai;
using MailDesk.E2E.Tests.Harness;
using MailDesk.Infrastructure.Ai.Settings;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Secrets;
using MailDesk.Infrastructure.Settings;
using MailDesk.ProtocolTesting.Ai;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Smtp;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.E2E.Tests.Accessibility;

/// <summary>
/// 主要的使用旅程以純鍵盤完成：每一步都只送按鍵，以自動化讀取結果。開始之前的資料準備（新增帳號、選取第一列、
/// 讓寄送失敗）以自動化完成，不算在旅程之內。沒有快捷鍵的命令經命令選擇區到達（Ctrl+Shift+P、輸入標題、Enter）。
/// </summary>
/// <remarks>
/// 需要真正的鍵盤輸入與前景，在有人使用的桌面上會打斷對方，所以全部標為明確執行（<c>--explicit only</c>）。
/// 只在開始時要求一次前景；每送出一個按鍵之前都確認前景仍然是受測視窗，不是時立刻停止並標為無法驗證。
/// 文字以 Unicode 字元事件輸入，不經過輸入法。
/// </remarks>
public sealed class KeyboardJourneyTests(AccountWizardDovecot dovecot) : IClassFixture<AccountWizardDovecot>
{
    private const ushort KeyA = 0x41;
    private const ushort KeyN = 0x4E;
    private const ushort KeyP = 0x50;
    private const ushort Alt = 0x12;
    private const ushort Digit2 = 0x32;
    private const ushort Right = 0x27;
    private const ushort Space = 0x20;
    private const ushort Comma = 0xBC;
    private const ushort Period = 0xBE;

    private const string Palette = "MailDesk.CommandPalette";
    private const string PaletteFilter = "MailDesk.CommandPalette.Filter";
    private const string ComposeWindowId = "MailDesk.ComposeWindow";
    private const string Assistant = "MailDesk.AiAssistant";
    private const string ModelId = "keyboard-model";
    private const string Summary =
        "{\"points\":[{\"text\":\"The sender asks for a review\",\"sources\":[\"m1\"]}],\"asks\":[],\"needsAction\":\"no\",\"reason\":\"Nothing is asked of me.\"}";

    private static readonly TimeSpan ForegroundTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    /// <summary>每日收信：方向鍵改變選取而焦點留在清單，Enter 把焦點交給閱讀區，閱讀區中換到下一個討論串，Alt+2 回到清單。</summary>
    [Fact(Explicit = true)]
    public void Daily_reading_moves_through_the_list_opens_a_conversation_and_returns_by_keyboard()
    {
        using AppSession session = AppSession.Launch(SampleData());
        var shell = new Shell(session);
        Run(session, "keyboard-daily", () =>
        {
            shell.SelectRow(0);
            string first = shell.WaitForThread().Name;
            RequireForeground(session.MainWindowHandle);
            FocusRegion(session, shell, "List");

            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Down);
            string second = WaitForAnotherThread(shell, first);
            Assert.Equal("List", shell.FocusedRegion());

            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Enter);
            Assert.True(Wait.UntilTrue(() => shell.FocusedRegion() == "Reading", Timeout), $"Enter moved the focus to {shell.FocusedRegion()}.");

            KeyboardInput.PressChord(session.MainWindowHandle, KeyboardInput.Control, Period);
            WaitForAnotherThread(shell, second);
            Assert.Equal("Reading", shell.FocusedRegion());

            KeyboardInput.PressChord(session.MainWindowHandle, Alt, Digit2);
            Assert.True(Wait.UntilTrue(() => shell.FocusedRegion() == "List", Timeout), $"Alt+2 moved the focus to {shell.FocusedRegion()}.");
        });
    }

    /// <summary>
    /// 批次處理：Shift+方向鍵延伸選取，批次面板說明數量；Ctrl+A 選取已載入的全部；右鍵選單鍵列出命令，
    /// 不可用的命令都說明原因；Esc 關閉選單、焦點留在清單；方向鍵回到單一選取。
    /// </summary>
    [Fact(Explicit = true)]
    public void Batch_selection_extends_by_keyboard_explains_unavailable_commands_and_returns_to_one_conversation()
    {
        using AppSession session = AppSession.Launch(SampleData());
        var shell = new Shell(session);
        Run(session, "keyboard-batch", () =>
        {
            shell.SelectRow(0);
            shell.WaitForThread();
            RequireForeground(session.MainWindowHandle);
            FocusRegion(session, shell, "List");

            KeyboardInput.PressChord(session.MainWindowHandle, KeyboardInput.Shift, KeyboardInput.Down);
            KeyboardInput.PressChord(session.MainWindowHandle, KeyboardInput.Shift, KeyboardInput.Down);
            AutomationElement batch = session.FindElement(ShellIds.ReadingBatch, Timeout);
            Assert.True(Wait.UntilTrue(() => batch.Name.Contains('3', StringComparison.Ordinal), Timeout), "The batch panel did not count three conversations: " + batch.Name);
            Assert.Equal("List", shell.FocusedRegion());

            string three = batch.Name;
            KeyboardInput.PressChord(session.MainWindowHandle, KeyboardInput.Control, KeyA);
            Assert.True(Wait.UntilTrue(() => batch.Name != three, Timeout), "Ctrl+A did not change the selection: " + batch.Name);

            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Apps);
            AutomationElement archive = session.FindElement("mail.archive", Timeout);
            if (!archive.IsEnabled)
            {
                Assert.False(string.IsNullOrWhiteSpace(archive.Properties.HelpText.ValueOrDefault), "An unavailable command gave no reason.");
            }

            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Escape);
            Assert.True(Wait.UntilTrue(() => session.TryFindElement("mail.archive", TimeSpan.FromMilliseconds(200)) is null, Timeout), "The row menu stayed open after Esc.");
            Assert.Equal("List", shell.FocusedRegion());

            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Down);
            Assert.True(Wait.UntilTrue(() => session.TryFindElement(ShellIds.ReadingBatch, TimeSpan.FromMilliseconds(200)) is not { IsOffscreen: false }, Timeout), "The batch panel stayed after a plain arrow key.");
        });
    }

    /// <summary>
    /// 撰寫與送出：Ctrl+N 開啟新信，輸入收件者，以 Tab 走到主旨與內文；Esc 不丟棄內容；Ctrl+Enter 送出，
    /// 倒數通知可以 F6 到達（焦點在其中時倒數暫停），離開之後倒數繼續，結束之後寄出。
    /// </summary>
    [Fact(Explicit = true)]
    public async Task Composing_writes_saves_and_sends_a_message_by_keyboard()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        using AppSession session = AppSession.Launch(Sending(undoSeconds: 10));
        var shell = new Shell(session);
        await RunAsync(session, "keyboard-compose", async () =>
        {
            MailAccountSetup.Add(session, account, "鍵盤寄送", dovecot.Server.Port, smtp);
            RequireForeground(session.MainWindowHandle);

            KeyboardInput.PressChord(session.MainWindowHandle, KeyboardInput.Control, KeyN);
            AutomationElement window = Wait.Until(() => ComposeWindows(session).FirstOrDefault(), Timeout)
                ?? throw new InvalidOperationException("Ctrl+N did not open a compose window.");
            nint compose = window.Properties.NativeWindowHandle.Value;
            Assert.True(Wait.UntilTrue(() => KeyboardInput.IsForeground(compose), ForegroundTimeout), "The new compose window did not take the foreground from the main window.");
            Assert.True(Wait.UntilTrue(() => IsWithin(session, "MailDesk.Compose.To"), Timeout), "The new message did not start in the To field.");

            KeyboardInput.TypeText(compose, "friend@example.org");
            TabUntil(session, compose, () => FocusedId(session) == "MailDesk.Compose.Subject", "the subject");
            KeyboardInput.TypeText(compose, "以鍵盤寄出");
            TabUntil(session, compose, () => IsWithin(session, "MailDesk.Compose.Editor"), "the editor");
            KeyboardInput.TypeText(compose, "內文以鍵盤輸入。");

            // Esc 不丟棄撰寫內容：視窗仍然開著，主旨還在
            KeyboardInput.Press(compose, KeyboardInput.Escape);
            Assert.Single(ComposeWindows(session));
            Assert.Equal("以鍵盤寄出", window.FindFirstDescendant(condition => condition.ByAutomationId("MailDesk.Compose.Subject"))!.Patterns.Value.Pattern.Value.Value);

            KeyboardInput.PressChord(compose, KeyboardInput.Control, KeyboardInput.Enter);
            Assert.True(Wait.UntilTrue(() => ComposeWindows(session).Length == 0, Timeout), "Ctrl+Enter did not send and close the compose window.");
            Assert.True(Wait.UntilTrue(() => KeyboardInput.IsForeground(session.MainWindowHandle), ForegroundTimeout), "The main window did not come back to the foreground.");

            // 倒數通知在通知區域，F6 可以到達它的按鈕
            session.FindElement(ShellIds.Toast, Timeout);
            for (int i = 0; i < 8 && !IsWithin(session, ShellIds.Toast); i++)
            {
                KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.F6);
            }

            Assert.True(IsWithin(session, ShellIds.Toast), "F6 never reached the countdown notice: " + FocusedId(session));

            // 焦點在通知中時倒數暫停；F6 離開通知，倒數繼續
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.F6);
            Assert.False(IsWithin(session, ShellIds.Toast), "F6 did not leave the countdown notice.");
            using CancellationTokenSource sent = new(TimeSpan.FromSeconds(60));
            while (smtp.Messages.Count == 0)
            {
                await Task.Delay(200, _cancellationToken);
                Assert.False(sent.IsCancellationRequested, "The message was not sent after the countdown.");
            }
        });
    }

    /// <summary>
    /// 寄送異常：結果待確認的寄送出現在需要處理中心；命令選擇區開啟中心，焦點進入中心，
    /// 方向鍵與 Tab 到達那一列，Enter 執行主要動作，開啟待寄匣並選取那一列。
    /// </summary>
    [Fact(Explicit = true)]
    public async Task A_failed_send_is_reached_through_the_attention_center_by_keyboard()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.AppendAsync("INBOX", OperationJourneyTests.Messages("kbn", "鍵盤待確認", account, 1), _cancellationToken);
        }

        string subject = OperationJourneyTests.Subject("鍵盤待確認", 1);
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        smtp.DropAt(SmtpStage.EndOfData);
        using AppSession session = AppSession.Launch(Sending(undoSeconds: 0));
        var shell = new Shell(session);
        await RunAsync(session, "keyboard-attention", async () =>
        {
            // 準備：內嵌回覆並寄出，SMTP 伺服器收完內容後斷線，寄送成為結果待確認
            MailAccountSetup.Add(session, account, "鍵盤中心", dovecot.Server.Port, smtp);
            OperationJourneyTests.WaitForRows(shell, [subject]);
            OperationJourneyTests.OpenRow(shell, subject);
            OperationJourneyTests.InvokeCommand(session, "mail.reply");
            session.FindElement("compose.send", Timeout).Patterns.Invoke.Pattern.Invoke();
            Assert.Equal(SmtpStage.EndOfData, await smtp.ConnectionDropped.WaitAsync(Timeout, _cancellationToken));
            Assert.True(
                Wait.UntilTrue(() => session.TryFindElement(ShellIds.Attention, TimeSpan.FromMilliseconds(300)) is { IsOffscreen: false }, Timeout),
                "The attention count did not appear.");

            RequireForeground(session.MainWindowHandle);
            FocusRegion(session, shell, "List");
            RunFromPalette(session, "開啟需要處理中心");
            session.FindElement("MailDesk.AttentionCenter.List", Timeout);
            Assert.True(Wait.UntilTrue(() => IsWithin(session, "MailDesk.AttentionCenter"), Timeout), "The focus did not move into the attention center: " + FocusedId(session));

            for (int i = 0; i < 6 && FocusedId(session) != "MailDesk.AttentionCenter.Row"; i++)
            {
                KeyboardInput.Press(session.MainWindowHandle, FocusedId(session) == "MailDesk.AttentionCenter.List" ? KeyboardInput.Down : KeyboardInput.Tab);
            }

            Assert.Equal("MailDesk.AttentionCenter.Row", FocusedId(session));
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Enter);
            AutomationElement outbox = session.FindElement("MailDesk.Outbox.List", Timeout);
            Assert.True(
                Wait.UntilTrue(
                    () => outbox.FindAllDescendants(condition => condition.ByAutomationId("MailDesk.Outbox.Row"))
                        .Any(row => row.Patterns.SelectionItem.Pattern.IsSelected.ValueOrDefault),
                    Timeout),
                "Enter on the attention row did not select the message in the outbox.");
        });
    }

    /// <summary>
    /// 閱讀與 AI 輔助：命令選擇區開啟閱讀助手，焦點移到助手；Tab 到「執行」、Enter 執行並完成；
    /// 以面板的關閉按鈕關閉，焦點回到開啟之前的區域。
    /// </summary>
    [Fact(Explicit = true)]
    public async Task The_reading_assistant_opens_runs_and_closes_by_keyboard_and_returns_the_focus()
    {
        await using var server = new FakeOpenAiServer();
        server.SetDefault(
            FakeOpenAiServer.ChatCompletionsPath,
            FakeAiResponse.Json(OpenAiPayloads.Completion(Summary, "stop", usage: (120, 30), model: ModelId)));
        using AppSession session = AppSession.Launch(new AppLaunchOptions
        {
            Theme = AppTheme.Light,
            PrepareProfile = directory =>
            {
                ProfileSettings.InChinese().ManualMarkRead().Window(20, 20, 1600, 960).WriteTo(directory);
                SyntheticMailbox.Create(directory, 20);
                ConfigureAi(directory, server.BaseAddress);
            },
        });
        var shell = new Shell(session);
        await RunAsync(session, "keyboard-assistant", () =>
        {
            shell.SelectRow(0);
            shell.WaitForThread();
            RequireForeground(session.MainWindowHandle);
            FocusRegion(session, shell, "List");

            RunFromPalette(session, "AI 助手");
            session.FindElement(Assistant, Timeout);
            Assert.True(Wait.UntilTrue(() => IsWithin(session, Assistant), Timeout), $"Opening the assistant moved the focus to {FocusedId(session)}.");

            TabUntil(session, session.MainWindowHandle, () => FocusedId(session) == "MailDesk.AiAssistant.Run", "the run button");
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Enter);
            AutomationElement status = session.FindElement("MailDesk.AiAssistant.Status", Timeout);
            Assert.True(Wait.UntilTrue(() => status.Name == "完成", Timeout), $"The summary did not complete; the status was '{status.Name}'.");

            // 以面板自己的關閉按鈕關閉：焦點在面板中，關閉後回到開啟之前的位置
            TabUntil(session, session.MainWindowHandle, () => FocusedId(session) == "MailDesk.AiAssistant.Close", "the close button");
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Enter);
            Assert.True(
                Wait.UntilTrue(() => session.TryFindElement(Assistant, TimeSpan.FromMilliseconds(300)) is not { IsOffscreen: false }, Timeout),
                "The assistant did not close.");
            Assert.True(Wait.UntilTrue(() => shell.FocusedRegion() == "List", Timeout), $"Closing the assistant moved the focus to {shell.FocusedRegion()}.");
            return Task.CompletedTask;
        });
    }

    /// <summary>
    /// 新增帳號：命令選擇區開啟精靈，焦點在位址欄；Esc 關閉精靈、焦點回到原位置；再次開啟，以 Tab、輸入與方向鍵
    /// 填完手動設定，Enter 送出，檢查通過後精靈關閉、帳號出現。
    /// </summary>
    [Fact(Explicit = true)]
    public async Task A_new_account_is_added_through_the_wizard_by_keyboard()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        using AppSession session = AppSession.Launch(new AppLaunchOptions
        {
            Theme = AppTheme.Light,
            PrepareProfile = ProfileSettings.InChinese().Window(20, 20, 1440, 900).Prepare,
        });
        nint main = session.MainWindowHandle;
        await RunAsync(session, "keyboard-wizard", () =>
        {
            session.FindElement(WizardIds.EmptyStateAddAccount, Timeout);
            RequireForeground(main);
            string before = FocusedId(session);

            RunFromPalette(session, "新增帳號");
            session.FindElement("MailDesk.AccountWizard.Step.Address", Timeout);
            Assert.True(Wait.UntilTrue(() => FocusedId(session) == WizardIds.Address, Timeout), "The wizard did not start in the address field: " + FocusedId(session));
            KeyboardInput.Press(main, KeyboardInput.Escape);
            Assert.True(Wait.UntilTrue(() => session.TryFindElement(WizardIds.Wizard, TimeSpan.Zero) is null, Timeout), "Esc did not close the wizard.");
            Assert.True(Wait.UntilTrue(() => FocusedId(session) == before, Timeout), $"The focus went to {FocusedId(session)} instead of back to {before}.");

            RunFromPalette(session, "新增帳號");
            Assert.True(Wait.UntilTrue(() => FocusedId(session) == WizardIds.Address, Timeout), "The wizard did not start in the address field the second time.");
            KeyboardInput.TypeText(main, account.UserName);
            TabUntil(session, main, () => FocusedId(session) == WizardIds.DisplayName, "the display name");
            KeyboardInput.TypeText(main, "鍵盤帳號");
            KeyboardInput.Press(main, KeyboardInput.Enter);
            session.FindElement("MailDesk.AccountWizard.Step.ManualSettings", Timeout);

            FillServer(session, main, "Incoming", MailAccountSetup.Loopback, dovecot.Server.Port);
            FillServer(session, main, "Outgoing", smtp.Host, smtp.Port);
            TabUntil(session, main, () => FocusedId(session) == WizardIds.Password, "the password");
            KeyboardInput.TypeText(main, account.Password);
            TabUntil(session, main, () => FocusedId(session) == WizardIds.Submit, "the add button");
            KeyboardInput.Press(main, KeyboardInput.Enter);

            Assert.True(Wait.UntilTrue(() => session.TryFindElement(WizardIds.Wizard, TimeSpan.Zero) is null, TimeSpan.FromSeconds(60)), "The wizard did not close after the check.");
            AutomationElement folders = session.FindElement(ShellIds.FolderPane, Timeout);
            Assert.True(
                Wait.UntilTrue(() => folders.FindAllDescendants(condition => condition.ByClassName("NavItem")).Any(item => item.Name.Contains("鍵盤帳號", StringComparison.Ordinal)), Timeout),
                "The new account did not appear in the folder pane.");
            return Task.CompletedTask;
        });
    }

    /// <summary>
    /// 備份與還原：Ctrl+, 開啟設定中心，搜尋「備份」，Tab 到結果、Enter 前往備份頁；Tab 到「建立備份」、Enter，
    /// 在系統的存檔對話框輸入路徑、Enter，等到完成；再前往還原頁選擇同一個檔案，Tab 到「還原」、Enter 出現確認，
    /// Esc 依優先序取消確認，什麼都沒有還原。
    /// </summary>
    [Fact(Explicit = true)]
    public async Task A_backup_is_made_and_a_restore_is_cancelled_with_escape_by_keyboard()
    {
        string folder = Path.Combine(Path.GetTempPath(), "MailDesk.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string backup = Path.Combine(folder, "keyboard.mdbackup");
        using AppSession session = AppSession.Launch(new AppLaunchOptions
        {
            Theme = AppTheme.Light,
            PrepareProfile = directory =>
            {
                ProfileSettings.InChinese().Window(20, 20, 1440, 900).WriteTo(directory);
                SyntheticMailbox.Create(directory, 10);
            },
        });
        var shell = new Shell(session);
        try
        {
            await RunAsync(session, "keyboard-backup", () =>
            {
                shell.SelectRow(0);
                RequireForeground(session.MainWindowHandle);
                FocusRegion(session, shell, "List");

                KeyboardInput.PressChord(session.MainWindowHandle, KeyboardInput.Control, Comma);
                AutomationElement center = session.FindElement(ShellIds.SettingsCenter, Timeout);
                nint centerHandle = center.Properties.NativeWindowHandle.Value;
                Assert.True(Wait.UntilTrue(() => KeyboardInput.IsForeground(centerHandle), ForegroundTimeout), "The settings center did not take the foreground.");
                Assert.True(Wait.UntilTrue(() => FocusedId(session) == ShellIds.SettingsCenterSearch, Timeout), "The settings center did not start in its search box.");

                GoToPage(session, centerHandle, "備份", "MailDesk.SettingsCenter.Result.backup", "MailDesk.Settings.Backup");
                TabUntil(session, centerHandle, () => FocusedId(session) == "MailDesk.Settings.Backup.Create", "the create button");
                KeyboardInput.Press(centerHandle, KeyboardInput.Enter);
                TypeIntoFileDialog(session, backup);
                Assert.True(Wait.UntilTrue(() => File.Exists(backup) && session.TryFindElement("MailDesk.Settings.Backup.Result", TimeSpan.FromMilliseconds(300)) is { IsOffscreen: false }, TimeSpan.FromSeconds(60)), "The backup did not finish.");
                RequireForeground(centerHandle);

                // 回到搜尋框（Ctrl+E）再前往還原頁
                KeyboardInput.PressChord(centerHandle, KeyboardInput.Control, KeyboardInput.E);
                GoToPage(session, centerHandle, "還原", "MailDesk.SettingsCenter.Result.restore", "MailDesk.Settings.Restore");
                TabUntil(session, centerHandle, () => FocusedId(session) == "MailDesk.Settings.Restore.ChooseFile", "the choose-file button");
                KeyboardInput.Press(centerHandle, KeyboardInput.Enter);
                TypeIntoFileDialog(session, backup);
                session.FindElement("MailDesk.Settings.Restore.Inventory", TimeSpan.FromSeconds(60));
                RequireForeground(centerHandle);

                // 還原到目前的設定檔要先確認；Esc 取消確認，焦點回到還原頁
                TabUntil(session, centerHandle, () => FocusedId(session) == "MailDesk.Settings.Restore.Target.Current", "the current-profile option");
                KeyboardInput.Press(centerHandle, Space);
                TabUntil(session, centerHandle, () => FocusedId(session) == "MailDesk.Settings.Restore.Restore", "the restore button");
                KeyboardInput.Press(centerHandle, KeyboardInput.Enter);
                AutomationElement dialog = Wait.Until(() => center.FindFirstDescendant(condition => condition.ByAutomationId("Dialog")), Timeout)
                    ?? throw new InvalidOperationException("The restore was not confirmed first.");
                Assert.False(string.IsNullOrWhiteSpace(dialog.Name), "The confirmation has no name.");
                KeyboardInput.Press(centerHandle, KeyboardInput.Escape);
                Assert.True(Wait.UntilTrue(() => center.FindFirstDescendant(condition => condition.ByAutomationId("Dialog")) is null, Timeout), "Esc did not cancel the confirmation.");
                Assert.True(IsWithin(session, "MailDesk.Settings.Restore"), "The focus left the restore page after the confirmation: " + FocusedId(session));
                Assert.Null(session.TryFindElement("MailDesk.Settings.Restore.Progress", TimeSpan.FromSeconds(1)) is { IsOffscreen: false } progress ? progress : null);
                return Task.CompletedTask;
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>真實的郵件資料庫；送出前的倒數秒數由 <paramref name="undoSeconds"/> 決定。</summary>
    private static AppLaunchOptions Sending(int undoSeconds) => new()
    {
        Theme = AppTheme.Light,
        PrepareProfile = ProfileSettings.InChinese().Window(20, 20, 1440, 900).With("sending", new { undoSeconds }).Prepare,
    };

    private static AppLaunchOptions SampleData() => new()
    {
        Theme = AppTheme.Light,
        ExtraArguments = ["--sample-data"],
        PrepareProfile = ProfileSettings.InChinese().Window(20, 20, 1440, 900).Prepare,
    };

    /// <summary>執行一段旅程：前景被拿走時標為無法驗證；其他失敗先留下受測視窗的診斷截圖。旅程結束時正常關閉。</summary>
    private static void Run(AppSession session, string name, Action journey) =>
        RunAsync(session, name, () =>
        {
            journey();
            return Task.CompletedTask;
        }).GetAwaiter().GetResult();

    private static async Task RunAsync(AppSession session, string name, Func<Task> journey)
    {
        try
        {
            await journey();
            Assert.Equal(0, session.Close());
        }
        catch (ForegroundLostException exception)
        {
            Assert.Skip($"Not verified: {exception.Message}");
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot(name);
            throw;
        }
    }

    /// <summary>把受測視窗帶到前景；系統拒絕時不送出任何按鍵，把結果標為無法驗證。這是每個旅程唯一一次主動要求前景。</summary>
    private static void RequireForeground(nint window)
    {
        if (!KeyboardInput.TryBringToForeground(window, ForegroundTimeout))
        {
            throw new ForegroundLostException("The window under test could not be brought to the foreground; the keyboard journey was not run.");
        }
    }

    /// <summary>以 F6 在區域之間移動，直到指定的區域擁有焦點。</summary>
    private static void FocusRegion(AppSession session, Shell shell, string region)
    {
        for (int i = 0; i < 8 && shell.FocusedRegion() != region; i++)
        {
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.F6);
        }

        Assert.Equal(region, shell.FocusedRegion());
    }

    /// <summary>命令選擇區：Ctrl+Shift+P 開啟，焦點在篩選框，輸入命令的標題，Enter 執行第一個符合的命令。</summary>
    private static void RunFromPalette(AppSession session, string title)
    {
        KeyboardInput.PressChord(session.MainWindowHandle, KeyboardInput.Control, KeyboardInput.Shift, KeyP);
        session.FindElement(Palette, Timeout);
        Assert.True(Wait.UntilTrue(() => FocusedId(session) == PaletteFilter, Timeout), "The palette did not put the focus in its filter: " + FocusedId(session));
        KeyboardInput.TypeText(session.MainWindowHandle, title);
        KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Enter);
        Assert.True(Wait.UntilTrue(() => session.TryFindElement(Palette, TimeSpan.FromMilliseconds(200)) is null, Timeout), "The palette stayed open after Enter.");
    }

    /// <summary>設定中心：在搜尋框輸入文字，Tab 到第一個符合頁面的結果，Enter 前往那一頁。</summary>
    private static void GoToPage(AppSession session, nint window, string query, string resultPrefix, string pageId)
    {
        Assert.True(Wait.UntilTrue(() => FocusedId(session) == ShellIds.SettingsCenterSearch, Timeout), "The focus is not in the settings search box: " + FocusedId(session));
        KeyboardInput.PressChord(window, KeyboardInput.Control, KeyA);
        KeyboardInput.TypeText(window, query);
        TabUntil(session, window, () => FocusedId(session).StartsWith(resultPrefix, StringComparison.Ordinal), "a result on the page " + pageId);
        KeyboardInput.Press(window, KeyboardInput.Enter);
        session.FindElement(pageId, Timeout);
    }

    /// <summary>精靈的手動設定：Tab 到主機、輸入；Tab 到連接埠、全選後輸入；Tab 到加密方式，以方向鍵選到「不加密」。</summary>
    private static void FillServer(AppSession session, nint window, string server, string host, int port)
    {
        string prefix = "MailDesk.AccountWizard." + server;
        TabUntil(session, window, () => FocusedId(session) == prefix + ".Host", server + " host");
        KeyboardInput.PressChord(window, KeyboardInput.Control, KeyA);
        KeyboardInput.TypeText(window, host);
        TabUntil(session, window, () => FocusedId(session) == prefix + ".Port", server + " port");
        KeyboardInput.PressChord(window, KeyboardInput.Control, KeyA);
        KeyboardInput.TypeText(window, port.ToString(CultureInfo.InvariantCulture));
        TabUntil(session, window, () => IsWithin(session, prefix + ".Security"), server + " encryption");
        AutomationElement security = session.FindElement(prefix + ".Security");
        for (int i = 0; i < 4 && !IsChosen(security, "不加密"); i++)
        {
            KeyboardInput.Press(window, Right);
        }

        Assert.True(IsChosen(security, "不加密"), $"The arrow keys did not choose no encryption for the {server} server.");
    }

    private static bool IsChosen(AutomationElement group, string option) =>
        group.FindFirstDescendant(condition => condition.ByName(option)) is { } item
        && item.Patterns.SelectionItem.Pattern.IsSelected.ValueOrDefault;

    /// <summary>系統的檔案對話框：焦點在檔名欄，輸入完整路徑後 Enter。對話框是另一個視窗，按鍵送到它。</summary>
    private static void TypeIntoFileDialog(AppSession session, string path)
    {
        AutomationElement dialog = Wait.Until(
            () => session.MainWindow.Automation.GetDesktop().FindAllDescendants(condition => condition.ByProcessId(session.ProcessId).And(condition.ByClassName("#32770"))).FirstOrDefault(),
            Timeout) ?? throw new InvalidOperationException("No file dialog appeared.");
        nint handle = dialog.Properties.NativeWindowHandle.Value;
        Assert.True(Wait.UntilTrue(() => KeyboardInput.IsForeground(handle), ForegroundTimeout), "The file dialog did not take the foreground.");
        KeyboardInput.PressChord(handle, KeyboardInput.Control, KeyA);
        KeyboardInput.TypeText(handle, path);
        KeyboardInput.Press(handle, KeyboardInput.Enter);
    }

    /// <summary>按 Tab 直到條件成立；最多十五次，到不了表示那個控制項不在 Tab 順序中。</summary>
    private static void TabUntil(AppSession session, nint window, Func<bool> reached, string target)
    {
        List<string> visited = [FocusedId(session)];
        for (int i = 0; i < 15 && !reached(); i++)
        {
            KeyboardInput.Press(window, KeyboardInput.Tab);
            visited.Add(FocusedId(session));
        }

        Assert.True(reached(), $"Tab did not reach {target}: " + string.Join(" > ", visited));
    }

    private static string WaitForAnotherThread(Shell shell, string previous)
    {
        string? shown = Wait.Until(() => shell.WaitForThread().Name is { } name && name != previous ? name : null, Timeout);
        Assert.True(shown is not null, "The reading pane did not move on from " + previous);
        return shown!;
    }

    private static AutomationElement[] ComposeWindows(AppSession session) =>
        session.MainWindow.Automation.GetDesktop().FindAllChildren(condition =>
            condition.ByProcessId(session.ProcessId).And(condition.ByAutomationId(ComposeWindowId)));

    private static string FocusedId(AppSession session) =>
        session.FocusedElement() is { } focused ? focused.Properties.AutomationId.ValueOrDefault ?? string.Empty : string.Empty;

    /// <summary>鍵盤焦點在指定識別碼的元素或它的子孫之中。</summary>
    private static bool IsWithin(AppSession session, string automationId) =>
        session.FocusedElement() is { } focused
        && (focused.Properties.AutomationId.ValueOrDefault == automationId
            || session.AncestorsOf(focused).Any(element => element.Properties.AutomationId.ValueOrDefault == automationId));

    /// <summary>以產品的 AI 設定服務寫入：一個本機回送位址的 OpenAI 相容供應者（不需要金鑰與同意）與它的預設模型。</summary>
    private static void ConfigureAi(string directory, Uri endpoint)
    {
        ProfileLayout layout = ProfileLayout.Resolve(directory);
        JsonSettingsStore store = JsonSettingsStore.Open(layout.SettingsFile, TimeProvider.System, NullLogger.Instance);
        var secrets = new DpapiSecretStore(layout, NullLogger<DpapiSecretStore>.Instance);
        var ai = new AiSettingsService(store, secrets, TimeProvider.System, NullLogger<AiSettingsService>.Instance);
        AiProviderSettings provider = ai.AddProvider(AiProviderKind.OpenAiCompatible, "Local", endpoint.ToString(), apiKey: null);
        AiModelProfile model = ai.AddModel(new AiModelProfileDraft(provider.Id, ModelId, "Keyboard model", 32_000, 2_000, AiModelCapabilities.UsageReporting));
        ai.SetDefaultModel(model.Id);
    }
}
