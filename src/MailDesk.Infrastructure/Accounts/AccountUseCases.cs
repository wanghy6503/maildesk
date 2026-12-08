using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Accounts.Providers;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Restore;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Accounts;

/// <summary>帳號的用例使用的元件。</summary>
public sealed record AccountUseCaseDependencies
{
    /// <summary>單一寫入者：建立帳號、寫入是否啟用、刪除帳號。</summary>
    public required IStorageWriter Writer { get; init; }

    /// <summary>唯讀連線：帳號的位址與是否存在。</summary>
    public required IStorageReader Reader { get; init; }

    /// <summary>郵件儲存：建立與刪除帳號。</summary>
    public required MailStore Store { get; init; }

    /// <summary>內容檔案區：移除帳號後刪除不再被參照的檔案。</summary>
    public required ContentStore Content { get; init; }

    /// <summary>參照內容檔案的所有來源。</summary>
    public required IReadOnlyList<IContentReferenceSource> ContentSources { get; init; }

    /// <summary>帳號的連線設定。</summary>
    public required IAccountSettingsStore Settings { get; init; }

    /// <summary>機密。</summary>
    public required ISecretStore Secrets { get; init; }

    /// <summary>OAuth 的登入、撤銷與 access token 快取。</summary>
    public required IOAuthAuthorizer OAuth { get; init; }

    /// <summary>OAuth 用戶端登錄：新增帳號時為帳號複製一份。</summary>
    public required IOAuthClientRegistry OAuthClients { get; init; }

    /// <summary>登入檢查。</summary>
    public required ISignInCheck SignInCheck { get; init; }

    /// <summary>同步的控制。</summary>
    public required IMailSyncService Sync { get; init; }

    /// <summary>日誌。</summary>
    public required ILogger<AccountUseCases> Logger { get; init; }

    /// <summary>還原後的暫停；暫停期間移除帳號不撤銷 OAuth 授權（不連線）。沒有時視為沒有暫停。</summary>
    public IRestoreHold? RestoreHold { get; init; }

    /// <summary>重新授權成功之後要通知的其他同步（通訊錄、行事曆）；沒有時是空的。</summary>
    public IReadOnlyList<IAccountCredentialsListener> CredentialListeners { get; init; } = [];
}

/// <summary>
/// 帳號的用例。新建立的機密由 <see cref="CreatedSecrets"/> 看管：帳號與設定提交之前的任何失敗、取消或例外都刪除它們，
/// 提交之後即使後續步驟失敗也保留。被取代的舊機密只在新的設定提交之後才刪除；刪除失敗留給啟動後的機密清理。
/// </summary>
public sealed partial class AccountUseCases : IAccountUseCases
{
    private readonly AccountUseCaseDependencies _deps;
    private readonly ILogger _logger;

    public AccountUseCases(AccountUseCaseDependencies dependencies)
    {
        ArgumentNullException.ThrowIfNull(dependencies);
        _deps = dependencies;
        _logger = dependencies.Logger;
    }

    public async Task<AccountSetupResult> AddPasswordAccountAsync(PasswordAccountRequest request, string password, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Servers);
        ArgumentNullException.ThrowIfNull(request.DisplayName);
        ArgumentException.ThrowIfNullOrEmpty(password);
        if (request.Servers.Incoming.Authentication != AuthenticationMethod.Password || request.Servers.Outgoing.Authentication != AuthenticationMethod.Password)
        {
            throw new ArgumentException("A password account signs in to both servers with the password.", nameof(request));
        }

        // 先驗證伺服器的值，不合法時還沒有建立任何機密
        _ = Settings(request.Servers, SecretId.New(), null, request.IncomingPinnedCertificate, request.OutgoingPinnedCertificate);

        var created = new CreatedSecrets(_deps.Secrets);
        try
        {
            SecretId secret = created.Add(_deps.Secrets.Create(password));
            return await SetUpAsync(
                request.Servers,
                request.DisplayName,
                request.IncomingPinnedCertificate,
                request.OutgoingPinnedCertificate,
                secret,
                oAuthClient: null,
                signIn: null,
                created,
                request.ReplacesAccount,
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new AccountSetupResult(AccountSetupOutcome.Cancelled);
        }
        finally
        {
            created.DeleteUnlessKept();
        }
    }

