using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.OAuth;
using MailDesk.Infrastructure.Tests.Contacts.Sync;
using MailDesk.Infrastructure.Tests.Storage;

namespace MailDesk.Infrastructure.Tests.OAuth;

/// <summary>記憶體中的已授予範圍。</summary>
internal sealed class MemoryScopeGrants : IOAuthScopeGrants
{
    public Dictionary<OAuthScopeKind, IReadOnlyList<string>> Saved { get; } = [];

    public Task<IReadOnlyList<string>> ReadAsync(AccountId account, OAuthScopeKind kind, CancellationToken cancellationToken) =>
        Task.FromResult(Saved.GetValueOrDefault(kind) ?? []);

    public Task<bool> SaveAsync(AccountId account, OAuthScopeKind kind, IReadOnlyList<string> scopes, CancellationToken cancellationToken)
    {
        Saved[kind] = [.. scopes];
        return Task.FromResult(true);
    }
}

public sealed class OAuthScopeConsentTests : IAsyncDisposable
{
    private const string GoogleContacts = "https://www.googleapis.com/auth/contacts";
    private const string GoogleCalendar = "https://www.googleapis.com/auth/calendar";
    private const string GraphContacts = "https://graph.microsoft.com/Contacts.ReadWrite";

    private static readonly AccountId Account = new(1);

    private readonly OAuthHarness _h = new();
    private readonly TestStorage _storage = new();
    private readonly FixedAccountSettings _settings = new();
    private readonly MemoryScopeGrants _grants = new();
    private readonly OAuthScopeConsent _consent;

    public OAuthScopeConsentTests()
    {
        _storage.Connection.Execute("INSERT INTO account (id, address, display_name, identity_color, provider, sort_order, created_at) VALUES (1, 'user@example.com', 'User', 1, 'gmail', 0, 0)");
        _consent = new OAuthScopeConsent(_h.Authorizer, _h.Tokens, _h.Secrets, _settings, _storage, _grants, _h.Log.For<OAuthScopeConsent>());
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        _storage.Dispose();
        await _h.DisposeAsync();
    }

    [Fact]
    public async Task Google_consent_asks_for_the_sign_in_scopes_plus_contacts_and_replaces_the_refresh_token()
    {
        SecretId refresh = UseAccount(_h.GoogleClient, _h.Google);
        Assert.Equal(OAuthScopeStatus.NotGranted, await _consent.GetStatusAsync(Account, OAuthScopeKind.Contacts, Token));

        OAuthConsentResult result = await ConsentAsync(OAuthScopeKind.Contacts, _h.Google);

        Assert.Equal(OAuthConsentOutcome.Granted, result.Outcome);
        Assert.Equal("https://mail.google.com/ openid email " + GoogleContacts, _h.Google.LastAuthorizationScope);
        Assert.Equal(_h.Google.CurrentRefreshToken, ((SecretFound)_h.Secrets.Read(refresh)).Value);
        Assert.Equal([GoogleContacts], _grants.Saved[OAuthScopeKind.Contacts]);
        Assert.Equal(OAuthScopeStatus.Granted, await _consent.GetStatusAsync(Account, OAuthScopeKind.Contacts, Token));

        // 交換得到的權杖已放進快取：郵件與通訊錄都不必再刷新
        int requests = _h.Google.TokenRequests.Count;
        await _h.Tokens.GetAccessTokenAsync(_h.GoogleClient, refresh, OAuthScopeKind.Contacts, Token);
        await _h.Tokens.GetAccessTokenAsync(_h.GoogleClient, refresh, Token);
        Assert.Equal(requests, _h.Google.TokenRequests.Count);
    }

    [Fact]
    public async Task Google_consent_for_the_calendar_keeps_the_already_granted_contacts_scope()
    {
        UseAccount(_h.GoogleClient, _h.Google);
        _grants.Saved[OAuthScopeKind.Contacts] = [GoogleContacts];

        OAuthConsentResult result = await ConsentAsync(OAuthScopeKind.Calendar, _h.Google);

        Assert.True(result.Granted);
        Assert.Equal("https://mail.google.com/ openid email " + GoogleCalendar + " " + GoogleContacts, _h.Google.LastAuthorizationScope);
        Assert.Equal([GoogleCalendar], _grants.Saved[OAuthScopeKind.Calendar]);
        Assert.Equal([GoogleContacts], _grants.Saved[OAuthScopeKind.Contacts]);
    }

