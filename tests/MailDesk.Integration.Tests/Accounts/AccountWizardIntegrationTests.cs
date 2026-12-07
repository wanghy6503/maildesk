using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Accounts.Providers;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.OAuth;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Tests.OAuth;
using MailDesk.Integration.Tests.Mime;
using MailDesk.Presentation.Accounts;
using MailDesk.Presentation.Commands;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Smtp;
using MailDesk.ProtocolTesting.Tls;
using MailDesk.SyncCli;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Integration.Tests.Accounts;

/// <summary>
/// 帳號新增精靈的 ViewModel 接上真正的帳號用例：以手動設定在 Dovecot 新增帳號並開始初次同步；自簽憑證的 TLS 中繼觸發
/// 不受信任的憑證，信任後新增成功並保存指紋；OAuth 以假的授權伺服器與以 HTTP 跟隨授權網址的「瀏覽器」走完授權碼交換。
/// </summary>
/// <remarks>
/// Dovecot 測試伺服器只接受密碼（PLAIN、LOGIN），沒有 XOAUTH2，所以 OAuth 的情境只能走到登入檢查：登入成功、收信伺服器的驗證失敗。
/// 檢查只登入，不寄出任何郵件：每個情境都確認 SMTP 測試伺服器沒有收到郵件。
/// </remarks>
[Collection(nameof(ProcessWideMimeSettings))]
[SupportedOSPlatform("windows")]
public sealed class AccountWizardIntegrationTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_manually_set_up_account_is_added_through_the_wizard_and_its_first_sync_starts()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        await using AccountEnvironment environment = AccountEnvironment.Create();
        var wizard = new WizardDriver(environment.UseCases, environment.Clients);

        await wizard.EnterAddressAsync(account.UserName);
        Assert.Equal(AccountWizardStep.ManualSettings, wizard.Wizard.Step);
        wizard.SetServers(fixture.Server.Host, fixture.Server.Port, ConnectionSecurity.None, smtp.Host, smtp.Port, ConnectionSecurity.None);
        wizard.TypePassword(account.Password);
        await wizard.Wizard.SubmitCommand.ExecuteAsync(null);

        AccountAddedEventArgs added = Assert.Single(wizard.Added);
        Assert.Equal(AccountSetupOutcome.Added, added.Outcome);
        Assert.False(wizard.Wizard.IsOpen);
        AccountSettingsReadResult settings = await environment.Settings.ReadAsync(added.Account, _cancellationToken);
        Assert.True(settings.IsLoaded);
        Assert.Equal(fixture.Server.Port, settings.Settings.Incoming.Port);
        Assert.Equal(account.UserName, settings.Settings.Incoming.UserName);
        await environment.WaitForSyncedAsync(added.Account);
        Assert.Empty(smtp.Messages);
    }

    [Fact]
    public async Task An_untrusted_certificate_is_shown_and_the_account_is_added_once_the_user_trusts_it()
    {
        ImapTestAccount account = fixture.CreateAccount();
        using X509Certificate2 certificate = TestCertificates.CreateSelfSigned("imap.example.net", "127.0.0.1");
        await using TlsRelay imap = TlsRelay.Start(fixture.Server.Host, fixture.Server.Port, certificate);
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        await using AccountEnvironment environment = AccountEnvironment.Create();
        var wizard = new WizardDriver(environment.UseCases, environment.Clients);

        await wizard.EnterAddressAsync(account.UserName);
        wizard.SetServers(imap.Host, imap.Port, ConnectionSecurity.SslOnConnect, smtp.Host, smtp.Port, ConnectionSecurity.None);
        wizard.TypePassword(account.Password);
        await wizard.Wizard.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(AccountWizardStep.CheckResult, wizard.Wizard.Step);
        Assert.Equal(ServerCheckStatus.Failed, wizard.Wizard.IncomingCheck.Status);
        Assert.Equal(ServerCheckStatus.Succeeded, wizard.Wizard.OutgoingCheck.Status);
        CertificateDetails shown = Assert.IsType<CertificateDetails>(wizard.Wizard.IncomingCheck.Certificate);
        Assert.Equal("CN=imap.example.net", shown.Subject);
        Assert.Equal(TestCertificates.Sha256(certificate), shown.Sha256);
        Assert.Empty(await environment.QueryAsync<long>("SELECT id FROM account"));

        await wizard.Wizard.IncomingCheck.TrustCertificateCommand.ExecuteAsync(null);

        AccountAddedEventArgs added = Assert.Single(wizard.Added);
        AccountSettingsReadResult settings = await environment.Settings.ReadAsync(added.Account, _cancellationToken);
        Assert.True(settings.IsLoaded);
        Assert.Equal(TestCertificates.Sha256(certificate), settings.Settings.Incoming.PinnedCertificate);
        Assert.Null(settings.Settings.Outgoing.PinnedCertificate);
        await environment.WaitForSyncedAsync(added.Account);
        Assert.Empty(smtp.Messages);
    }

    [Fact]
    public async Task OAuth_signs_in_through_the_fake_authorization_server_and_reaches_the_check_where_Dovecot_rejects_XOAUTH2()
    {
        using X509Certificate2 imapCertificate = TestCertificates.CreateSelfSigned("imap.example.net", "127.0.0.1");
        using X509Certificate2 smtpCertificate = TestCertificates.CreateSelfSigned("smtp.example.net", "127.0.0.1");
        await using TlsRelay imap = TlsRelay.Start(fixture.Server.Host, fixture.Server.Port, imapCertificate);
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        await using TlsRelay smtpRelay = TlsRelay.Start(smtp.Host, smtp.Port, smtpCertificate);
        const string clientId = "fictional-desktop-client.example.com";
        string clientSecret = "fictional-client-secret-" + Guid.NewGuid().ToString("N");
        var server = new FakeAuthorizationServer(new OAuthClientRegistration(OAuthProvider.Google, clientId, SecretId.New(), null), clientSecret)
        {
            Address = "someone@gmail.com",
        };
        await using OAuthEnvironment environment = OAuthEnvironment.Create(server);

        // 真實的 Google 伺服器無法用於測試：用例依供應者的描述帶入伺服器，所以把描述換成指向本機 TLS 中繼的同一個 OAuth 供應者，
        // 並帶上兩個中繼的憑證指紋（等同使用者已在檢查結果中信任它們）
        var redirected = new RedirectingAccountUseCases(
            environment.UseCases,
            new MailProviderDescriptor(
                "localgoogle",
                "Google",
                AuthenticationMethod.OAuth2,
                OAuthProvider.Google,
                requiresAppPassword: false,
                new ServerEndpoint(imap.Host, imap.Port, ConnectionSecurity.SslOnConnect),
                new ServerEndpoint(smtpRelay.Host, smtpRelay.Port, ConnectionSecurity.SslOnConnect),
                UserNameForm.FullAddress,
                ["gmail.com"]),
            TestCertificates.Sha256(imapCertificate),
            TestCertificates.Sha256(smtpCertificate));
        var wizard = new WizardDriver(redirected, environment.Clients);
        wizard.Platform.ClientFile = $$$"""{"installed":{"client_id":"{{{clientId}}}","client_secret":"{{{clientSecret}}}"}}""";

        await wizard.EnterAddressAsync("someone@gmail.com");
        Assert.Equal(AccountWizardStep.OAuthClientImport, wizard.Wizard.Step);
        await wizard.Wizard.ImportClientFileCommand.ExecuteAsync(null);
        Assert.Equal(AccountWizardStep.OAuthSignIn, wizard.Wizard.Step);
        Assert.NotNull(await environment.Clients.GetAsync(OAuthProvider.Google, _cancellationToken));

        await wizard.Wizard.SignInCommand.ExecuteAsync(null);

        // 登入成功：瀏覽器替身跟隨了授權網址，接收器收到轉址，授權碼換到了 refresh token，之後才做得到登入檢查
        Assert.Equal(1, environment.Browser.Followed);
        Assert.Equal(["authorization_code"], server.GrantTypes);
        Assert.Equal(AccountWizardStep.CheckResult, wizard.Wizard.Step);
        Assert.Equal(ServerCheckStatus.Failed, wizard.Wizard.IncomingCheck.Status);
        Assert.Null(wizard.Wizard.IncomingCheck.Certificate);

        // Dovecot 以 NO 拒絕不支援的 AUTHENTICATE XOAUTH2，分類為伺服器拒絕了憑證
        Assert.Equal(MailErrorReason.CredentialRejected, redirected.LastResult?.Check?.Incoming.Error?.Reason);
        Assert.Equal(MailErrorCategory.Authentication, redirected.LastResult?.Check?.Incoming.Error?.Category);
        Assert.NotNull(wizard.Wizard.IncomingCheck.ReasonText);
        Assert.Empty(wizard.Added);

        // 檢查失敗時用例刪除剛建立的 refresh token 與複製的用戶端密鑰，只剩下登錄自己的密鑰
        Assert.Empty(await environment.QueryAsync<long>("SELECT id FROM account"));
        IReadOnlySet<SecretId> registered = await environment.Clients.ListSecretsAsync(_cancellationToken);
        Assert.Equal(registered.Select(secret => secret.Value + ".bin").Order(), environment.SecretFiles().Order());
        Assert.Empty(smtp.Messages);
    }

    /// <summary>
    /// 把 OAuth 請求的供應者換成指向本機測試伺服器的描述並帶上指紋，其餘原樣交給真正的用例；記下最後一次的結果供斷言。
    /// </summary>
    private sealed class RedirectingAccountUseCases(IAccountUseCases inner, MailProviderDescriptor provider, string incomingPin, string outgoingPin) : IAccountUseCases
    {
        public AccountSetupResult? LastResult { get; private set; }

        public Task<AccountSetupResult> AddPasswordAccountAsync(PasswordAccountRequest request, string password, CancellationToken cancellationToken = default) =>
            inner.AddPasswordAccountAsync(request, password, cancellationToken);

        public async Task<AccountSetupResult> AddOAuthAccountAsync(OAuthAccountRequest request, Action<OAuthAuthorizationStarted>? authorizationStarted = null, CancellationToken cancellationToken = default)
        {
            LastResult = await inner.AddOAuthAccountAsync(
                new OAuthAccountRequest(provider, request.DisplayName) { IncomingPinnedCertificate = incomingPin, OutgoingPinnedCertificate = outgoingPin },
                authorizationStarted,
                cancellationToken);
            return LastResult;
        }

        public Task<bool> SetEnabledAsync(AccountId account, bool enabled, CancellationToken cancellationToken = default) => inner.SetEnabledAsync(account, enabled, cancellationToken);

        public Task<AccountRemovalResult> RemoveAccountAsync(AccountId account) => inner.RemoveAccountAsync(account);

        public Task<ReauthorizationResult> ReauthorizeWithPasswordAsync(AccountId account, string password, CancellationToken cancellationToken = default) =>
            inner.ReauthorizeWithPasswordAsync(account, password, cancellationToken);

        public Task<ReauthorizationResult> ReauthorizeWithOAuthAsync(AccountId account, Action<OAuthAuthorizationStarted>? authorizationStarted = null, CancellationToken cancellationToken = default) =>
            inner.ReauthorizeWithOAuthAsync(account, authorizationStarted, cancellationToken);

        public Task<CertificateTrustResult> TrustCertificateAsync(AccountId account, MailService service, string sha256, CancellationToken cancellationToken = default) =>
            inner.TrustCertificateAsync(account, service, sha256, cancellationToken);

        public Task<bool> RenameAsync(AccountId account, string displayName, CancellationToken cancellationToken = default) => inner.RenameAsync(account, displayName, cancellationToken);

        public Task<bool> SetIdentityColorAsync(AccountId account, int identityColor, CancellationToken cancellationToken = default) => inner.SetIdentityColorAsync(account, identityColor, cancellationToken);

        public Task ReorderAsync(IReadOnlyList<AccountId> order, CancellationToken cancellationToken = default) => inner.ReorderAsync(order, cancellationToken);
    }
}

