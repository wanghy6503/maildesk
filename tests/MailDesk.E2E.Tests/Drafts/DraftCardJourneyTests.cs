using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using MailDesk.E2E.Tests.Harness;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Smtp;

namespace MailDesk.E2E.Tests.Drafts;

/// <summary>
/// 閱讀區的逐封命令與草稿卡片，對真實的 IMAP 伺服器（Dovecot）：以鍵盤把焦點移到討論串的第二封郵件後按它卡片上的「回覆」，
/// 回覆的是那一封（撰寫檢視的收件者是第二封的寄件者）；回覆產生的草稿在閱讀區是草稿卡片，「繼續編輯」開啟同一份草稿、
/// 「捨棄」讓它消失並以短暫通知提供復原。需要 Docker。
/// </summary>
/// <remarks>
/// 鍵盤的路徑需要真正的鍵盤輸入與前景，在有人使用的桌面上會打斷對方，所以標為明確執行（<c>--explicit only</c>）；
/// 只在開始時要求一次前景，每送出一個按鍵之前都確認前景仍然是受測視窗。草稿卡片的路徑只使用 UI Automation 的叫用。
/// </remarks>
public sealed class DraftCardJourneyTests(AccountWizardDovecot dovecot) : IClassFixture<AccountWizardDovecot>
{
    private const string Subject = "季度預算的討論";
    private const string FirstSender = "first.sender@example.org";
    private const string SecondSender = "second.sender@example.net";
    private const string ThirdSender = "third.sender@example.com";
    private const string Reply = "回覆";
    private const string ContinueDraft = "繼續編輯";
    private const string DiscardDraft = "捨棄";
    private const string CardList = "討論串中的郵件";

