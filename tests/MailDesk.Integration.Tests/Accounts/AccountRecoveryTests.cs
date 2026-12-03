using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Integration.Tests.MailKit;
using MailDesk.Integration.Tests.Mime;
using MailDesk.Integration.Tests.Sync;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;
using MailDesk.ProtocolTesting.Smtp;
using MailDesk.ProtocolTesting.Tls;

namespace MailDesk.Integration.Tests.Accounts;

/// <summary>
/// 帳號的錯誤狀態可以由測試觸發，並以用例或使用者的動作恢復：錯誤的密碼 → 需要重新授權 → 重新授權後恢復；
/// 不受信任的憑證 → 需要處理 → 放行後恢復；連線中斷 → 離線 → 重試後恢復。每個狀態的投影提供對應的動作。
/// 也涵蓋以不受信任的憑證新增帳號、停用與啟用。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
[SupportedOSPlatform("windows")]
public sealed class AccountRecoveryTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_rejected_password_needs_reauthorization_and_reauthorizing_resumes_the_sync()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using AccountEnvironment environment = AccountEnvironment.Create(clock);
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        ImapTestAccount imap = fixture.CreateAccount();
        await imap.SeedAsync("INBOX", TestMessageBuilder.CreateMany(3, firstSeed: 1), _cancellationToken);
        AccountId account = await environment.AddAsync(
            AccountEnvironment.PasswordRequest(imap, fixture.Server.Host, fixture.Server.Port, smtp.Host, smtp.Port), imap.Password);
        await environment.WaitForSyncedAsync(account);

        // 使用者在別處改了密碼：保存的密碼不再有效
        SecretId secret = (await environment.Settings.ReadAsync(account, _cancellationToken)).Settings!.Incoming.Secret;
        environment.Secrets.Replace(secret, "an-outdated-password");
        environment.Supervisor.Retry(account);
        AccountSyncStatus blocked = await AdvanceUntilAsync(environment, clock, account, status => status.State == AccountSyncState.NeedsReauthorization, "needs reauthorization");

        AccountStatusView view = AccountStatusProjection.Project(blocked);
        Assert.Equal("AccountStatus_NeedsReauthorization_CredentialRejected", view.MessageKey);
        Assert.Equal([AccountAction.SignInAgain], view.Actions);

        ReauthorizationResult wrong = await environment.UseCases.ReauthorizeWithPasswordAsync(account, "still-a-wrong-password", _cancellationToken);
        Assert.Equal(ReauthorizationOutcome.SignInCheckFailed, wrong.Outcome);
        Assert.Equal("an-outdated-password", Assert.IsType<SecretFound>(environment.Secrets.Read(secret)).Value);

        DateTimeOffset reauthorizedAt = clock.GetUtcNow();
        ReauthorizationResult result = await environment.UseCases.ReauthorizeWithPasswordAsync(account, imap.Password, _cancellationToken);

        Assert.Equal(ReauthorizationOutcome.Reauthorized, result.Outcome);
        Assert.Equal(imap.Password, Assert.IsType<SecretFound>(environment.Secrets.Read(secret)).Value);
        AccountSyncStatus synced = await environment.WaitForSyncedAsync(account, after: reauthorizedAt);
        Assert.Null(synced.Error);
    }

    [Fact]
    public async Task An_undecryptable_password_needs_reauthorization_and_only_reauthorizing_overwrites_it()
    {
        await using AccountEnvironment environment = AccountEnvironment.Create();
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        ImapTestAccount imap = fixture.CreateAccount();
        await imap.SeedAsync("INBOX", TestMessageBuilder.CreateMany(2, firstSeed: 1), _cancellationToken);
        AccountId account = await environment.AddAsync(
            AccountEnvironment.PasswordRequest(imap, fixture.Server.Host, fixture.Server.Port, smtp.Host, smtp.Port), imap.Password);
        await environment.WaitForSyncedAsync(account);

        // 例如換了 Windows 使用者：機密檔案還在，但解不開
        SecretId secret = (await environment.Settings.ReadAsync(account, _cancellationToken)).Settings!.Incoming.Secret;
        string file = Path.Combine(environment.Profile.SecretsDirectory, secret.Value + ".bin");
        byte[] unreadable = [.. Enumerable.Range(0, 64).Select(i => (byte)i)];
        await File.WriteAllBytesAsync(file, unreadable, _cancellationToken);
        environment.Supervisor.SettingsChanged(account);
        AccountSyncStatus blocked = await environment.WaitForAsync(account, status => status.State == AccountSyncState.NeedsReauthorization, "needs reauthorization");

        Assert.Equal(MailErrorReason.SecretUndecryptable, blocked.Error?.Reason);
        Assert.Equal("AccountStatus_NeedsReauthorization_SecretUndecryptable", AccountStatusProjection.Project(blocked).MessageKey);
        Assert.Equal(unreadable, await File.ReadAllBytesAsync(file, _cancellationToken));

        DateTimeOffset reauthorizedAt = DateTimeOffset.UtcNow;
        ReauthorizationResult result = await environment.UseCases.ReauthorizeWithPasswordAsync(account, imap.Password, _cancellationToken);

        Assert.Equal(ReauthorizationOutcome.Reauthorized, result.Outcome);
        Assert.Equal(imap.Password, Assert.IsType<SecretFound>(environment.Secrets.Read(secret)).Value);
        Assert.Equal([secret.Value + ".bin"], Directory.GetFiles(environment.Profile.SecretsDirectory).Select(Path.GetFileName));
        await environment.WaitForSyncedAsync(account, after: reauthorizedAt);
    }

    [Fact]
    public async Task An_untrusted_certificate_needs_attention_and_trusting_it_resumes_the_sync()
    {
        await using AccountEnvironment environment = AccountEnvironment.Create();
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        ImapTestAccount imap = fixture.CreateAccount();
        await imap.SeedAsync("INBOX", TestMessageBuilder.CreateMany(2, firstSeed: 1), _cancellationToken);
        AccountId account = await environment.AddAsync(
            AccountEnvironment.PasswordRequest(imap, fixture.Server.Host, fixture.Server.Port, smtp.Host, smtp.Port), imap.Password);
        await environment.WaitForSyncedAsync(account);

        // 伺服器改用作業系統不信任的憑證
        using X509Certificate2 certificate = TestCertificates.CreateSelfSigned("imap.example.net", "127.0.0.1");
        await using TlsRelay relay = TlsRelay.Start(fixture.Server.Host, fixture.Server.Port, certificate);
        AccountConnectionSettings current = (await environment.Settings.ReadAsync(account, _cancellationToken)).Settings!;
        ServerSettings incoming = current.Incoming;
        Assert.True(await environment.Settings.WriteAsync(
            account,
            new AccountConnectionSettings(
                new ServerSettings(relay.Host, relay.Port, ConnectionSecurity.SslOnConnect, incoming.UserName, incoming.Authentication, incoming.Secret),
                current.Outgoing),
            _cancellationToken));
        environment.Supervisor.SettingsChanged(account);
        AccountSyncStatus blocked = await environment.WaitForAsync(account, status => status.State == AccountSyncState.NeedsAttention, "needs attention");

        AccountStatusView view = AccountStatusProjection.Project(blocked);
        Assert.Equal("AccountStatus_NeedsAttention_CertificateUntrusted", view.MessageKey);
        Assert.Equal([AccountAction.ViewCertificate], view.Actions);
        Assert.Equal(TestCertificates.Sha256(certificate), view.Certificate?.Sha256);

        DateTimeOffset trustedAt = DateTimeOffset.UtcNow;
        CertificateTrustResult result = await environment.UseCases.TrustCertificateAsync(account, MailService.Incoming, view.Certificate!.Sha256, _cancellationToken);

        Assert.Equal(CertificateTrustOutcome.Trusted, result.Outcome);
        Assert.True(result.Check?.Succeeded);
        Assert.Equal(view.Certificate.Sha256, (await environment.Settings.ReadAsync(account, _cancellationToken)).Settings!.Incoming.PinnedCertificate);
        await environment.WaitForSyncedAsync(account, after: trustedAt);
    }

    [Fact]
    public async Task A_lost_connection_is_offline_and_a_retry_after_it_recovers_resumes_the_sync()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using AccountEnvironment environment = AccountEnvironment.Create(clock);
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        await using FaultProxy proxy = FaultProxy.Start(fixture.Server.Host, fixture.Server.Port, ProxyProtocol.Imap);
        bool cut = false;
        proxy.AddRule(new ProxyRule(_ => Volatile.Read(ref cut), ProxyAction.CutBeforeCommand) { Repeat = true });
        ImapTestAccount imap = fixture.CreateAccount();
        await imap.SeedAsync("INBOX", TestMessageBuilder.CreateMany(2, firstSeed: 1), _cancellationToken);
        AccountId account = await environment.AddAsync(AccountEnvironment.PasswordRequest(imap, proxy.Host, proxy.Port, smtp.Host, smtp.Port), imap.Password);
        await environment.WaitForSyncedAsync(account);

        Volatile.Write(ref cut, true);
        environment.Supervisor.Retry(account);
        AccountSyncStatus offline = await environment.WaitForAsync(account, status => status.State == AccountSyncState.Offline, "offline");

        AccountStatusView view = AccountStatusProjection.Project(offline);
        Assert.Equal(MailErrorCategory.Network, offline.Error?.Category);
        Assert.Equal("AccountStatus_Offline_ConnectionFailed", view.MessageKey);
        Assert.Equal([AccountAction.Retry], view.Actions);
        Assert.NotNull(view.NextAttemptAt);

        Volatile.Write(ref cut, false);
        DateTimeOffset retriedAt = clock.GetUtcNow();
        environment.Supervisor.Retry(account);
        await environment.WaitForSyncedAsync(account, after: retriedAt);
    }

    [Fact]
    public async Task Adding_through_an_untrusted_certificate_saves_nothing_until_the_user_pins_it()
    {
        await using AccountEnvironment environment = AccountEnvironment.Create();
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        ImapTestAccount imap = fixture.CreateAccount();
        using X509Certificate2 certificate = TestCertificates.CreateSelfSigned("imap.example.net", "127.0.0.1");
        await using TlsRelay relay = TlsRelay.Start(fixture.Server.Host, fixture.Server.Port, certificate);
        PasswordAccountRequest plain = AccountEnvironment.PasswordRequest(imap, relay.Host, relay.Port, smtp.Host, smtp.Port);
        PasswordAccountRequest request = plain with { Servers = plain.Servers with { Incoming = plain.Servers.Incoming with { Security = ConnectionSecurity.SslOnConnect } } };

        AccountSetupResult failed = await environment.UseCases.AddPasswordAccountAsync(request, imap.Password, _cancellationToken);

        Assert.Equal(AccountSetupOutcome.SignInCheckFailed, failed.Outcome);
        ServerCertificateInfo presented = Assert.IsType<ServerCertificateInfo>(failed.Check?.Incoming.UntrustedCertificate);
        Assert.Equal(TestCertificates.Sha256(certificate), presented.Sha256);
        Assert.True(failed.Check!.Outgoing.Succeeded);
        Assert.Empty(await environment.QueryAsync<long>("SELECT id FROM account"));
        Assert.Empty(Directory.Exists(environment.Profile.SecretsDirectory) ? Directory.GetFiles(environment.Profile.SecretsDirectory) : []);

        AccountSetupResult added = await environment.UseCases.AddPasswordAccountAsync(request with { IncomingPinnedCertificate = presented.Sha256 }, imap.Password, _cancellationToken);

        Assert.Equal(AccountSetupOutcome.Added, added.Outcome);
        AccountId account = added.Account!.Value;
        Assert.Equal(presented.Sha256, (await environment.Settings.ReadAsync(account, _cancellationToken)).Settings!.Incoming.PinnedCertificate);
        await environment.WaitForSyncedAsync(account);
    }

    [Fact]
    public async Task Disabling_stops_the_sync_and_enabling_picks_up_what_changed_meanwhile()
    {
        await using AccountEnvironment environment = AccountEnvironment.Create();
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        await using FaultProxy proxy = FaultProxy.Start(fixture.Server.Host, fixture.Server.Port, ProxyProtocol.Imap);
        ImapTestAccount imap = fixture.CreateAccount();
        await imap.SeedAsync("INBOX", TestMessageBuilder.CreateMany(2, firstSeed: 1), _cancellationToken);
        AccountId account = await environment.AddAsync(AccountEnvironment.PasswordRequest(imap, proxy.Host, proxy.Port, smtp.Host, smtp.Port), imap.Password);
        await environment.WaitForSyncedAsync(account);

        Assert.True(await environment.UseCases.SetEnabledAsync(account, enabled: false, _cancellationToken));

        Assert.Equal(AccountSyncState.Disabled, environment.Supervisor.StatusOf(account)?.State);
        Assert.Equal([AccountAction.Enable], AccountStatusProjection.Project(environment.Supervisor.StatusOf(account)!).Actions);
        Assert.Equal([0L], await environment.QueryAsync<long>("SELECT enabled FROM account WHERE id = @Id", new { Id = account.Value }));
        int connections = proxy.ConnectionCount;
        await imap.SeedAsync("INBOX", TestMessageBuilder.CreateMany(1, firstSeed: 50), _cancellationToken);
        await Task.Delay(300, _cancellationToken);
        Assert.Equal(connections, proxy.ConnectionCount);
        Assert.Equal(2, (await environment.QueryAsync<long>("SELECT id FROM message WHERE account_id = @Id", new { Id = account.Value })).Count);

        DateTimeOffset enabledAt = DateTimeOffset.UtcNow;
        Assert.True(await environment.UseCases.SetEnabledAsync(account, enabled: true, _cancellationToken));

        await environment.WaitForSyncedAsync(account, after: enabledAt);
        Assert.Equal(3, (await environment.QueryAsync<long>("SELECT id FROM message WHERE account_id = @Id", new { Id = account.Value })).Count);
    }

    /// <summary>推進同步的時間，直到帳號發布符合條件的狀態：驗證失敗的重試在 30 秒與 120 秒之後。</summary>
    private static async Task<AccountSyncStatus> AdvanceUntilAsync(
        AccountEnvironment environment,
        ManualClock clock,
        AccountId account,
        Func<AccountSyncStatus, bool> condition,
        string description)
    {
        DateTime deadline = DateTime.UtcNow + SyncHarness.Timeout;
        while (true)
        {
            if (environment.StatusOf(account) is { } status && condition(status))
            {
                return status;
            }

            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for {description}; last status: {environment.StatusOf(account)}");
            clock.Advance(TimeSpan.FromSeconds(10));
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }
}