    [Fact]
    public async Task An_earlier_scope_unchecked_on_the_consent_screen_is_recorded_as_no_longer_granted()
    {
        UseAccount(_h.GoogleClient, _h.Google);
        _grants.Saved[OAuthScopeKind.Contacts] = [GoogleContacts];
        _h.Google.DeclinedScopes.Add(GoogleContacts);

        OAuthConsentResult result = await ConsentAsync(OAuthScopeKind.Calendar, _h.Google);

        Assert.True(result.Granted);
        Assert.Empty(_grants.Saved[OAuthScopeKind.Contacts]);
    }

    [Fact]
    public async Task Unchecking_the_requested_scope_fails_and_changes_nothing()
    {
        SecretId refresh = UseAccount(_h.GoogleClient, _h.Google);
        string before = ((SecretFound)_h.Secrets.Read(refresh)).Value;
        _h.Google.DeclinedScopes.Add(GoogleContacts);

        OAuthConsentResult result = await ConsentAsync(OAuthScopeKind.Contacts, _h.Google);

        Assert.Equal(OAuthConsentOutcome.Failed, result.Outcome);
        Assert.Equal(MailErrorReason.ScopeNotGranted, result.Error!.Reason);
        AssertUnchanged(refresh, before);
    }

    [Fact]
    public async Task Unchecking_the_mail_scope_fails_so_that_mail_keeps_its_refresh_token()
    {
        SecretId refresh = UseAccount(_h.GoogleClient, _h.Google);
        string before = ((SecretFound)_h.Secrets.Read(refresh)).Value;
        _h.Google.DeclinedScopes.Add("https://mail.google.com/");

        OAuthConsentResult result = await ConsentAsync(OAuthScopeKind.Contacts, _h.Google);

        Assert.Equal(MailErrorReason.ScopeNotGranted, result.Error!.Reason);
        AssertUnchanged(refresh, before);
    }

    [Fact]
    public async Task Signing_in_with_another_account_is_refused_and_changes_nothing()
    {
        SecretId refresh = UseAccount(_h.GoogleClient, _h.Google);
        string before = ((SecretFound)_h.Secrets.Read(refresh)).Value;
        _h.Google.Address = "someone-else@example.org";

        OAuthConsentResult result = await ConsentAsync(OAuthScopeKind.Contacts, _h.Google);

        Assert.Equal(OAuthConsentOutcome.WrongAccount, result.Outcome);
        Assert.Equal("someone-else@example.org", result.Address);
        AssertUnchanged(refresh, before);
    }

    [Fact]
    public async Task Denying_access_in_the_browser_fails_and_changes_nothing()
    {
        SecretId refresh = UseAccount(_h.GoogleClient, _h.Google);
        string before = ((SecretFound)_h.Secrets.Read(refresh)).Value;
        _h.Google.AuthorizationError = "access_denied";

        OAuthConsentResult result = await ConsentAsync(OAuthScopeKind.Contacts, _h.Google);

        Assert.Equal(MailErrorReason.AuthorizationDenied, result.Error!.Reason);
        AssertUnchanged(refresh, before);
    }

    [Fact]
    public async Task Cancelling_while_waiting_for_the_browser_changes_nothing()
    {
        SecretId refresh = UseAccount(_h.GoogleClient, _h.Google);
        string before = ((SecretFound)_h.Secrets.Read(refresh)).Value;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);

        Task<OAuthConsentResult> consent = _consent.RequestAsync(Account, OAuthScopeKind.Contacts, cancellationToken: cancel.Token);
        await _h.Browser.Opened.WaitAsync(OAuthHarness.Patience, Token);
        await cancel.CancelAsync();
        OAuthConsentResult result = await consent.WaitAsync(OAuthHarness.Patience, Token);