/// <summary>以真正的依賴之外的最小替身驅動精靈：檔案選擇回傳指定的內容、密碼欄位由測試填入，記下加入的帳號。</summary>
internal sealed class WizardDriver
{
    public WizardDriver(IAccountUseCases accounts, IOAuthClientRegistry clients)
    {
        Wizard = new AccountWizardViewModel(accounts, clients, Platform, TimeProvider.System, new NoPresenter());
        Wizard.AccountAdded += (_, e) => Added.Add(e);
        Wizard.Open();
        Wizard.PasswordInput = Password;
    }

    public AccountWizardViewModel Wizard { get; }

    public FilePlatform Platform { get; } = new();

    public PasswordField Password { get; } = new();

    public List<AccountAddedEventArgs> Added { get; } = [];

    public async Task EnterAddressAsync(string address)
    {
        Wizard.EmailAddress = address;
        await Wizard.NextCommand.ExecuteAsync(null);
    }

    public void SetServers(string imapHost, int imapPort, ConnectionSecurity imapSecurity, string smtpHost, int smtpPort, ConnectionSecurity smtpSecurity)
    {
        Wizard.Incoming.Host = imapHost;
        Wizard.Incoming.PortText = imapPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Wizard.Incoming.Security = imapSecurity;
        Wizard.Outgoing.Host = smtpHost;
        Wizard.Outgoing.PortText = smtpPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Wizard.Outgoing.Security = smtpSecurity;
    }

