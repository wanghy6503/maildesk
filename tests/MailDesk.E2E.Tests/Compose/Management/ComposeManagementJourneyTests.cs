using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using MailDesk.E2E.Tests.Harness;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Smtp;
using Microsoft.Data.Sqlite;

namespace MailDesk.E2E.Tests.Compose.Management;

/// <summary>
/// 寄件身分、簽名與範本的旅程，對真實的 IMAP 伺服器（Dovecot）：在管理視窗新增別名並指定預設簽名，新信切換到它時簽名跟著換；
/// 建立範本後從撰寫檢視的選單插入，新信取得範本的主旨。需要 Docker。
/// </summary>
/// <remarks>
/// 只使用 UI Automation 的樣式（叫用、設定數值、選取、展開、關閉視窗），不送出鍵盤或滑鼠輸入。
/// 編輯器在網頁區中，內容無法以樣式輸入，所以簽名與範本的內容是空的；替換與插入的結果以設定檔中草稿的文件核對。
/// </remarks>
public sealed class ComposeManagementJourneyTests(AccountWizardDovecot dovecot) : IClassFixture<AccountWizardDovecot>
{
    private const string ComposeWindowId = "MailDesk.ComposeWindow";
    private const string ManagementWindowId = "MailDesk.ComposeManagement";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task M01_an_alias_added_in_the_management_window_is_chosen_in_a_new_message_and_its_signature_follows()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        string alias = "sales." + account.UserName;
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        using AppSession session = AppSession.Launch(OperationJourneyTests.Options());
        try
        {
            MailAccountSetup.Add(session, account, "身分", dovecot.Server.Port, smtp);

            // 1. 從新信的「更多」選單開啟管理視窗
            OperationJourneyTests.InvokeCommand(session, "mail.compose");
            AutomationElement first = WaitForWindow(session, ComposeWindowId);
            OpenManagement(session, first);
            AutomationElement management = WaitForWindow(session, ManagementWindowId);

            // 2. 簽名頁：新增「個人簽名」與「業務簽名」
            Select(Within(management, "MailDesk.ComposeManagement.Signatures"));
            foreach (string name in new[] { "個人簽名", "業務簽名" })
            {
                Within(management, "MailDesk.ComposeManagement.Signatures.New").Patterns.Invoke.Pattern.Invoke();
                Within(management, "MailDesk.ComposeManagement.Signatures.Name").Patterns.Value.Pattern.SetValue(name);
                Within(management, "MailDesk.ComposeManagement.Signatures.Save").Patterns.Invoke.Pattern.Invoke();
                Assert.True(
                    Wait.UntilTrue(() => Scalar(session.ProfileDirectory, $"SELECT count(*) FROM signature WHERE name = '{name}'") == 1, Timeout),
                    $"The signature '{name}' was not saved.");
            }

            // 3. 寄件身分頁：帳號身分的預設簽名是「個人簽名」；新增別名，預設簽名是「業務簽名」
            Select(Within(management, "MailDesk.ComposeManagement.Identities"));
            AutomationElement list = Within(management, "MailDesk.ComposeManagement.Identities.List");
            AutomationElement accountIdentity = Wait.Until(() => list.FindFirstDescendant(condition => condition.ByControlType(ControlType.ListItem)), Timeout)
                ?? throw new InvalidOperationException("The identity list is empty.");
            accountIdentity.Patterns.SelectionItem.Pattern.Select();
            ChooseInComboBox(Within(management, "MailDesk.ComposeManagement.Identities.Signature"), "個人簽名");
            Within(management, "MailDesk.ComposeManagement.Identities.Save").Patterns.Invoke.Pattern.Invoke();
            Assert.True(
                Wait.UntilTrue(() => Scalar(session.ProfileDirectory, "SELECT count(*) FROM identity i JOIN signature s ON s.id = i.signature_id WHERE i.is_account = 1 AND s.name = '個人簽名'") == 1, Timeout),
                "The account identity did not get its default signature.");

            Within(management, "MailDesk.ComposeManagement.Identities.AddAlias").Patterns.Invoke.Pattern.Invoke();
            Within(management, "MailDesk.ComposeManagement.Identities.Address").Patterns.Value.Pattern.SetValue(alias);
            Within(management, "MailDesk.ComposeManagement.Identities.DisplayName").Patterns.Value.Pattern.SetValue("業務");
            ChooseInComboBox(Within(management, "MailDesk.ComposeManagement.Identities.Signature"), "業務簽名");
            Within(management, "MailDesk.ComposeManagement.Identities.Save").Patterns.Invoke.Pattern.Invoke();
            Assert.True(
                Wait.UntilTrue(() => Scalar(session.ProfileDirectory, $"SELECT count(*) FROM identity i JOIN signature s ON s.id = i.signature_id WHERE i.address = '{alias}' AND s.name = '業務簽名'") == 1, Timeout),
                "The alias was not saved with its default signature.");
            session.CaptureScreenshot("m01-identities", management);
            management.Patterns.Window.Pattern.Close();
            Assert.True(Wait.UntilTrue(() => FindWindow(session, ManagementWindowId) is null, Timeout), "The management window did not close.");

            // 4. 關閉沒有修改的新信（它被刪除），再開一封：帳號身分的預設簽名在內文中
            first.Patterns.Window.Pattern.Close();
            Assert.True(Wait.UntilTrue(() => FindWindow(session, ComposeWindowId) is null, Timeout), "The first compose window did not close.");
            OperationJourneyTests.InvokeCommand(session, "mail.compose");
            AutomationElement compose = WaitForWindow(session, ComposeWindowId);
            long personal = Scalar(session.ProfileDirectory, "SELECT id FROM signature WHERE name = '個人簽名'");
            long sales = Scalar(session.ProfileDirectory, "SELECT id FROM signature WHERE name = '業務簽名'");
            Assert.True(
                Wait.UntilTrue(() => Scalar(session.ProfileDirectory, $"SELECT count(*) FROM draft WHERE state = 'editing' AND document LIKE '%\"id\":\"{personal}\"%'") == 1, Timeout),
                "The new message does not carry the default signature of the account identity.");

            // 5. 寄件者選擇器列出別名；選擇它之後草稿改用別名，簽名換成別名的預設簽名
            ChooseInComboBox(Within(compose, "MailDesk.Compose.From"), "業務 <" + alias + ">");
            Assert.True(
                Wait.UntilTrue(
                    () => Scalar(session.ProfileDirectory, $"SELECT count(*) FROM draft d JOIN identity i ON i.id = d.identity_id WHERE i.address = '{alias}' AND d.document LIKE '%\"id\":\"{sales}\"%' AND d.document NOT LIKE '%\"id\":\"{personal}\"%'") == 1,
                    Timeout),
                "The draft did not switch to the alias and its default signature.");
            session.CaptureScreenshot("m01-compose-alias", compose);

            compose.Patterns.Window.Pattern.Close();
            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("m01");
            throw;
        }
    }
    [Fact]
    public async Task M02_a_template_inserted_from_the_compose_menu_gives_a_new_message_its_subject()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        using AppSession session = AppSession.Launch(OperationJourneyTests.Options());
        try
        {
            MailAccountSetup.Add(session, account, "範本", dovecot.Server.Port, smtp);
            OperationJourneyTests.InvokeCommand(session, "mail.compose");
            AutomationElement compose = WaitForWindow(session, ComposeWindowId);

            // 1. 管理視窗的範本頁：新增「週報」，主旨「本週進度」
            OpenManagement(session, compose);
            AutomationElement management = WaitForWindow(session, ManagementWindowId);
            Select(Within(management, "MailDesk.ComposeManagement.Templates"));
            Within(management, "MailDesk.ComposeManagement.Templates.New").Patterns.Invoke.Pattern.Invoke();
            Within(management, "MailDesk.ComposeManagement.Templates.Name").Patterns.Value.Pattern.SetValue("週報");
            Within(management, "MailDesk.ComposeManagement.Templates.Subject").Patterns.Value.Pattern.SetValue("本週進度");
            Within(management, "MailDesk.ComposeManagement.Templates.Save").Patterns.Invoke.Pattern.Invoke();
            Assert.True(
                Wait.UntilTrue(() => Scalar(session.ProfileDirectory, "SELECT count(*) FROM template WHERE name = '週報' AND subject = '本週進度'") == 1, Timeout),
                "The template was not saved.");
            management.Patterns.Window.Pattern.Close();

            // 2. 撰寫檢視的「更多」→「插入範本」→「週報」：主旨是空的新信取得範本的主旨，不必確認
            Within(compose, "MailDesk.Compose.More").Patterns.Invoke.Pattern.Invoke();
            AutomationElement insert = session.FindElement("compose.insertTemplate", Timeout);
            insert.Patterns.ExpandCollapse.Pattern.Expand();
            AutomationElement item = Wait.Until(() => insert.FindFirstDescendant(condition => condition.ByName("週報")), Timeout)
                ?? throw new InvalidOperationException("The template is not in the insert template menu.");
            item.Patterns.Invoke.Pattern.Invoke();

            AutomationElement subject = Within(compose, "MailDesk.Compose.Subject");
            Assert.True(
                Wait.UntilTrue(() => subject.Patterns.Value.Pattern.Value.Value == "本週進度", Timeout),
                "The subject was not taken from the template: " + subject.Patterns.Value.Pattern.Value.Value);
            Assert.True(Wait.UntilTrue(() => compose.Name == "本週進度", Timeout), "The window title did not follow the subject.");
            AutomationElement local = Within(compose, "MailDesk.Compose.Status.Local");
            Assert.True(Wait.UntilTrue(() => local.Name.StartsWith("已儲存", StringComparison.Ordinal), Timeout), "The draft was not saved: " + local.Name);
            session.CaptureScreenshot("m02-template", compose);

            compose.Patterns.Window.Pattern.Close();
            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("m02");
            throw;
        }
    }

    private static void OpenManagement(AppSession session, AutomationElement compose)
    {
        Within(compose, "MailDesk.Compose.More").Patterns.Invoke.Pattern.Invoke();
        session.FindElement("MailDesk.Compose.Manage", Timeout).Patterns.Invoke.Pattern.Invoke();
    }

    /// <summary>
    /// 等待一個視窗出現。有擁有者的視窗（管理視窗由主視窗擁有）在 UI Automation 的樹中是擁有者的子元素，不是桌面的子元素，
    /// 所以在所有最上層視窗與它們的子孫中尋找。
    /// </summary>
    private static AutomationElement WaitForWindow(AppSession session, string automationId) =>
        session.TryFindElement(automationId, Timeout) ?? throw new InvalidOperationException($"The window '{automationId}' did not appear.");

    private static AutomationElement? FindWindow(AppSession session, string automationId) =>
        session.TryFindElement(automationId, TimeSpan.FromMilliseconds(300));

    private static AutomationElement Within(AutomationElement parent, string automationId) =>
        Wait.Until(() => parent.FindFirstDescendant(condition => condition.ByAutomationId(automationId)), Timeout)
            ?? throw new InvalidOperationException($"'{automationId}' is not in the window.");

    private static void Select(AutomationElement tab) => tab.Patterns.SelectionItem.Pattern.Select();

    /// <summary>展開下拉選單並選取顯示文字等於 <paramref name="text"/> 的項目。</summary>
    private static void ChooseInComboBox(AutomationElement comboBox, string text)
    {
        comboBox.Patterns.ExpandCollapse.Pattern.Expand();
        AutomationElement item = Wait.Until(
                () => comboBox.FindFirstDescendant(condition => condition.ByControlType(ControlType.ListItem).And(condition.ByName(text))),
                Timeout)
            ?? throw new InvalidOperationException($"'{text}' is not in the list.");
        item.Patterns.SelectionItem.Pattern.Select();
        comboBox.Patterns.ExpandCollapse.Pattern.Collapse();
    }

    /// <summary>以唯讀的方式查詢設定檔中的郵件資料庫。</summary>
    private static long Scalar(string profileDirectory, string sql)
    {
        long value;
        using (var connection = new SqliteConnection($"Data Source={Path.Combine(profileDirectory, "mail.db")};Mode=ReadOnly"))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = sql;
            value = Convert.ToInt64(command.ExecuteScalar() ?? 0L, System.Globalization.CultureInfo.InvariantCulture);
        }

        SqliteConnection.ClearAllPools();
        return value;
    }
}
