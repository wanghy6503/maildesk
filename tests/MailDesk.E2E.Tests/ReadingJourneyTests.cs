using System.Text;
using FlaUI.Core.AutomationElements;
using MailDesk.E2E.Tests.Harness;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;
using MailDesk.ProtocolTesting.Smtp;
using MailKit;
using MimeKit;

namespace MailDesk.E2E.Tests;

/// <summary>
/// 每日收信的唯讀旅程，對真實的 IMAP 伺服器（Dovecot，經過本機的代理）：以乾淨的設定檔新增帳號，初次同步後清單列出收件匣；
/// 開啟一封 HTML 郵件時內文、內嵌圖片與附件都從伺服器取得並顯示；整個過程不改變伺服器上的郵件（沒有寫入類的命令，
/// 郵件也沒有被標為已讀）；伺服器送來新郵件時清單即時出現它，選取與閱讀區維持原樣；重新啟動而伺服器連不上時，
/// 清單與讀過的郵件仍然可以閱讀，帳號顯示無法連線。需要 Docker。
/// </summary>
/// <remarks>
/// 只使用 UI Automation 的樣式（叫用、選取、設定數值），不送出鍵盤或滑鼠輸入、不把視窗帶到前景；
/// 截圖只擷取受測視窗自己的畫面。鍵盤焦點的去向需要前景才能判斷，這裡不驗證。
/// </remarks>
public sealed class ReadingJourneyTests(AccountWizardDovecot dovecot) : IClassFixture<AccountWizardDovecot>
{
    // Dovecot 與代理都只監聽本機的 IPv4 位址
    private const string Loopback = "127.0.0.1";
    private const string DisplayName = "旅程";

    private const string HtmlSubject = "新品發表會的視覺稿";
    private const string HtmlParagraph = "附上發表會主視覺的第二版，細節寫在附件的說明裡。";
    private const string PictureAlt = "主視覺第二版";
    private const string AttachmentStem = "發表會說明";
    private const string ThreadSubject = "下週的部門聚餐";
    private const string LateSubject = "剛寄到的會議通知";
    private const string ConnectionFailed = "無法連線到伺服器，稍後會自動重試。";

    // 會改變伺服器上郵件或資料夾的命令；本 Phase 只讀不寫，任何一個出現都是錯誤
    private static readonly string[] WritingCommands =
        ["STORE", "APPEND", "EXPUNGE", "COPY", "MOVE", "CREATE", "DELETE", "RENAME", "SUBSCRIBE", "UNSUBSCRIBE", "SETMETADATA"];

