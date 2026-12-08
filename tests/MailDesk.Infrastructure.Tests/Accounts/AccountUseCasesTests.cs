using MailDesk.Core.Accounts;
using MailDesk.Core.Accounts.Providers;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Tests.OAuth;

namespace MailDesk.Infrastructure.Tests.Accounts;

/// <summary>
/// 帳號的用例：新增（密碼與 OAuth）、檢查失敗與取消時刪除剛建立的機密、重新連線取代舊的機密、停用與啟用、
/// 重新授權（位址不符時不寫入、成功時取代無法解密的機密）、放行憑證，以及移除時的順序。
/// 登入檢查與同步以替身代替；整合測試以 Dovecot 與真正的同步執行者再驗證一次。
/// </summary>
public sealed class AccountUseCasesTests : IAsyncLifetime
{
    private const string Fingerprint = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";

    private readonly AccountUseCaseHarness _harness = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _harness.DisposeAsync();

    [Fact]
    public async Task A_password_account_stores_the_password_before_the_check_and_is_created_with_its_settings_in_one_step()
    {
        AccountSetupResult result = await _harness.UseCases.AddPasswordAccountAsync(AccountUseCaseHarness.PasswordRequest(), AccountUseCaseHarness.Password, Token);

        Assert.Equal(AccountSetupOutcome.Added, result.Outcome);
        AccountId account = Assert.IsType<AccountId>(result.Account);
        Assert.Equal([AccountUseCaseHarness.Password], _harness.Check.SecretValuesSeen);
        Assert.Equal(("user@example.com", "User", "imap", 1L), _harness.AccountRow(account));

        AccountConnectionSettings settings = await _harness.SettingsOfAsync(account);
        Assert.Equal(_harness.Check.Checked.Single(), settings);
        Assert.Equal(settings.Incoming.Secret, settings.Outgoing.Secret);
        Assert.Equal(("imap.example.com", 993, AuthenticationMethod.Password), (settings.Incoming.Host, settings.Incoming.Port, settings.Incoming.Authentication));
        Assert.Equal(AccountUseCaseHarness.Password, _harness.Secrets.ValueOf(settings.Incoming.Secret));
        Assert.Equal([settings.Incoming.Secret], _harness.AddedSecrets);
        Assert.Equal([$"start:{account.Value}"], _harness.Sync.Calls);
    }

    [Fact]
    public async Task A_failed_check_deletes_the_new_secret_and_writes_nothing()
    {
        var error = new MailError(MailErrorReason.CredentialRejected, "AUTHENTICATIONFAILED");
        _harness.Check.Respond = _ => FakeSignInCheck.Failure(MailService.Incoming, error);

        AccountSetupResult result = await _harness.UseCases.AddPasswordAccountAsync(AccountUseCaseHarness.PasswordRequest(), AccountUseCaseHarness.Password, Token);

        Assert.Equal(AccountSetupOutcome.SignInCheckFailed, result.Outcome);
        Assert.Null(result.Account);
        Assert.Same(error, result.Check?.Incoming.Error);
        Assert.True(result.Check?.Outgoing.Succeeded);
        Assert.Equal([AccountUseCaseHarness.Password], _harness.Check.SecretValuesSeen);
        Assert.Empty(_harness.AddedSecrets);
        Assert.Equal(0, _harness.AccountCount());
        Assert.Empty(_harness.Sync.Calls);
    }

    [Fact]
    public async Task Cancelling_during_the_check_deletes_the_new_secret_and_writes_nothing()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        _harness.Check.OnCheck = async ct =>
        {
            await cancellation.CancelAsync();
            ct.ThrowIfCancellationRequested();
        };

        AccountSetupResult result = await _harness.UseCases.AddPasswordAccountAsync(AccountUseCaseHarness.PasswordRequest(), AccountUseCaseHarness.Password, cancellation.Token);