    public async Task<AccountSetupResult> AddOAuthAccountAsync(
        OAuthAccountRequest request,
        Action<OAuthAuthorizationStarted>? authorizationStarted = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Provider);
        ArgumentNullException.ThrowIfNull(request.DisplayName);
        OAuthProvider provider = request.Provider.OAuthProvider
            ?? throw new ArgumentException("The provider does not sign in with OAuth.", nameof(request));

        // 在使用者到瀏覽器登入之前就拒絕不合法的指紋
        if (!IsFingerprintOrNull(request.IncomingPinnedCertificate) || !IsFingerprintOrNull(request.OutgoingPinnedCertificate))
        {
            throw new ArgumentException("A pinned certificate is the SHA-256 of the certificate as 64 lowercase hexadecimal characters.", nameof(request));
        }

        // 重新設定既有的帳號時，登入的必須是同一個位址：在使用者到瀏覽器登入之前就確定帳號存在
        string? expectedAddress = null;
        if (request.ReplacesAccount is { } replaced)
        {
            expectedAddress = await ReadAddressAsync(replaced, cancellationToken)
                ?? throw new InvalidOperationException("The account to reconfigure does not exist.");
        }

        var created = new CreatedSecrets(_deps.Secrets);
        try
        {
            OAuthClientRegistration? client;
            try
            {
                client = await _deps.OAuthClients.CopyForAccountAsync(provider, cancellationToken);
            }
            catch (MailErrorException exception)
            {
                return new AccountSetupResult(AccountSetupOutcome.OAuthClientUnavailable) { Error = exception.Error };
            }

            if (client is null)
            {
                return new AccountSetupResult(AccountSetupOutcome.OAuthClientUnavailable);
            }

            if (client.ClientSecret is { } clientSecret)
            {
                created.Add(clientSecret);
            }

            OAuthSignInResult signIn = await _deps.OAuth.SignInAsync(client, expectedAddress, authorizationStarted, cancellationToken);
            if (!signIn.Succeeded)
            {
                return SignInFailed(signIn);
            }

            SecretId refreshToken = created.Add(signIn.RefreshToken!.Value);
            if (!ProviderAutofill.TrySuggestFor(request.Provider, signIn.Address, out ConnectionSuggestion? servers))
            {
                // id_token 的位址無法當成電子郵件位址解讀：視為無法解讀的回應
                return new AccountSetupResult(AccountSetupOutcome.OAuthSignInFailed)
                {
                    OAuthSignIn = OAuthSignInResult.Failed(new MailError(MailErrorReason.UnexpectedResponse, "id-token-address")),
                };
            }

            return await SetUpAsync(
                servers,
                request.DisplayName,
                request.IncomingPinnedCertificate,
                request.OutgoingPinnedCertificate,
                refreshToken,
                client,
                signIn,
                created,
                request.ReplacesAccount,
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new AccountSetupResult(AccountSetupOutcome.Cancelled);
        }
        finally
        {
            created.DeleteUnlessKept();
        }

        static AccountSetupResult SignInFailed(OAuthSignInResult signIn) =>
            new(signIn.Outcome == OAuthSignInOutcome.Cancelled ? AccountSetupOutcome.Cancelled : AccountSetupOutcome.OAuthSignInFailed) { OAuthSignIn = signIn };
    }