    public void TypePassword(string password)
    {
        Password.Value = password;
        Wizard.HasPassword = true;
    }

    internal sealed class FilePlatform : IAccountWizardPlatform
    {
        public string? ClientFile { get; set; }

        public Task<string?> PickClientFileAsync(CancellationToken cancellationToken) => Task.FromResult(ClientFile);

        public bool CopyText(string text) => true;

        public bool OpenWebPage(Uri address) => true;
    }

    internal sealed class PasswordField : IPasswordInput
    {
        public string Value { get; set; } = string.Empty;

        public string ReadPassword() => Value;
    }

    private sealed class NoPresenter : IOverlayPresenter
    {
        public void Show(OverlayViewModel overlay)
        {
        }
    }
}

/// <summary>
/// 取代系統瀏覽器的啟動器：被要求開啟授權網址時，由假的授權伺服器授權，再像瀏覽器一樣以 HTTP 前往它轉回的本機轉址網址。
/// </summary>
internal sealed class FollowingBrowser(FakeAuthorizationServer server) : ISystemBrowser
{
    private int _followed;

    public int Followed => Volatile.Read(ref _followed);

    public bool TryOpen(Uri uri)
    {
        // 授權流程在開啟瀏覽器之後才開始等待轉址，所以在背景跟隨，不阻擋呼叫端
        _ = Task.Run(async () =>
        {
            Uri redirect = server.Authorize(uri);

            // 在送出轉址之前計數：登入只有在轉址送達之後才會完成，所以登入完成時一定看得到這次計數
            Interlocked.Increment(ref _followed);
            using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
            using HttpResponseMessage response = await client.GetAsync(redirect);
        });
        return true;
    }
}

