using System.Globalization;
using System.Security.Cryptography.X509Certificates;
using FlaUI.Core.AutomationElements;
using MailDesk.E2E.Tests.Harness;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Smtp;
using MailDesk.ProtocolTesting.Tls;

namespace MailDesk.E2E.Tests;

/// <summary>整個類別共用一個 Dovecot 容器；每個測試以新的帳號隔離。</summary>
public sealed class AccountWizardDovecot : IAsyncLifetime
{
    private DovecotServer? _server;

    public DovecotServer Server => _server ?? throw new InvalidOperationException("The IMAP test server has not been started.");

    public async ValueTask InitializeAsync() => _server = await DovecotServer.StartAsync(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync()
    {
        if (_server is not null)
        {
            await _server.DisposeAsync();
        }
    }
}

/// <summary>
/// 帳號新增精靈：以乾淨的設定檔啟動，經由 UI Automation 的設定數值、叫用與選取（不送按鍵、不搶前景）在 Dovecot 測試伺服器
/// 以手動設定新增帳號，精靈關閉後資料夾窗格出現該帳號、清單出現收件匣的討論串；另以兩種主題擷取精靈每個步驟的畫面。
/// 需要 Docker。
/// </summary>
public sealed class AccountWizardTests(AccountWizardDovecot dovecot) : IClassFixture<AccountWizardDovecot>
{
    // Dovecot 的連接埠只對應到本機的 IPv4 位址
    private const string Loopback = "127.0.0.1";
    private const string DisplayName = "E2E";

    private static readonly TimeSpan SyncTimeout = TimeSpan.FromSeconds(60);

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    private static AppLaunchOptions Options(AppTheme theme) => new()
    {
        Theme = theme,
        PrepareProfile = ProfileSettings.InChinese().Window(20, 20, 1440, 900).Prepare,
    };

    [Fact]
    public async Task A_clean_profile_adds_a_manually_set_up_account_and_shows_the_threads_of_its_inbox()
    {
        ImapTestAccount account = dovecot.Server.CreateAccount();
        string[] subjects = [.. Enumerable.Range(1, 3).Select(index => string.Create(CultureInfo.InvariantCulture, $"精靈端對端測試 {index}"))];
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.AppendAsync("INBOX", subjects.Select((subject, index) => new TestMessageBuilder(index + 1).InTraditionalChinese().WithSubject(subject).Build()), _cancellationToken);
        }

        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        using AppSession session = AppSession.Launch(Options(AppTheme.Light));
        var shell = new Shell(session);
        var wizard = new WizardAutomation(session);
        try
        {
            // 沒有任何帳號：清單的空狀態以「新增帳號」為主要按鈕
            session.FindElement(WizardIds.EmptyStateAddAccount, TimeSpan.FromSeconds(30)).Patterns.Invoke.Pattern.Invoke();
            wizard.WaitForStep("Address");

            wizard.SetText(WizardIds.Address, account.UserName);
            wizard.SetText(WizardIds.DisplayName, DisplayName);
            wizard.Invoke(WizardIds.Next);
            wizard.WaitForStep("ManualSettings");

            wizard.SetServer("Incoming", Loopback, dovecot.Server.Port);
            wizard.SetServer("Outgoing", smtp.Host, smtp.Port);
            Assert.Equal(account.UserName, wizard.Text("MailDesk.AccountWizard.Incoming.UserName"));
            wizard.SetText(WizardIds.Password, account.Password);
            wizard.Invoke(WizardIds.Submit);

            // 檢查通過：精靈關閉，帳號出現在資料夾窗格，初次同步之後選取它的收件匣並列出討論串
            Assert.True(
                Wait.UntilTrue(() => session.TryFindElement(WizardIds.Wizard, TimeSpan.Zero) is null, SyncTimeout),
                "The wizard did not close after the check: " + wizard.Describe());
            Assert.True(
                Wait.UntilTrue(() => FolderPaneNames(session).Contains(DisplayName), SyncTimeout),
                "Folder pane items: " + string.Join(" | ", FolderPaneNames(session)));
            Assert.True(
                Wait.UntilTrue(() => subjects.All(subject => shell.Rows().Any(row => row.Name.Contains(subject, StringComparison.Ordinal))), SyncTimeout),
                "List rows: " + string.Join(" | ", shell.Rows().Select(row => row.Name)));
            Assert.Contains("收件匣", session.FindElement(ShellIds.ListTitle).Name, StringComparison.Ordinal);
            shell.Capture("account-added");

            Assert.Empty(smtp.Messages);
            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("account-added");
            throw;
        }
    }