        Assert.Equal(OAuthConsentOutcome.Cancelled, result.Outcome);
        AssertUnchanged(refresh, before);
    }

    [Fact]
    public async Task Microsoft_consent_exchanges_with_the_mail_scopes_then_confirms_the_Graph_scope_with_the_new_refresh_token()
    {
        SecretId refresh = UseAccount(_h.MicrosoftClient, _h.Microsoft);

        OAuthConsentResult result = await ConsentAsync(OAuthScopeKind.Contacts, _h.Microsoft);

        Assert.True(result.Granted);
        Assert.Equal(OAuthProviderDescriptor.Microsoft.ScopeParameter + " " + GraphContacts, _h.Microsoft.LastAuthorizationScope);
        Assert.Equal(
            ["authorization_code", "refresh_token"],
            _h.Microsoft.TokenRequests.Select(form => form["grant_type"]));
        Assert.Equal(OAuthProviderDescriptor.Microsoft.ScopeParameter, _h.Microsoft.TokenRequests[0]["scope"]);
        Assert.Equal(GraphContacts + " offline_access openid email", _h.Microsoft.TokenRequests[1]["scope"]);
        Assert.Equal(_h.Microsoft.CurrentRefreshToken, ((SecretFound)_h.Secrets.Read(refresh)).Value);
        Assert.Equal([GraphContacts], _grants.Saved[OAuthScopeKind.Contacts]);

        OAuthAccessToken contacts = await _h.Tokens.GetAccessTokenAsync(_h.MicrosoftClient, refresh, OAuthScopeKind.Contacts, Token);
        Assert.Equal(_h.Microsoft.LastAccessToken, contacts.Value);
        Assert.Equal(2, _h.Microsoft.TokenRequests.Count);
    }

    [Fact]
    public async Task Microsoft_consent_that_did_not_grant_the_Graph_scope_fails_and_changes_nothing()
    {
        SecretId refresh = UseAccount(_h.MicrosoftClient, _h.Microsoft);
        string before = ((SecretFound)_h.Secrets.Read(refresh)).Value;
        _h.Microsoft.DeclinedScopes.Add(GraphContacts);

        OAuthConsentResult result = await ConsentAsync(OAuthScopeKind.Contacts, _h.Microsoft);

        Assert.Equal(MailErrorReason.ScopeNotGranted, result.Error!.Reason);
        AssertUnchanged(refresh, before);
    }

    [Fact]
    public async Task Microsoft_calendar_and_password_accounts_are_not_supported_and_open_no_browser()
    {
        UseAccount(_h.MicrosoftClient, _h.Microsoft);
        Assert.Equal(OAuthScopeStatus.NotSupported, await _consent.GetStatusAsync(Account, OAuthScopeKind.Calendar, Token));
        Assert.Equal(OAuthConsentOutcome.NotSupported, (await _consent.RequestAsync(Account, OAuthScopeKind.Calendar, cancellationToken: Token)).Outcome);

        _settings.Result = AccountSettingsReadResult.Loaded(FixedAccountSettings.Password);
        Assert.Equal(OAuthScopeStatus.NotApplicable, await _consent.GetStatusAsync(Account, OAuthScopeKind.Contacts, Token));
        Assert.Equal(OAuthConsentOutcome.NotSupported, (await _consent.RequestAsync(Account, OAuthScopeKind.Contacts, cancellationToken: Token)).Outcome);
        Assert.Equal(0, _h.Browser.OpenCount);
    }

    private SecretId UseAccount(OAuthClientRegistration client, FakeAuthorizationServer server)
    {
        server.Address = "user@example.com";
        SecretId refresh = _h.ProvisionRefreshToken(server);
        _settings.Result = AccountSettingsReadResult.Loaded(OAuthHarness.OAuthSettings(client, refresh));
        return refresh;
    }

    private async Task<OAuthConsentResult> ConsentAsync(OAuthScopeKind kind, FakeAuthorizationServer server)
    {
        Task<OAuthConsentResult> consent = _consent.RequestAsync(Account, kind, cancellationToken: Token);
        Uri authorization = await _h.Browser.Opened.WaitAsync(OAuthHarness.Patience, Token);
        await Loopback.GetAsync(server.Authorize(authorization), Token);
        OAuthConsentResult result = await consent.WaitAsync(OAuthHarness.Patience, Token);
        _h.Observe(result);
        return result;
    }

    private void AssertUnchanged(SecretId refresh, string before)
    {
        Assert.Equal(before, ((SecretFound)_h.Secrets.Read(refresh)).Value);
        Assert.False(_grants.Saved.ContainsKey(OAuthScopeKind.Contacts));
    }
}