        Assert.Equal(AccountSetupOutcome.Cancelled, result.Outcome);
        Assert.Empty(_harness.AddedSecrets);
        Assert.Equal(0, _harness.AccountCount());
        Assert.Empty(_harness.Sync.Calls);
    }

    [Fact]
    public async Task Invalid_server_values_are_rejected_before_any_secret_is_created()
    {
        PasswordAccountRequest request = AccountUseCaseHarness.PasswordRequest(edit: s => s with { Incoming = s.Incoming with { Host = " " } });

        await Assert.ThrowsAsync<ArgumentException>(() => _harness.UseCases.AddPasswordAccountAsync(request, AccountUseCaseHarness.Password, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => _harness.UseCases.AddPasswordAccountAsync(AccountUseCaseHarness.PasswordRequest(), string.Empty, Token));

        Assert.Empty(_harness.AddedSecrets);
        Assert.Empty(_harness.Check.Checked);
    }

    [Fact]
    public async Task The_same_address_on_the_same_incoming_host_reconnects_the_existing_account_and_deletes_its_old_secret_afterwards()
    {
        (AccountId existing, SecretId oldSecret) = await _harness.SeedPasswordAccountAsync("User@Example.com");

        AccountSetupResult result = await _harness.UseCases.AddPasswordAccountAsync(AccountUseCaseHarness.PasswordRequest(), "fictional-password-2", Token);

        Assert.Equal(AccountSetupOutcome.Reconnected, result.Outcome);
        Assert.Equal(existing, result.Account);
        Assert.Equal(1, _harness.AccountCount());
        AccountConnectionSettings settings = await _harness.SettingsOfAsync(existing);
        Assert.NotEqual(oldSecret, settings.Incoming.Secret);
        Assert.Equal("fictional-password-2", _harness.Secrets.ValueOf(settings.Incoming.Secret));
        Assert.Null(_harness.Secrets.ValueOf(oldSecret));
        Assert.Equal([settings.Incoming.Secret], _harness.AddedSecrets);

        // 舊的機密在新的設定寫入之後才刪除
        List<string> operations = [.. _harness.Secrets.Operations];
        Assert.True(operations.IndexOf("create:" + settings.Incoming.Secret.LogPrefix) < operations.IndexOf("delete:" + oldSecret.LogPrefix));
        Assert.Equal([$"settings:{existing.Value}"], _harness.Sync.Calls);
    }

    [Fact]
    public async Task Reconnecting_keeps_a_pinned_certificate_only_while_the_host_and_port_stay_the_same()
    {
        AccountId existing = await _harness.Mail.AddAccountAsync("user@example.com");
        SecretId secret = _harness.Secrets.Create(AccountUseCaseHarness.Password);
        await _harness.Settings.WriteAsync(
            existing,
            new AccountConnectionSettings(
                new ServerSettings("imap.example.com", 993, ConnectionSecurity.SslOnConnect, "user@example.com", AuthenticationMethod.Password, secret, Fingerprint),
                new ServerSettings("smtp.example.com", 465, ConnectionSecurity.SslOnConnect, "user@example.com", AuthenticationMethod.Password, secret, Fingerprint)),
            Token);

        // 收信伺服器不變，寄信伺服器換了連接埠
        PasswordAccountRequest request = AccountUseCaseHarness.PasswordRequest(edit: s => s with { Outgoing = s.Outgoing with { Port = 587, Security = ConnectionSecurity.StartTls } });
        AccountSetupResult result = await _harness.UseCases.AddPasswordAccountAsync(request, AccountUseCaseHarness.Password, Token);

        Assert.Equal(AccountSetupOutcome.Reconnected, result.Outcome);
        AccountConnectionSettings settings = await _harness.SettingsOfAsync(existing);
        Assert.Equal(Fingerprint, settings.Incoming.PinnedCertificate);
        Assert.Null(settings.Outgoing.PinnedCertificate);
        Assert.Equal(Fingerprint, _harness.Check.Checked.Single().Incoming.PinnedCertificate);
    }

    [Fact]
    public async Task The_same_address_on_another_incoming_host_is_a_new_account()
    {
        (AccountId existing, SecretId oldSecret) = await _harness.SeedPasswordAccountAsync("user@example.com", host: "mail.example.org");

        AccountSetupResult result = await _harness.UseCases.AddPasswordAccountAsync(AccountUseCaseHarness.PasswordRequest(), AccountUseCaseHarness.Password, Token);

        Assert.Equal(AccountSetupOutcome.Added, result.Outcome);
        Assert.NotEqual(existing, result.Account);
        Assert.Equal(2, _harness.AccountCount());
        Assert.Equal(AccountUseCaseHarness.Password, _harness.Secrets.ValueOf(oldSecret));
    }

    [Fact]
    public async Task An_oauth_account_signs_in_with_its_own_copy_of_the_client_and_takes_its_address_from_the_sign_in()
    {
        await _harness.ImportGoogleClientAsync();
        OAuthClientRegistration registered = (await _harness.Clients.GetAsync(OAuthProvider.Google, Token))!;
        _harness.OAuth.Google.Address = "someone@example.com";

        AccountSetupResult result = await _harness.WithBrowserAsync(
            _harness.OAuth.Google,
            () => _harness.UseCases.AddOAuthAccountAsync(new OAuthAccountRequest(MailProviders.Google, "Someone"), cancellationToken: Token));

        Assert.Equal(AccountSetupOutcome.Added, result.Outcome);
        AccountId account = result.Account!.Value;
        Assert.Equal(("someone@example.com", "Someone", "gmail", 1L), _harness.AccountRow(account));
        AccountConnectionSettings settings = await _harness.SettingsOfAsync(account);
        Assert.Equal(AuthenticationMethod.OAuth2, settings.Incoming.Authentication);
        Assert.Equal(settings.Incoming.Secret, settings.Outgoing.Secret);
        Assert.Equal(_harness.OAuth.Google.CurrentRefreshToken, _harness.Secrets.ValueOf(settings.Incoming.Secret));
        Assert.Equal(MailProviders.Google.Incoming.Host, settings.Incoming.Host);

        // 帳號的用戶端是自己的一份：密鑰是新的機密，值與登錄的相同
        OAuthClientRegistration own = settings.OAuthClient!;
        Assert.Equal(registered.ClientId, own.ClientId);
        Assert.NotEqual(registered.ClientSecret, own.ClientSecret);
        Assert.Equal(_harness.OAuth.Google.ClientSecretValue, _harness.Secrets.ValueOf(own.ClientSecret!.Value));
        Assert.Equal([$"start:{account.Value}"], _harness.Sync.Calls);
    }

    [Fact]
    public async Task A_failed_check_after_an_oauth_sign_in_deletes_the_refresh_token_and_the_client_copy()
    {
        await _harness.ImportGoogleClientAsync();
        SecretId registrySecret = (await _harness.Clients.GetAsync(OAuthProvider.Google, Token))!.ClientSecret!.Value;
        _harness.Check.Respond = _ => FakeSignInCheck.Failure(MailService.Outgoing, new MailError(MailErrorReason.Unreachable));

        AccountSetupResult result = await _harness.WithBrowserAsync(
            _harness.OAuth.Google,
            () => _harness.UseCases.AddOAuthAccountAsync(new OAuthAccountRequest(MailProviders.Google, "User"), cancellationToken: Token));

        Assert.Equal(AccountSetupOutcome.SignInCheckFailed, result.Outcome);
        Assert.True(result.OAuthSignIn?.Succeeded);
        Assert.Equal([registrySecret], _harness.AddedSecrets);
        Assert.Equal(0, _harness.AccountCount());
    }

    [Fact]
    public async Task A_cancelled_oauth_sign_in_leaves_only_the_registered_client()
    {
        await _harness.ImportGoogleClientAsync();
        SecretId registrySecret = (await _harness.Clients.GetAsync(OAuthProvider.Google, Token))!.ClientSecret!.Value;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);

        Task<AccountSetupResult> adding = _harness.UseCases.AddOAuthAccountAsync(new OAuthAccountRequest(MailProviders.Google, "User"), cancellationToken: cancellation.Token);
        await _harness.OAuth.Browser.Opened.WaitAsync(OAuthHarness.Patience, Token);
        await cancellation.CancelAsync();
        AccountSetupResult result = await adding.WaitAsync(OAuthHarness.Patience, Token);

        Assert.Equal(AccountSetupOutcome.Cancelled, result.Outcome);
        Assert.Equal(OAuthSignInOutcome.Cancelled, result.OAuthSignIn?.Outcome);
        Assert.Equal([registrySecret], _harness.AddedSecrets);
        Assert.Equal(0, _harness.AccountCount());
        Assert.Empty(_harness.Check.Checked);
    }

    [Fact]
    public async Task Without_an_imported_client_the_oauth_account_cannot_be_added()
    {
        AccountSetupResult result = await _harness.UseCases.AddOAuthAccountAsync(new OAuthAccountRequest(MailProviders.Microsoft, "User"), cancellationToken: Token);

        Assert.Equal(AccountSetupOutcome.OAuthClientUnavailable, result.Outcome);
        Assert.Null(result.Error);
        Assert.Equal(0, _harness.OAuth.Browser.OpenCount);
        await Assert.ThrowsAsync<ArgumentException>(() => _harness.UseCases.AddOAuthAccountAsync(new OAuthAccountRequest(MailProviders.Yahoo, "User"), cancellationToken: Token));
        await Assert.ThrowsAsync<ArgumentException>(() => _harness.UseCases.AddOAuthAccountAsync(
            new OAuthAccountRequest(MailProviders.Google, "User") { IncomingPinnedCertificate = Fingerprint.ToUpperInvariant() },
            cancellationToken: Token));
        Assert.Equal(0, _harness.OAuth.Browser.OpenCount);
    }

    [Fact]
    public async Task Disabling_and_enabling_write_the_flag_and_stop_or_start_the_sync()
    {
        (AccountId account, _) = await _harness.SeedPasswordAccountAsync("user@example.com");

        Assert.True(await _harness.UseCases.SetEnabledAsync(account, enabled: false, Token));
        Assert.Equal(0, _harness.AccountRow(account).Enabled);
        Assert.True(await _harness.UseCases.SetEnabledAsync(account, enabled: true, Token));
        Assert.Equal(1, _harness.AccountRow(account).Enabled);
        Assert.False(await _harness.UseCases.SetEnabledAsync(new AccountId(999), enabled: false, Token));

        Assert.Equal([$"stop:{account.Value}:Disabled", $"start:{account.Value}"], _harness.Sync.Calls);
        Assert.Single(_harness.AddedSecrets);
    }

    [Fact]
    public async Task Reauthorizing_with_a_password_replaces_an_undecryptable_secret_only_after_the_check_passes()
    {
        (AccountId account, SecretId original) = await _harness.SeedPasswordAccountAsync("user@example.com");
        _harness.Secrets.MakeUndecryptable(original);
        _harness.Check.Respond = _ => FakeSignInCheck.Failure(MailService.Incoming, new MailError(MailErrorReason.CredentialRejected));

        ReauthorizationResult failed = await _harness.UseCases.ReauthorizeWithPasswordAsync(account, "a-wrong-password", Token);

        Assert.Equal(ReauthorizationOutcome.SignInCheckFailed, failed.Outcome);
        Assert.IsType<SecretUndecryptable>(_harness.Secrets.Read(original));
        Assert.Equal([original], _harness.AddedSecrets);
        Assert.Empty(_harness.Sync.Calls);
        Assert.Empty(_harness.Credentials.Replaced);

        _harness.Check.Respond = null;
        ReauthorizationResult result = await _harness.UseCases.ReauthorizeWithPasswordAsync(account, "fictional-password-2", Token);

        Assert.Equal(ReauthorizationOutcome.Reauthorized, result.Outcome);
        Assert.Equal(["a-wrong-password", "fictional-password-2"], _harness.Check.SecretValuesSeen);
        Assert.Equal("fictional-password-2", _harness.Secrets.ValueOf(original));
        Assert.Equal([original], _harness.AddedSecrets);
        Assert.Equal(original, (await _harness.SettingsOfAsync(account)).Incoming.Secret);
        Assert.Equal([$"settings:{account.Value}"], _harness.Sync.Calls);
        Assert.Equal([account], _harness.Credentials.Replaced);
    }

    [Fact]
    public async Task Reauthorizing_needs_a_matching_authentication_method_and_usable_settings()
    {
        (AccountId account, _) = await _harness.SeedPasswordAccountAsync("user@example.com");
        AccountId unconfigured = await _harness.Mail.AddAccountAsync("other@example.com");

        Assert.Equal(ReauthorizationOutcome.NotApplicable, (await _harness.UseCases.ReauthorizeWithOAuthAsync(account, cancellationToken: Token)).Outcome);
        Assert.Equal(ReauthorizationOutcome.NotApplicable, (await _harness.UseCases.ReauthorizeWithPasswordAsync(unconfigured, "password", Token)).Outcome);
        Assert.Equal(ReauthorizationOutcome.AccountNotFound, (await _harness.UseCases.ReauthorizeWithPasswordAsync(new AccountId(999), "password", Token)).Outcome);
        Assert.Equal(0, _harness.OAuth.Browser.OpenCount);
        Assert.Single(_harness.AddedSecrets);
    }

    [Fact]
    public async Task Reauthorizing_with_oauth_as_another_account_writes_nothing()
    {
        (AccountId account, SecretId original) = await SeedOAuthAccountAsync();
        _harness.OAuth.Google.Address = "someone-else@example.com";
        IReadOnlyDictionary<SecretId, string> before = _harness.Secrets.Values;

        ReauthorizationResult result = await _harness.WithBrowserAsync(
            _harness.OAuth.Google,
            () => _harness.UseCases.ReauthorizeWithOAuthAsync(account, cancellationToken: Token));

        Assert.Equal(ReauthorizationOutcome.OAuthSignInFailed, result.Outcome);
        Assert.Equal(OAuthSignInOutcome.WrongAccount, result.OAuthSignIn?.Outcome);
        Assert.Equal(before, _harness.Secrets.Values);
        Assert.IsType<SecretUndecryptable>(_harness.Secrets.Read(original));
        Assert.Empty(_harness.Check.Checked);
        Assert.Empty(_harness.Sync.Calls);
    }

    [Fact]
    public async Task Reauthorizing_with_oauth_replaces_the_undecryptable_refresh_token_with_the_new_one_and_resumes_the_sync()
    {
        (AccountId account, SecretId original) = await SeedOAuthAccountAsync();
        IReadOnlyCollection<SecretId> before = [.. _harness.Secrets.Values.Keys];

        ReauthorizationResult result = await _harness.WithBrowserAsync(
            _harness.OAuth.Google,
            () => _harness.UseCases.ReauthorizeWithOAuthAsync(account, cancellationToken: Token));

        Assert.Equal(ReauthorizationOutcome.Reauthorized, result.Outcome);
        Assert.Equal(_harness.OAuth.Google.CurrentRefreshToken, _harness.Secrets.ValueOf(original));
        Assert.Equal(_harness.OAuth.Google.CurrentRefreshToken, _harness.Check.SecretValuesSeen.Single());
        Assert.NotEqual(original, _harness.Check.Checked.Single().Incoming.Secret);
        Assert.Equal(before.ToHashSet(), _harness.Secrets.Values.Keys.ToHashSet());
        Assert.Equal(original, (await _harness.SettingsOfAsync(account)).Incoming.Secret);
        Assert.Equal([$"settings:{account.Value}"], _harness.Sync.Calls);
        Assert.Equal([account], _harness.Credentials.Replaced);
    }

    [Fact]
    public async Task A_certificate_is_pinned_only_when_the_server_presents_it_on_the_recheck()
    {
        (AccountId account, _) = await _harness.SeedPasswordAccountAsync("user@example.com");
        AccountConnectionSettings original = await _harness.SettingsOfAsync(account);
        string presented = new('b', 64);
        _harness.Check.Respond = settings => settings.Incoming.PinnedCertificate == presented
            ? FakeSignInCheck.Success
            : FakeSignInCheck.Failure(
                MailService.Incoming,
                new MailError(MailErrorReason.CertificateUntrusted)
                {
                    Certificate = new ServerCertificateInfo("CN=imap.example.com", "CN=imap.example.com", DateTimeOffset.UnixEpoch, DateTimeOffset.MaxValue, presented, CertificateProblems.ChainInvalid),
                });

        CertificateTrustResult notAccepted = await _harness.UseCases.TrustCertificateAsync(account, MailService.Incoming, Fingerprint, Token);

        Assert.Equal(CertificateTrustOutcome.NotAccepted, notAccepted.Outcome);
        Assert.Equal(presented, notAccepted.Check?.Incoming.UntrustedCertificate?.Sha256);
        Assert.Equal(original, await _harness.SettingsOfAsync(account));
        Assert.Empty(_harness.Sync.Calls);

        CertificateTrustResult trusted = await _harness.UseCases.TrustCertificateAsync(account, MailService.Incoming, presented, Token);

        Assert.Equal(CertificateTrustOutcome.Trusted, trusted.Outcome);
        AccountConnectionSettings settings = await _harness.SettingsOfAsync(account);
        Assert.Equal(presented, settings.Incoming.PinnedCertificate);
        Assert.Null(settings.Outgoing.PinnedCertificate);
        Assert.Equal([$"settings:{account.Value}"], _harness.Sync.Calls);
        await Assert.ThrowsAsync<ArgumentException>(() => _harness.UseCases.TrustCertificateAsync(account, MailService.Incoming, Fingerprint.ToUpperInvariant(), Token));
    }

    [Fact]
    public async Task Removing_an_oauth_account_stops_its_sync_first_revokes_and_deletes_its_data_and_secrets_only()
    {
        await _harness.ImportGoogleClientAsync();
        OAuthClientRegistration registered = (await _harness.Clients.GetAsync(OAuthProvider.Google, Token))!;
        AccountSetupResult added = await _harness.WithBrowserAsync(
            _harness.OAuth.Google,
            () => _harness.UseCases.AddOAuthAccountAsync(new OAuthAccountRequest(MailProviders.Google, "User"), cancellationToken: Token));
        AccountId account = added.Account!.Value;
        (AccountId other, SecretId otherSecret) = await _harness.SeedPasswordAccountAsync("other@example.org");
        bool dataPresentWhenStopped = false;
        _harness.Sync.OnStop = stopped => dataPresentWhenStopped = _harness.AddedSecrets.Count == 4 && _harness.AccountCount() == 2;

        AccountRemovalResult result = await _harness.UseCases.RemoveAccountAsync(account);

        Assert.True(result.Removed);
        Assert.Equal(OAuthRevocationOutcome.Revoked, result.Revocation?.Outcome);
        Assert.True(_harness.OAuth.Google.RefreshTokenRevoked);
        Assert.True(dataPresentWhenStopped, "The sync was not stopped before anything was deleted.");
        Assert.Equal(1, _harness.AccountCount());
        Assert.Equal(other, new AccountId(_harness.Mail.Scalar<long>("SELECT id FROM account")));
        Assert.Equal(new HashSet<SecretId> { registered.ClientSecret!.Value, otherSecret }, _harness.AddedSecrets);
        Assert.Equal(registered, await _harness.Clients.GetAsync(OAuthProvider.Google, Token));
        Assert.Equal([$"start:{account.Value}", $"stop:{account.Value}:Removed"], _harness.Sync.Calls);
        Assert.False((await _harness.UseCases.RemoveAccountAsync(account)).Removed);
    }

    /// <summary>
    /// 一個已登入過的 Google 帳號（位址與假伺服器相同），refresh token 的機密已經解不開；用戶端是測試組合的那一份。
    /// </summary>
    private async Task<(AccountId Account, SecretId RefreshToken)> SeedOAuthAccountAsync()
    {
        AccountId account = await _harness.Mail.AddAccountAsync(_harness.OAuth.Google.Address.ToUpperInvariant());
        SecretId refreshToken = _harness.OAuth.ProvisionRefreshToken(_harness.OAuth.Google);
        Assert.True(await _harness.Settings.WriteAsync(account, OAuthHarness.OAuthSettings(_harness.OAuth.GoogleClient, refreshToken), Token));
        _harness.Secrets.MakeUndecryptable(refreshToken);
        return (account, refreshToken);
    }
}