    [Theory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public async Task Every_step_of_the_wizard_has_an_automation_name_and_is_captured_in_each_theme(AppTheme theme)
    {
        string suffix = theme.ToString().ToLowerInvariant();
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        smtp.RejectAt(SmtpStage.Auth, 535, "5.7.8 Authentication credentials invalid");

        // 拒絕延遲幾秒才送出，檢查中的畫面才擷取得到
        smtp.DelayReply(SmtpStage.Auth, TimeSpan.FromSeconds(4));

        // 自簽憑證的 TLS 中繼：用戶端在交握後就拒絕憑證，不會轉送到上游
        using X509Certificate2 certificate = TestCertificates.CreateSelfSigned("imap.example.net", Loopback);
        await using TlsRelay imap = TlsRelay.Start(smtp.Host, smtp.Port, certificate);

        using AppSession session = AppSession.Launch(Options(theme));
        var shell = new Shell(session);
        var wizard = new WizardAutomation(session);
        try
        {
            // 資料夾窗格底部的「新增帳號」
            session.FindElement(WizardIds.FolderPaneAddAccount, TimeSpan.FromSeconds(30)).Patterns.Invoke.Pattern.Invoke();
            AutomationElement root = session.FindElement(WizardIds.Wizard);
            Assert.Equal("新增帳號", root.Name);
            wizard.WaitForStep("Address");
            wizard.SetText(WizardIds.Address, "someone@gmail.com");
            shell.Capture($"wizard-address-{suffix}");

            // Google 還沒有匯入 OAuth 用戶端：建立與匯入的指引
            wizard.Invoke(WizardIds.Next);
            wizard.WaitForStep("OAuthClientImport");
            session.FindElement("MailDesk.AccountWizard.ImportClientFile");
            shell.Capture($"wizard-oauth-import-{suffix}");
            wizard.Invoke(WizardIds.Back);

            // 需要應用程式專用密碼的供應者：設定說明與密碼
            wizard.WaitForStep("Address");
            wizard.SetText(WizardIds.Address, "someone@yahoo.com.tw");
            wizard.Invoke(WizardIds.Next);
            wizard.WaitForStep("AppPassword");
            session.FindElement(WizardIds.Password);
            shell.Capture($"wizard-app-password-{suffix}");
            wizard.Invoke(WizardIds.Back);

            // 其他網域：手動設定
            wizard.WaitForStep("Address");
            wizard.SetText(WizardIds.Address, "someone@example.com");
            wizard.Invoke(WizardIds.Next);
            wizard.WaitForStep("ManualSettings");
            wizard.SetServer("Incoming", imap.Host, imap.Port, encrypted: true);
            wizard.SetServer("Outgoing", smtp.Host, smtp.Port);
            session.FindElement("MailDesk.AccountWizard.Outgoing.UnencryptedWarning");
            wizard.SetText(WizardIds.Password, "a-wrong-password");
            shell.Capture($"wizard-manual-{suffix}");

            wizard.Invoke(WizardIds.Submit);
            wizard.WaitForStep("Checking");
            Assert.Equal("收信伺服器（IMAP）：檢查中…", session.FindElement("MailDesk.AccountWizard.Incoming.Check").Name);
            shell.Capture($"wizard-checking-{suffix}");
            AutomationElement result = wizard.WaitForStep("CheckResult");
            Assert.Equal("檢查結果", result.Name);
            Assert.Equal("收信伺服器（IMAP）：無法登入", session.FindElement("MailDesk.AccountWizard.Incoming.Check").Name);
            Assert.Equal("寄信伺服器（SMTP）：無法登入", session.FindElement("MailDesk.AccountWizard.Outgoing.Check").Name);
            string fingerprint = wizard.Text("MailDesk.AccountWizard.Incoming.CertificateFingerprint");
            Assert.Equal(TestCertificates.Sha256(certificate), fingerprint.Replace(":", string.Empty, StringComparison.Ordinal).ToLowerInvariant());
            Assert.Equal("CN=imap.example.net", wizard.Text("MailDesk.AccountWizard.Incoming.CertificateSubject"));
            session.FindElement("MailDesk.AccountWizard.Incoming.Trust");
            shell.Capture($"wizard-check-result-{suffix}");

            wizard.Invoke(WizardIds.Close);
            Assert.True(Wait.UntilTrue(() => session.TryFindElement(WizardIds.Wizard, TimeSpan.Zero) is null, TimeSpan.FromSeconds(10)));
            Assert.Empty(smtp.Messages);
            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot($"wizard-{suffix}");
            throw;
        }
    }

    private static string[] FolderPaneNames(AppSession session) =>
        [.. session.FindElement(ShellIds.FolderPane).FindAllDescendants().Select(item => item.Properties.Name.ValueOrDefault ?? string.Empty).Where(name => name.Length > 0)];
}

internal static class WizardIds
{
    public const string Wizard = "MailDesk.AccountWizard";
    public const string Address = "MailDesk.AccountWizard.Address";
    public const string DisplayName = "MailDesk.AccountWizard.DisplayName";
    public const string Password = "MailDesk.AccountWizard.Password";
    public const string Next = "MailDesk.AccountWizard.Next";
    public const string Submit = "MailDesk.AccountWizard.Submit";
    public const string Back = "MailDesk.AccountWizard.Back";
    public const string Close = "MailDesk.AccountWizard.Close";