/// <summary>
/// OAuth 情境的環境：暫存的設定檔目錄，以命令列診斷的組合建立（與應用程式相同的註冊方法），但瀏覽器換成 <see cref="FollowingBrowser"/>、
/// 權杖請求送往假的授權伺服器。帳號新增後不啟動同步。
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class OAuthEnvironment : IAsyncDisposable
{
    private OAuthEnvironment(ProfileLayout profile, ServiceProvider services, FollowingBrowser browser)
    {
        Profile = profile;
        Services = services;
        Browser = browser;
    }

    public ProfileLayout Profile { get; }

    public ServiceProvider Services { get; }

    public FollowingBrowser Browser { get; }

    public IAccountUseCases UseCases => Services.GetRequiredService<IAccountUseCases>();

    public IOAuthClientRegistry Clients => Services.GetRequiredService<IOAuthClientRegistry>();

    public static OAuthEnvironment Create(FakeAuthorizationServer server)
    {
        ProfileLayout profile = ProfileLayout.Resolve(Path.Combine(Path.GetTempPath(), "maildesk-account-tests", Guid.NewGuid().ToString("N")));
        profile.EnsureCreated();
        var browser = new FollowingBrowser(server);
        ServiceProvider services = SyncCliServices.Build(profile, logger: null, protocolLog: null, services =>
        {
            services.AddSingleton<ISystemBrowser>(browser);
            services.AddSingleton(provider => new OAuthTokenManager(
                new HttpClient(new FakeAuthorizationServers(server)),
                provider.GetRequiredService<ISecretStore>(),
                TimeProvider.System,
                provider.GetRequiredService<ILogger<OAuthTokenManager>>()));
        });
        services.GetRequiredService<MigrationRunner>().Migrate();
        return new OAuthEnvironment(profile, services, browser);
    }

    public IEnumerable<string> SecretFiles() =>
        Directory.Exists(Profile.SecretsDirectory) ? Directory.EnumerateFiles(Profile.SecretsDirectory).Select(file => Path.GetFileName(file)) : [];

    public Task<List<T>> QueryAsync<T>(string sql) =>
        Services.GetRequiredService<IStorageReader>().ReadAsync((connection, transaction) => connection.Query<T>(sql, transaction: transaction).AsList(), TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync();
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(Profile.Root, recursive: true);
        }
        catch (IOException)
        {
            // 防毒或索引服務暫時開著檔案時留給系統清理暫存目錄
        }
    }
}