    public async Task<bool> SetEnabledAsync(AccountId account, bool enabled, CancellationToken cancellationToken = default)
    {
        bool updated = await _deps.Writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                int rows = transaction.Connection.Execute(
                    "UPDATE account SET enabled = @Enabled WHERE id = @Id",
                    new { Enabled = enabled ? 1 : 0, Id = account.Value },
                    transaction.Transaction);
                if (rows > 0)
                {
                    transaction.Changes.AccountChanged(account);
                }

                return rows > 0;
            },
            cancellationToken);
        if (!updated)
        {
            return false;
        }

        // 已經寫入：之後的步驟不再因取消而停下，否則帳號的狀態會與是否啟用不一致
        if (enabled)
        {
            await _deps.Sync.StartAccountAsync(account, CancellationToken.None);
        }
        else
        {
            await _deps.Sync.StopAccountAsync(account, AccountStopReason.Disabled, CancellationToken.None);
        }

        EnabledChanged(_logger, account.Value, enabled);
        return true;
    }

    public async Task<bool> RenameAsync(AccountId account, string displayName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(displayName);
        bool renamed = await _deps.Writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction => _deps.Store.RenameAccount(transaction, account, displayName),
            cancellationToken);
        if (renamed)
        {
            ProfileChanged(_logger, account.Value, "name");
        }

        return renamed;
    }

    public async Task<bool> SetIdentityColorAsync(AccountId account, int identityColor, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(identityColor, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(identityColor, 8);
        bool changed = await _deps.Writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction => _deps.Store.SetIdentityColor(transaction, account, identityColor),
            cancellationToken);
        if (changed)
        {
            ProfileChanged(_logger, account.Value, "color");
        }

        return changed;
    }

    public async Task ReorderAsync(IReadOnlyList<AccountId> order, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(order);
        AccountId[] snapshot = [.. order];
        await _deps.Writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                _deps.Store.ReorderAccounts(transaction, snapshot);
                return true;
            },
            cancellationToken);
        AccountsReordered(_logger, snapshot.Length);
    }

    public async Task<AccountRemovalResult> RemoveAccountAsync(AccountId account)
    {
        if (await ReadAddressAsync(account, CancellationToken.None) is null)
        {
            return new AccountRemovalResult(Removed: false);
        }

        await _deps.Sync.StopAccountAsync(account, AccountStopReason.Removed, CancellationToken.None);

        // 還原後的暫停期間不得有任何遠端的副作用：撤銷是一個網路請求，略過它，移除只動本機資料
        OAuthRevocationResult? revocation = null;
        AccountSettingsReadResult settings = await _deps.Settings.ReadAsync(account, CancellationToken.None);
        if (_deps.RestoreHold?.IsHeld != true && settings.IsLoaded && settings.Settings.OAuthClient is { } client)
        {
            ServerSettings server = settings.Settings.Incoming.Authentication == AuthenticationMethod.OAuth2 ? settings.Settings.Incoming : settings.Settings.Outgoing;
            revocation = await _deps.OAuth.RevokeAsync(client, server.Secret, CancellationToken.None);
        }

        // 資料庫先刪除：中途當機時不會留下參照不存在機密的帳號，留下的機密由啟動後的清理刪除
        IReadOnlySet<SecretId> secrets = await _deps.Settings.ListSecretsAsync(account, CancellationToken.None);
        IReadOnlyList<string> hashes = await _deps.Writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction => _deps.Store.DeleteAccount(transaction, account),
            CancellationToken.None);
        await _deps.Content.DeleteUnreferencedAsync(hashes.Select(ContentHash.Parse), _deps.ContentSources, _deps.Reader, CancellationToken.None);
        DeleteReplacedSecrets(account, secrets);
        AccountRemoved(_logger, account.Value, secrets.Count, hashes.Count, revocation?.Outcome);
        return new AccountRemovalResult(Removed: true) { Revocation = revocation };
    }

    public async Task<ReauthorizationResult> ReauthorizeWithPasswordAsync(AccountId account, string password, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        var created = new CreatedSecrets(_deps.Secrets);
        try
        {
            AccountSettingsReadResult read = await _deps.Settings.ReadAsync(account, cancellationToken);
            if (!TryGetServers(read, AuthenticationMethod.Password, out AccountConnectionSettings? current, out ReauthorizationResult? unavailable))
            {
                return unavailable;
            }

            SecretId fresh = created.Add(_deps.Secrets.Create(password));
            AccountConnectionSettings candidate = WithSecret(current, AuthenticationMethod.Password, fresh);
            SignInCheckResult check = await _deps.SignInCheck.CheckAsync(candidate, cancellationToken);
            if (!check.Succeeded)
            {
                return new ReauthorizationResult(ReauthorizationOutcome.SignInCheckFailed) { Check = check };
            }

            cancellationToken.ThrowIfCancellationRequested();
            foreach (SecretId original in SecretsOf(current, AuthenticationMethod.Password))
            {
                _deps.Secrets.Replace(original, password);
            }

            _deps.Sync.SettingsChanged(account);
            CredentialsReplaced(account);
            Reauthorized(_logger, account.Value, AuthenticationMethod.Password);
            return new ReauthorizationResult(ReauthorizationOutcome.Reauthorized) { Check = check };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new ReauthorizationResult(ReauthorizationOutcome.Cancelled);
        }
        finally
        {
            // 新的機密只是檢查用的；通過時它的值已寫入原本的機密
            created.DeleteUnlessKept();
        }
    }

    public async Task<ReauthorizationResult> ReauthorizeWithOAuthAsync(
        AccountId account,
        Action<OAuthAuthorizationStarted>? authorizationStarted = null,
        CancellationToken cancellationToken = default)
    {
        var created = new CreatedSecrets(_deps.Secrets);
        try
        {
            AccountSettingsReadResult read = await _deps.Settings.ReadAsync(account, cancellationToken);
            if (!TryGetServers(read, AuthenticationMethod.OAuth2, out AccountConnectionSettings? current, out ReauthorizationResult? unavailable))
            {
                return unavailable;
            }

            string? address = await ReadAddressAsync(account, cancellationToken);
            if (address is null)
            {
                return new ReauthorizationResult(ReauthorizationOutcome.AccountNotFound);
            }

            // 以帳號自己的用戶端登入：refresh token 綁定它
            OAuthSignInResult signIn = await _deps.OAuth.SignInAsync(current.OAuthClient!, address, authorizationStarted, cancellationToken);
            if (!signIn.Succeeded)
            {
                return new ReauthorizationResult(
                    signIn.Outcome == OAuthSignInOutcome.Cancelled ? ReauthorizationOutcome.Cancelled : ReauthorizationOutcome.OAuthSignInFailed)
                {
                    OAuthSignIn = signIn,
                };
            }

            SecretId fresh = created.Add(signIn.RefreshToken!.Value);
            SignInCheckResult check = await _deps.SignInCheck.CheckAsync(WithSecret(current, AuthenticationMethod.OAuth2, fresh), cancellationToken);
            if (!check.Succeeded)
            {
                return new ReauthorizationResult(ReauthorizationOutcome.SignInCheckFailed) { Check = check, OAuthSignIn = signIn };
            }

            cancellationToken.ThrowIfCancellationRequested();
            string refreshToken = _deps.Secrets.Read(fresh) is SecretFound found
                ? found.Value
                : throw new InvalidOperationException("The refresh token stored by the sign-in can no longer be read.");
            foreach (SecretId original in SecretsOf(current, AuthenticationMethod.OAuth2))
            {
                _deps.Secrets.Replace(original, refreshToken);
                _deps.OAuth.ForgetAccessToken(original);
            }

            _deps.OAuth.ForgetAccessToken(fresh);
            _deps.Sync.SettingsChanged(account);
            CredentialsReplaced(account);
            Reauthorized(_logger, account.Value, AuthenticationMethod.OAuth2);
            return new ReauthorizationResult(ReauthorizationOutcome.Reauthorized) { Check = check, OAuthSignIn = signIn };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new ReauthorizationResult(ReauthorizationOutcome.Cancelled);
        }
        finally
        {
            created.DeleteUnlessKept();
        }
    }

    public async Task<CertificateTrustResult> TrustCertificateAsync(AccountId account, MailService service, string sha256, CancellationToken cancellationToken = default)
    {
        if (sha256 is null || !IsFingerprintOrNull(sha256))
        {
            throw new ArgumentException("A certificate fingerprint is the SHA-256 of the certificate as 64 lowercase hexadecimal characters.", nameof(sha256));
        }

        AccountSettingsReadResult read = await _deps.Settings.ReadAsync(account, cancellationToken);
        if (read.Status == AccountSettingsStatus.AccountNotFound)
        {
            return new CertificateTrustResult(CertificateTrustOutcome.AccountNotFound);
        }

        if (!read.IsLoaded)
        {
            return new CertificateTrustResult(CertificateTrustOutcome.NotApplicable);
        }

        AccountConnectionSettings current = read.Settings;
        ServerSettings server = service == MailService.Incoming ? current.Incoming : current.Outgoing;
        if (server.Security == ConnectionSecurity.None)
        {
            return new CertificateTrustResult(CertificateTrustOutcome.NotApplicable);
        }

        ServerSettings pinned = new(server.Host, server.Port, server.Security, server.UserName, server.Authentication, server.Secret, sha256);
        AccountConnectionSettings candidate = service == MailService.Incoming
            ? new AccountConnectionSettings(pinned, current.Outgoing, current.OAuthClient)
            : new AccountConnectionSettings(current.Incoming, pinned, current.OAuthClient);
        SignInCheckResult check = await _deps.SignInCheck.CheckAsync(candidate, cancellationToken);
        if (check.For(service).UntrustedCertificate is not null)
        {
            return new CertificateTrustResult(CertificateTrustOutcome.NotAccepted) { Check = check };
        }

        if (!await _deps.Settings.WriteAsync(account, candidate, cancellationToken))
        {
            return new CertificateTrustResult(CertificateTrustOutcome.AccountNotFound);
        }

        _deps.Sync.SettingsChanged(account);
        CertificateTrusted(_logger, account.Value, service);
        return new CertificateTrustResult(CertificateTrustOutcome.Trusted) { Check = check };
    }

    /// <summary>通知其他同步帳密已經取代；它們各自排入重試，不在這裡等待。</summary>
    private void CredentialsReplaced(AccountId account)
    {
        foreach (IAccountCredentialsListener listener in _deps.CredentialListeners)
        {
            listener.CredentialsReplaced(account);
        }
    }

    /// <summary>
    /// 新增帳號的共同步驟：找出相同位址與收信主機的既有帳號、組成設定、登入檢查，然後建立帳號或取代既有帳號的設定。
    /// 寫入提交之後保留新建立的機密。
    /// </summary>
    private async Task<AccountSetupResult> SetUpAsync(
        ConnectionSuggestion servers,
        string displayName,
        string? incomingPin,
        string? outgoingPin,
        SecretId credential,
        OAuthClientRegistration? oAuthClient,
        OAuthSignInResult? signIn,
        CreatedSecrets created,
        AccountId? replaces,
        CancellationToken cancellationToken)
    {
        (AccountId Id, AccountConnectionSettings? Settings)? existing = replaces is { } target
            ? await ReplacedAccountAsync(target, servers.Address, cancellationToken)
            : await FindSameAccountAsync(servers, cancellationToken);
        AccountConnectionSettings settings = Settings(
            servers,
            credential,
            oAuthClient,
            incomingPin ?? KeptPin(existing?.Settings?.Incoming, servers.Incoming),
            outgoingPin ?? KeptPin(existing?.Settings?.Outgoing, servers.Outgoing));

        SignInCheckResult check = await _deps.SignInCheck.CheckAsync(settings, cancellationToken);
        if (!check.Succeeded)
        {
            return new AccountSetupResult(AccountSetupOutcome.SignInCheckFailed) { Check = check, OAuthSignIn = signIn };
        }

        if (existing is { } same)
        {
            IReadOnlySet<SecretId> previous = await _deps.Settings.ListSecretsAsync(same.Id, cancellationToken);
            if (!await _deps.Settings.WriteAsync(same.Id, settings, cancellationToken))
            {
                throw new InvalidOperationException("The account was removed while it was being reconnected.");
            }

            created.Keep();
            DeleteReplacedSecrets(same.Id, previous.Except(settings.SecretReferences));
            _deps.Sync.SettingsChanged(same.Id);
            AccountReconnected(_logger, same.Id.Value);
            return new AccountSetupResult(AccountSetupOutcome.Reconnected) { Account = same.Id, Check = check, OAuthSignIn = signIn };
        }

        string document = AccountSettingsDocument.Serialize(settings);
        AccountId account = await _deps.Writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                AccountId id = _deps.Store.AddAccount(transaction, new NewAccount(servers.Address, displayName, ProviderKind(servers.Provider)));
                transaction.Connection.Execute(
                    "UPDATE account SET settings = @Settings WHERE id = @Id",
                    new { Settings = document, Id = id.Value },
                    transaction.Transaction);
                return id;
            },
            cancellationToken);
        created.Keep();
        AccountAdded(_logger, account.Value, servers.Incoming.Authentication);
        await _deps.Sync.StartAccountAsync(account, CancellationToken.None);
        return new AccountSetupResult(AccountSetupOutcome.Added) { Account = account, Check = check, OAuthSignIn = signIn };
    }

    /// <summary>
    /// 要重新設定的帳號與它目前的設定（無法使用時為 <see langword="null"/>）。位址必須相同（不分大小寫）：重新設定不改變帳號是哪一個信箱。
    /// </summary>
    private async Task<(AccountId Id, AccountConnectionSettings? Settings)> ReplacedAccountAsync(AccountId account, string address, CancellationToken cancellationToken)
    {
        string current = await ReadAddressAsync(account, cancellationToken)
            ?? throw new InvalidOperationException("The account to reconfigure does not exist.");
        if (!string.Equals(current, address, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Reconfiguring an account cannot change its address.", nameof(address));
        }

        AccountSettingsReadResult read = await _deps.Settings.ReadAsync(account, cancellationToken);
        return (account, read.IsLoaded ? read.Settings : null);
    }

    /// <summary>相同位址（不分大小寫）、相同收信主機（不分大小寫）、設定可以使用的既有帳號。</summary>
    private async Task<(AccountId Id, AccountConnectionSettings? Settings)?> FindSameAccountAsync(ConnectionSuggestion servers, CancellationToken cancellationToken)
    {
        List<(long Id, string Address)> accounts = await _deps.Reader.ReadAsync(
            (connection, transaction) => connection.Query<(long, string)>("SELECT id, address FROM account ORDER BY id", transaction: transaction).AsList(),
            cancellationToken);
        foreach ((long id, string address) in accounts)
        {
            if (!string.Equals(address, servers.Address, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            AccountSettingsReadResult read = await _deps.Settings.ReadAsync(new AccountId(id), cancellationToken);
            if (read.IsLoaded && string.Equals(read.Settings.Incoming.Host, servers.Incoming.Host, StringComparison.OrdinalIgnoreCase))
            {
                return (new AccountId(id), read.Settings);
            }
        }

        return null;
    }

    private Task<string?> ReadAddressAsync(AccountId account, CancellationToken cancellationToken) =>
        _deps.Reader.ReadAsync(
            (connection, transaction) => connection.QuerySingleOrDefault<string?>("SELECT address FROM account WHERE id = @Id", new { Id = account.Value }, transaction),
            cancellationToken);

    /// <summary>刪除被取代或隨帳號移除的機密；失敗只記錄，留下的檔案由啟動後的機密清理刪除。</summary>
    private void DeleteReplacedSecrets(AccountId account, IEnumerable<SecretId> secrets)
    {
        try
        {
            _deps.Secrets.DeleteAll(secrets);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            SecretsNotDeleted(_logger, account.Value, exception.GetType().Name);
        }
    }

    private static AccountConnectionSettings Settings(
        ConnectionSuggestion servers,
        SecretId credential,
        OAuthClientRegistration? oAuthClient,
        string? incomingPin,
        string? outgoingPin) =>
        new(servers.Incoming.ToServerSettings(credential, incomingPin), servers.Outgoing.ToServerSettings(credential, outgoingPin), oAuthClient);

    /// <summary>重新連線時沿用既有帳號放行的憑證，但只在主機與連接埠都沒變、而且仍然加密時：主機或連接埠改變就清除放行憑證。</summary>
    private static string? KeptPin(ServerSettings? existing, ServerSuggestion server) =>
        existing is not null
        && string.Equals(existing.Host, server.Host, StringComparison.OrdinalIgnoreCase)
        && existing.Port == server.Port
        && server.Security != ConnectionSecurity.None
            ? existing.PinnedCertificate
            : null;

    /// <summary>放行憑證的指紋：SHA-256 的 64 個小寫十六進位字元。</summary>
    private static bool IsFingerprintOrNull(string? sha256) =>
        sha256 is null || (sha256.Length == 64 && sha256.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f'));

    private static AccountProvider ProviderKind(MailProviderDescriptor? provider) =>
        provider?.Id == MailProviders.Google.Id ? AccountProvider.Gmail
        : provider?.Id == MailProviders.Microsoft.Id ? AccountProvider.Microsoft
        : AccountProvider.Imap;

    private static bool TryGetServers(
        AccountSettingsReadResult read,
        AuthenticationMethod method,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out AccountConnectionSettings? settings,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(false)] out ReauthorizationResult? unavailable)
    {
        settings = null;
        unavailable = null;
        if (read.Status == AccountSettingsStatus.AccountNotFound)
        {
            unavailable = new ReauthorizationResult(ReauthorizationOutcome.AccountNotFound);
            return false;
        }

        if (!read.IsLoaded || !SecretsOf(read.Settings, method).Any())
        {
            unavailable = new ReauthorizationResult(ReauthorizationOutcome.NotApplicable);
            return false;
        }

        settings = read.Settings;
        return true;
    }

    /// <summary>以 <paramref name="method"/> 驗證的伺服器參照的機密（收信與寄信可以是同一個）。</summary>
    private static IEnumerable<SecretId> SecretsOf(AccountConnectionSettings settings, AuthenticationMethod method) =>
        new[] { settings.Incoming, settings.Outgoing }.Where(server => server.Authentication == method).Select(server => server.Secret).Distinct();

    /// <summary>把以 <paramref name="method"/> 驗證的伺服器改為參照 <paramref name="secret"/>，其他值不變。</summary>
    private static AccountConnectionSettings WithSecret(AccountConnectionSettings settings, AuthenticationMethod method, SecretId secret)
    {
        ServerSettings Replace(ServerSettings server) => server.Authentication != method
            ? server
            : new ServerSettings(server.Host, server.Port, server.Security, server.UserName, server.Authentication, secret, server.PinnedCertificate);

        return new AccountConnectionSettings(Replace(settings.Incoming), Replace(settings.Outgoing), settings.OAuthClient);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId} added ({Authentication})")]
    private static partial void AccountAdded(ILogger logger, long accountId, AuthenticationMethod authentication);

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId} reconnected with new settings and secrets")]
    private static partial void AccountReconnected(ILogger logger, long accountId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId} enabled: {Enabled}")]
    private static partial void EnabledChanged(ILogger logger, long accountId, bool enabled);

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId} changed its {Field}")]
    private static partial void ProfileChanged(ILogger logger, long accountId, string field);

    [LoggerMessage(Level = LogLevel.Information, Message = "Accounts reordered ({Count} placed first)")]
    private static partial void AccountsReordered(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId} removed with {Secrets} secret(s) and {Hashes} content reference(s); revocation {Revocation}")]
    private static partial void AccountRemoved(ILogger logger, long accountId, int secrets, int hashes, OAuthRevocationOutcome? revocation);

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId} reauthorized ({Authentication})")]
    private static partial void Reauthorized(ILogger logger, long accountId, AuthenticationMethod authentication);

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId} trusts the certificate of its {Service} server")]
    private static partial void CertificateTrusted(ILogger logger, long accountId, MailService service);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Secrets no longer used by account {AccountId} could not be deleted ({ErrorKind}); the cleanup after the next start deletes them")]
    private static partial void SecretsNotDeleted(ILogger logger, long accountId, string errorKind);

    /// <summary>
    /// 這次操作建立的機密：<see cref="Keep"/> 之前結束時（失敗、取消或例外）全部刪除。刪除失敗時留給啟動後的機密清理。
    /// </summary>
    private sealed class CreatedSecrets(ISecretStore store)
    {
        private readonly List<SecretId> _ids = [];
        private bool _kept;

        public SecretId Add(SecretId id)
        {
            _ids.Add(id);
            return id;
        }

        public void Keep() => _kept = true;

        public void DeleteUnlessKept()
        {
            if (_kept)
            {
                return;
            }

            foreach (SecretId id in _ids)
            {
                try
                {
                    store.Delete(id);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // 建立於這次啟動的機密不會被這次的清理刪除，下一次啟動時會
                }
            }
        }
    }
}