    /// <summary>空狀態的主要動作以命令的識別字為自動化識別碼。</summary>
    public const string EmptyStateAddAccount = "account.add";

    public const string FolderPaneAddAccount = "MailDesk.FolderPane.AddAccount";
}

/// <summary>以 UI Automation 的設定數值、叫用與選取操作精靈，不送按鍵、不搶前景。</summary>
internal sealed class WizardAutomation(AppSession session)
{
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(30);

    /// <summary>等待指定的步驟出現；步驟的群組以在地化的步驟名稱為自動化名稱。</summary>
    public AutomationElement WaitForStep(string step)
    {
        AutomationElement element = session.FindElement("MailDesk.AccountWizard.Step." + step, StepTimeout);
        Assert.False(string.IsNullOrWhiteSpace(element.Name), $"The {step} step has no automation name.");
        return element;
    }

    public void SetText(string automationId, string value) => session.FindElement(automationId).Patterns.Value.Pattern.SetValue(value);

    public string Text(string automationId) => session.FindElement(automationId).Patterns.Value.Pattern.Value.Value;

    public void Invoke(string automationId) => session.FindElement(automationId).Patterns.Invoke.Pattern.Invoke();

    /// <summary>設定一個伺服器的主機、連接埠與加密方式；加密方式以選取分段控制中的選項完成。</summary>
    public void SetServer(string server, string host, int port, bool encrypted = false)
    {
        string prefix = "MailDesk.AccountWizard." + server;
        SetText(prefix + ".Host", host);
        SetText(prefix + ".Port", port.ToString(CultureInfo.InvariantCulture));
        string option = encrypted ? "SSL/TLS" : "不加密";
        AutomationElement security = session.FindElement(prefix + ".Security");
        AutomationElement choice = security.FindFirstDescendant(condition => condition.ByName(option))
            ?? throw new InvalidOperationException($"The {server} encryption has no option named {option}.");
        choice.Patterns.SelectionItem.Pattern.Select();
    }

    /// <summary>失敗訊息用：精靈目前的步驟與錯誤。</summary>
    public string Describe()
    {
        string step = session.TryFindElement("MailDesk.AccountWizard.StepTitle", TimeSpan.Zero)?.Name ?? "(closed)";
        string error = session.TryFindElement("MailDesk.AccountWizard.Error", TimeSpan.Zero)?.Name ?? "(no error)";
        string incoming = session.TryFindElement("MailDesk.AccountWizard.Incoming.Check", TimeSpan.Zero)?.Name ?? string.Empty;
        string outgoing = session.TryFindElement("MailDesk.AccountWizard.Outgoing.Check", TimeSpan.Zero)?.Name ?? string.Empty;
        return $"step {step}; error {error}; {incoming}; {outgoing}";
    }
}