    private static readonly TimeSpan ForegroundTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact(Explicit = true)]
    public async Task J01_by_keyboard_reply_on_the_second_message_replies_to_that_message()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        await SeedAsync(account, "d01k");

        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        using AppSession session = AppSession.Launch(Options());
        var shell = new Shell(session);
        try
        {
            MailAccountSetup.Add(session, account, "草稿", dovecot.Server.Port, smtp);
            AutomationElement page = OpenThread(shell);

            if (!KeyboardInput.TryBringToForeground(session.MainWindowHandle, ForegroundTimeout))
            {
                throw new ForegroundLostException("The window under test could not be brought to the foreground; the keyboard path was not run.");
            }

            // F6 移到閱讀區：焦點在第一張卡片；向下移到第二張卡片，Tab 到它標頭上的第一個動作（回覆），Enter
            for (int i = 0; i < 7 && shell.FocusedRegion() != "Reading"; i++)
            {
                KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.F6);
            }

            Assert.Equal("Reading", shell.FocusedRegion());

            // 區域切換之後，瀏覽器要再過一會兒才把鍵盤焦點交給第一張卡片；在那之前送出的按鍵會被忽略
            Assert.True(
                Wait.UntilTrue(() => IsWithin(Cards(page)[0], session.FocusedElement()), Timeout),
                $"The focus did not settle on the first card after moving to the reading region: '{session.FocusedElement()?.Name}'.");
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Down);
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Tab);
            Assert.True(
                Wait.UntilTrue(() => session.FocusedElement()?.Name == Reply && IsWithin(Cards(page)[1], session.FocusedElement()), Timeout),
                $"The focus is on '{session.FocusedElement()?.Name}', not on the reply button of the second card.");
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Enter);

            // 撰寫檢視的收件者是第二封郵件的寄件者，不是最後一封的
            AutomationElement to = session.FindElement("MailDesk.Compose.To", Timeout);
            Assert.True(
                Wait.UntilTrue(() => Text(to).Contains(SecondSender, StringComparison.Ordinal), Timeout),
                "The reply is not addressed to the second message: " + Text(to));
            Assert.DoesNotContain(ThirdSender, Text(to), StringComparison.Ordinal);

            // 回覆的草稿以草稿卡片出現在第二封之後
            Assert.True(
                Wait.UntilTrue(() => Cards(page) is { Length: 4 } cards && Find(cards[2], ContinueDraft) is not null, Timeout),
                "The reply draft did not appear as a draft card after the second message: " + Describe(page));
            shell.Capture("draft-reply-to-second", ShellIds.ReadingPane);

            Assert.Equal(0, session.Close());
        }
        catch (ForegroundLostException exception)
        {
            Assert.Skip($"Not verified: {exception.Message}");
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("draft-keyboard-reply");
            throw;
        }
    }

    [Fact(Explicit = true)]
    public async Task J02_a_draft_card_continues_editing_the_same_draft_and_discards_it_with_undo()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        await SeedAsync(account, "d02");

        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        using AppSession session = AppSession.Launch(Options());
        var shell = new Shell(session);
        try
        {
            MailAccountSetup.Add(session, account, "草稿", dovecot.Server.Port, smtp);
            AutomationElement page = OpenThread(shell);

            // 以叫用按下第一封的「回覆」：撰寫檢視開啟，草稿卡片出現在第一封之後
            Invoke(Cards(page)[0], Reply);
            AutomationElement to = session.FindElement("MailDesk.Compose.To", Timeout);
            Assert.True(Wait.UntilTrue(() => Text(to).Contains(FirstSender, StringComparison.Ordinal), Timeout), "The reply is not addressed to the first message.");
            Assert.True(
                Wait.UntilTrue(() => Cards(page) is { Length: 4 } cards && Find(cards[1], ContinueDraft) is not null, Timeout),
                "The draft card did not appear: " + Describe(page));

            // 繼續編輯：同一份草稿已經開啟時啟用那一個，不開第二個撰寫檢視
            Invoke(Cards(page)[1], ContinueDraft);
            Shell.Settle();
            Assert.Single(session.MainWindow.FindAllDescendants(condition => condition.ByAutomationId("MailDesk.Compose.To")));

            // 捨棄：草稿卡片消失，短暫通知提供復原；復原之後卡片回來
            Invoke(Cards(page)[1], DiscardDraft);
            OperationJourneyTests.AssertToast(session, "已捨棄草稿", withUndo: true);
            Assert.True(Wait.UntilTrue(() => Cards(page).Length == 3, Timeout), "The discarded draft card stayed: " + Describe(page));
            session.FindElement("Toast.Action", Timeout).Patterns.Invoke.Pattern.Invoke();
            OperationJourneyTests.AssertToast(session, "已復原草稿", withUndo: false);
            Assert.True(
                Wait.UntilTrue(() => Cards(page) is { Length: 4 } cards && Find(cards[1], ContinueDraft) is not null, Timeout),
                "The restored draft card did not come back: " + Describe(page));

            // 再捨棄一次並讓通知過期：卡片不再回來
            Invoke(Cards(page)[1], DiscardDraft);
            OperationJourneyTests.AssertToast(session, "已捨棄草稿", withUndo: true);
            Assert.True(Wait.UntilTrue(() => OperationJourneyTests.ToastText(session) is null, TimeSpan.FromSeconds(20)), "The undo notice did not expire.");
            Assert.Equal(3, Cards(page).Length);

            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("draft-card");
            throw;
        }
    }

    private static AppLaunchOptions Options() => new()
    {
        Theme = AppTheme.Light,
        PrepareProfile = ProfileSettings.InChinese().ManualMarkRead().Window(20, 20, 1440, 900).Prepare,
    };

    /// <summary>收件匣中一個三封的討論串，三位寄件者不同，全部未讀（因此三張卡片都展開、都有動作）。</summary>
    private async Task SeedAsync(ImapTestAccount account, string prefix)
    {
        DateTimeOffset now = DateTimeOffset.Now;
        string first = $"{prefix}-1@example.org";
        string second = $"{prefix}-2@example.net";
        TestMessage[] messages =
        [
            new TestMessageBuilder(301).WithSubject(Subject).WithFrom("第一位", FirstSender).WithTo("收件者", account.UserName)
                .WithMessageId(first).WithTextBody("第一封的內文").WithDate(now.AddHours(-3)).Build(),
            new TestMessageBuilder(302).WithSubject("Re: " + Subject).WithFrom("第二位", SecondSender).WithTo("收件者", account.UserName)
                .WithMessageId(second).WithInReplyTo(first).WithReferences(first).WithTextBody("第二封的內文").WithDate(now.AddHours(-2)).Build(),
            new TestMessageBuilder(303).WithSubject("Re: " + Subject).WithFrom("第三位", ThirdSender).WithTo("收件者", account.UserName)
                .WithMessageId($"{prefix}-3@example.com").WithInReplyTo(second).WithReferences(first, second).WithTextBody("第三封的內文").WithDate(now.AddHours(-1)).Build(),
        ];
        await using ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken);
        await seeder.AppendAsync("INBOX", messages, _cancellationToken);
    }

    /// <summary>選取討論串，等到閱讀頁列出三張卡片。</summary>
    private static AutomationElement OpenThread(Shell shell)
    {
        Assert.True(
            Wait.UntilTrue(() => shell.Rows().Any(row => row.Name.Contains(Subject, StringComparison.Ordinal)), Timeout),
            "List rows: " + string.Join(" | ", shell.Rows().Select(row => row.Name)));
        shell.Rows().First(row => row.Name.Contains(Subject, StringComparison.Ordinal)).Patterns.SelectionItem.Pattern.Select();
        shell.WaitForThread();
        AutomationElement page = shell.Session.FindElement(ShellIds.ReadingPage);
        Assert.True(Wait.UntilTrue(() => Cards(page).Length == 3, Timeout), "The reading page did not list three cards: " + Describe(page));
        Shell.Settle();
        return page;
    }

    /// <summary>閱讀頁卡片清單中的卡片（摺疊群組除外），依顯示順序。</summary>
    private static AutomationElement[] Cards(AutomationElement page) =>
        page.FindFirstDescendant(condition => condition.ByControlType(ControlType.List).And(condition.ByName(CardList))) is { } list
            ? [.. list.FindAllChildren(condition => condition.ByControlType(ControlType.ListItem))
                .Where(item => item.FindFirstDescendant(condition => condition.ByControlType(ControlType.Button)) is not null)]
            : [];

    private static AutomationElement? Find(AutomationElement card, string name) =>
        card.FindFirstDescendant(condition => condition.ByControlType(ControlType.Button).And(condition.ByName(name)));

    private static void Invoke(AutomationElement card, string name) =>
        (Find(card, name) ?? throw new InvalidOperationException($"The card has no '{name}' button.")).Patterns.Invoke.Pattern.Invoke();

    private static bool IsWithin(AutomationElement container, AutomationElement? element) =>
        element is not null && container.FindAllDescendants().Any(descendant => descendant.Equals(element));

    private static string Text(AutomationElement element) =>
        string.Join(" ", element.FindAllDescendants().Select(child => child.Properties.Name.ValueOrDefault).Where(name => !string.IsNullOrWhiteSpace(name)));

    private static string Describe(AutomationElement page) =>
        string.Join(" | ", Cards(page).Select(card => string.Join(" ", card.FindAllDescendants().Select(child => child.Properties.Name.ValueOrDefault).Where(name => !string.IsNullOrWhiteSpace(name)))));
}