    private static readonly TimeSpan SyncTimeout = TimeSpan.FromSeconds(60);

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_new_account_is_read_from_the_server_without_changing_it_and_stays_readable_offline()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        DateTimeOffset now = DateTimeOffset.Now;
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.AppendAsync("INBOX", Mailbox(account, now), _cancellationToken);
        }

        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        FaultProxy imap = FaultProxy.Start(dovecot.Server.Host, dovecot.Server.Port, ProxyProtocol.Imap);
        bool proxyDisposed = false;
        try
        {
            using AppSession session = AppSession.Launch(new AppLaunchOptions
            {
                Theme = AppTheme.Light,
                // 自動標已讀會把開啟的郵件標為已讀；這個旅程驗證的是閱讀本身不寫入伺服器
                PrepareProfile = ProfileSettings.InChinese().ManualMarkRead().Window(20, 20, 1440, 900).Prepare,
            });
            var shell = new Shell(session);
            try
            {
                AddAccount(session, account, imap, smtp);

                // 初次同步之後清單列出收件匣的討論串
                Assert.True(
                    Wait.UntilTrue(() => RowNamed(shell, HtmlSubject) is not null && RowNamed(shell, ThreadSubject) is not null, SyncTimeout),
                    "List rows: " + string.Join(" | ", shell.Rows().Select(row => row.Name)));
                Assert.Contains("收件匣", session.FindElement(ShellIds.ListTitle).Name, StringComparison.Ordinal);

                // 開啟 HTML 郵件：內文、內嵌圖片與附件都從伺服器取得
                AutomationElement page = OpenHtmlThread(shell);
                Assert.NotNull(FindContaining(page, AttachmentStem));
                string reading = shell.Capture("journey-reading-light", ShellIds.ReadingPane);
                TestContext.Current.TestOutputHelper?.WriteLine("reading: " + reading);
                ReadingPaneTests.AssertPictureIsOnScreen(reading);

                // 伺服器送來新郵件：清單出現它，原本的選取與閱讀區不變
                await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
                {
                    await seeder.AppendAsync("INBOX", [Late(account, DateTimeOffset.Now)], _cancellationToken);
                }

                Assert.True(
                    Wait.UntilTrue(() => RowNamed(shell, LateSubject) is not null, SyncTimeout),
                    "The new message did not appear in the list: " + string.Join(" | ", shell.Rows().Select(row => row.Name)));
                AutomationElement selected = RowNamed(shell, HtmlSubject)!;
                Assert.True(selected.Patterns.SelectionItem.Pattern.IsSelected.Value, "The new message took the selection away.");
                Assert.False(RowNamed(shell, LateSubject)!.Patterns.SelectionItem.Pattern.IsSelected.Value, "The new message was selected.");
                Assert.Equal(HtmlSubject, session.FindElement(ShellIds.ReadingSubject).Name);
                Assert.NotNull(Find(page, HtmlParagraph));
                shell.Capture("journey-new-mail-light");

                Assert.Equal(0, session.Close());
            }
            catch
            {
                session.TryCaptureDiagnosticScreenshot("journey-online");
                throw;
            }

            // 閱讀不寫入伺服器：沒有寫入類的命令，也沒有郵件被標為已讀
            string[] writes = [.. imap.Transcript.ClientCommands().Where(IsWriting)];
            Assert.True(writes.Length == 0, "Commands that change the server were sent: " + string.Join(" | ", writes));
            await using (ImapSeeder checker = await ImapSeeder.ConnectAsync(account, _cancellationToken))
            {
                FolderState inbox = await checker.GetFolderStateAsync("INBOX", _cancellationToken);
                Assert.Equal(7, inbox.Messages.Count);
                Assert.All(inbox.Messages, message => Assert.False(message.Flags.HasFlag(MessageFlags.Seen), $"Message {message.MessageId} was marked as read."));
            }

            // 伺服器連不上：重新啟動之後清單與讀過的郵件仍然可以閱讀，帳號顯示無法連線
            await imap.DisposeAsync();
            proxyDisposed = true;
            using AppSession offline = session.Relaunch(new AppLaunchOptions { Theme = AppTheme.Dark });
            var offlineShell = new Shell(offline);
            try
            {
                Assert.True(
                    Wait.UntilTrue(() => RowNamed(offlineShell, HtmlSubject) is not null && RowNamed(offlineShell, LateSubject) is not null, TimeSpan.FromSeconds(20)),
                    "The cached list was not shown: " + string.Join(" | ", offlineShell.Rows().Select(row => row.Name)));
                OpenHtmlThread(offlineShell);

                AutomationElement status = offline.FindElement(ShellIds.AccountStatus, TimeSpan.FromSeconds(30));
                Assert.True(
                    Wait.UntilTrue(() => status.Name == ConnectionFailed, SyncTimeout),
                    $"The account status showed '{status.Name}' instead of the connection failure.");

                string cached = offlineShell.Capture("journey-offline-dark", ShellIds.ReadingPane);
                TestContext.Current.TestOutputHelper?.WriteLine("offline: " + cached);
                ReadingPaneTests.AssertPictureIsOnScreen(cached);
                offlineShell.Capture("journey-offline-window-dark");

                Assert.Equal(0, offline.Close());
            }
            catch
            {
                offline.TryCaptureDiagnosticScreenshot("journey-offline");
                throw;
            }
        }
        finally
        {
            if (!proxyDisposed)
            {
                await imap.DisposeAsync();
            }
        }
    }

    /// <summary>以精靈的手動設定新增帳號：收信伺服器是代理，寄信伺服器是腳本化的 SMTP（只做登入檢查）。</summary>
    private static void AddAccount(AppSession session, ImapTestAccount account, FaultProxy imap, ScriptedSmtpServer smtp)
    {
        var wizard = new WizardAutomation(session);
        session.FindElement(WizardIds.EmptyStateAddAccount, TimeSpan.FromSeconds(30)).Patterns.Invoke.Pattern.Invoke();
        wizard.WaitForStep("Address");
        wizard.SetText(WizardIds.Address, account.UserName);
        wizard.SetText(WizardIds.DisplayName, DisplayName);
        wizard.Invoke(WizardIds.Next);
        wizard.WaitForStep("ManualSettings");
        wizard.SetServer("Incoming", Loopback, imap.Port);
        wizard.SetServer("Outgoing", smtp.Host, smtp.Port);
        wizard.SetText(WizardIds.Password, account.Password);
        wizard.Invoke(WizardIds.Submit);
        Assert.True(
            Wait.UntilTrue(() => session.TryFindElement(WizardIds.Wizard, TimeSpan.Zero) is null, SyncTimeout),
            "The wizard did not close after the check: " + wizard.Describe());
    }

    /// <summary>選取 HTML 郵件的討論串，等到閱讀頁顯示它的內文與內嵌圖片。</summary>
    private static AutomationElement OpenHtmlThread(Shell shell)
    {
        AutomationElement row = RowNamed(shell, HtmlSubject) ?? throw new InvalidOperationException("The HTML thread is not in the list.");
        row.Patterns.SelectionItem.Pattern.Select();
        AutomationElement subject = shell.WaitForThread();
        Assert.Equal(HtmlSubject, subject.Name);

        AutomationElement page = shell.Session.FindElement(ShellIds.ReadingPage);
        Assert.True(
            Wait.UntilTrue(() => Find(page, HtmlParagraph) is not null && Find(page, PictureAlt) is not null, SyncTimeout),
            "The reading page did not show the HTML message.");
        Shell.Settle();
        return page;
    }

    private static AutomationElement? RowNamed(Shell shell, string subject) =>
        shell.Rows().FirstOrDefault(row => row.Name.Contains(subject, StringComparison.Ordinal));

    private static AutomationElement? Find(AutomationElement page, string name) =>
        page.FindFirstDescendant(condition => condition.ByName(name));

    private static AutomationElement? FindContaining(AutomationElement page, string text) =>
        page.FindAllDescendants()
            .FirstOrDefault(element => (element.Properties.Name.ValueOrDefault ?? string.Empty).Contains(text, StringComparison.Ordinal));

    /// <summary>命令的動詞；<c>UID</c> 開頭的命令看它後面的那一個。</summary>
    private static bool IsWriting(string command)
    {
        string[] words = command.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        string verb = words.Length > 1 && words[0].Equals("UID", StringComparison.OrdinalIgnoreCase) ? words[1] : words.FirstOrDefault() ?? string.Empty;
        return WritingCommands.Contains(verb, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>收件匣的內容：一封帶內嵌圖片與附件的 HTML 郵件、一個兩封的討論串與三封一般郵件，全部未讀。</summary>
    private static TestMessage[] Mailbox(ImapTestAccount account, DateTimeOffset now) =>
    [
        new TestMessageBuilder(11).InTraditionalChinese().WithDate(now.AddHours(-30)).Build(),
        new TestMessageBuilder(12).InTraditionalChinese().WithDate(now.AddHours(-26)).Build(),
        new TestMessageBuilder(13).InTraditionalChinese().WithDate(now.AddHours(-5)).Build(),
        new TestMessageBuilder(21)
            .WithSubject(ThreadSubject)
            .WithFrom("王小明", "xiaoming.wang@example.com")
            .WithTo(DisplayName, account.UserName)
            .WithMessageId("journey-dinner@example.com")
            .WithTextBody("想約大家下週一起吃飯，週四或週五晚上哪天比較方便？")
            .WithDate(now.AddHours(-4))
            .Build(),
        new TestMessageBuilder(22)
            .WithSubject("Re: " + ThreadSubject)
            .WithFrom("李小華", "xiaohua.li@example.org")
            .WithTo(DisplayName, account.UserName)
            .WithMessageId("journey-dinner-reply@example.org")
            .WithInReplyTo("journey-dinner@example.com")
            .WithReferences("journey-dinner@example.com")
            .WithTextBody("我週四晚上可以，地點交給你決定。\r\n\r\n> 想約大家下週一起吃飯，週四或週五晚上哪天比較方便？")
            .WithDate(now.AddHours(-3))
            .Build(),
        Html(account, now.AddHours(-1)),
    ];

    private static TestMessage Html(ImapTestAccount account, DateTimeOffset date)
    {
        const string contentId = "visual@journey.example";
        var builder = new BodyBuilder
        {
            TextBody = HtmlParagraph,
            HtmlBody = $"""
                <div style="font-family:sans-serif;line-height:1.7">
                  <p>{HtmlParagraph}</p>
                  <p><img src="cid:{contentId}" width="{ReadingMailbox.PictureWidth}" height="{ReadingMailbox.PictureHeight}" alt="{PictureAlt}"></p>
                  <p>麻煩週五前回覆，謝謝！</p>
                </div>
                """,
        };
        MimeEntity picture = builder.LinkedResources.Add(
            "visual.png",
            ReadingMailbox.SolidPng(ReadingMailbox.PictureWidth, ReadingMailbox.PictureHeight, ReadingMailbox.PictureColor),
            new ContentType("image", "png"));
        picture.ContentId = contentId;
        builder.Attachments.Add(AttachmentStem + ".pdf", Encoding.ASCII.GetBytes("%PDF-1.4\n% MailDesk journey attachment\n%%EOF\n"), new ContentType("application", "pdf"));

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("晨曦設計工作室", "studio@example.net"));
        message.To.Add(new MailboxAddress(DisplayName, account.UserName));
        message.Subject = HtmlSubject;
        message.Date = date;
        message.MessageId = "journey-visual@example.net";
        message.Body = builder.ToMessageBody();
        return new TestMessage(message, MessageFlags.None, date);
    }

    private static TestMessage Late(ImapTestAccount account, DateTimeOffset date) =>
        new TestMessageBuilder(31)
            .WithSubject(LateSubject)
            .WithFrom("張三", "san.zhang@example.net")
            .WithTo(DisplayName, account.UserName)
            .WithTextBody("下午兩點的會議改到第三會議室。")
            .WithDate(date)
            .Build();
}
