using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.OAuth;

namespace MailDesk.Infrastructure.Tests.OAuth;

public sealed class OAuthScopedTokenTests : IAsyncDisposable
{
    private const string GraphContacts = "https://graph.microsoft.com/Contacts.ReadWrite";
    private const string GoogleContacts = "https://www.googleapis.com/auth/contacts";

    private readonly OAuthHarness _h = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _h.DisposeAsync();

    [Fact]
    public void Descriptors_name_the_contacts_and_calendar_scopes_and_Microsoft_has_no_calendar()
    {
        Assert.Equal([GoogleContacts], OAuthProviderDescriptor.Google.ScopesFor(OAuthScopeKind.Contacts));
        Assert.Equal(["https://www.googleapis.com/auth/calendar"], OAuthProviderDescriptor.Google.ScopesFor(OAuthScopeKind.Calendar));
        Assert.Equal([GraphContacts], OAuthProviderDescriptor.Microsoft.ScopesFor(OAuthScopeKind.Contacts));
        Assert.False(OAuthProviderDescriptor.Microsoft.Supports(OAuthScopeKind.Calendar));
        Assert.Equal(OAuthProviderDescriptor.Microsoft.MailScopes, OAuthProviderDescriptor.Microsoft.ScopesFor(OAuthScopeKind.Mail));
        Assert.Equal(GraphContacts + " offline_access openid email", OAuthProviderDescriptor.Microsoft.TokenScopeParameter(OAuthScopeKind.Contacts));
        Assert.Equal(OAuthProviderDescriptor.Microsoft.ScopeParameter, OAuthProviderDescriptor.Microsoft.TokenScopeParameter(OAuthScopeKind.Mail));
        Assert.Equal(
            "https://mail.google.com/ openid email " + GoogleContacts + " https://www.googleapis.com/auth/calendar",
            OAuthProviderDescriptor.Google.ConsentScopeParameter([OAuthScopeKind.Contacts, OAuthScopeKind.Calendar, OAuthScopeKind.Contacts]));
    }

    [Fact]
    public async Task Mail_and_contacts_tokens_are_cached_and_refreshed_separately_with_the_scope_of_their_resource()
    {
        SecretId refresh = _h.ProvisionRefreshToken(_h.Microsoft);
        _h.Microsoft.Grant(GraphContacts);

        OAuthAccessToken mail = await _h.Tokens.GetAccessTokenAsync(_h.MicrosoftClient, refresh, Token);
        OAuthAccessToken contacts = await _h.Tokens.GetAccessTokenAsync(_h.MicrosoftClient, refresh, OAuthScopeKind.Contacts, Token);
        OAuthAccessToken mailAgain = await _h.Tokens.GetAccessTokenAsync(_h.MicrosoftClient, refresh, Token);
        OAuthAccessToken contactsAgain = await _h.Tokens.GetAccessTokenAsync(_h.MicrosoftClient, refresh, OAuthScopeKind.Contacts, Token);

        Assert.NotEqual(mail.Value, contacts.Value);
        Assert.Same(mail, mailAgain);
        Assert.Same(contacts, contactsAgain);
        Assert.Equal(
            [OAuthProviderDescriptor.Microsoft.ScopeParameter, GraphContacts + " offline_access openid email"],
            _h.Microsoft.TokenRequests.Select(form => form["scope"]));
    }

    [Fact]
    public async Task Rejecting_the_contacts_token_discards_only_that_token()
    {
        SecretId refresh = _h.ProvisionRefreshToken(_h.Microsoft);
        _h.Microsoft.Grant(GraphContacts);
        OAuthAccessToken mail = await _h.Tokens.GetAccessTokenAsync(_h.MicrosoftClient, refresh, Token);
        OAuthAccessToken contacts = await _h.Tokens.GetAccessTokenAsync(_h.MicrosoftClient, refresh, OAuthScopeKind.Contacts, Token);

        _h.Tokens.Reject(refresh, contacts.Value);

        Assert.Same(mail, await _h.Tokens.GetAccessTokenAsync(_h.MicrosoftClient, refresh, Token));
        Assert.NotEqual(contacts.Value, (await _h.Tokens.GetAccessTokenAsync(_h.MicrosoftClient, refresh, OAuthScopeKind.Contacts, Token)).Value);
        Assert.Equal(3, _h.Microsoft.TokenRequests.Count);
    }

    [Fact]
    public async Task Microsoft_refusing_consent_for_the_contacts_scope_is_classified_as_scope_not_granted_and_mail_keeps_working()
    {
        SecretId refresh = _h.ProvisionRefreshToken(_h.Microsoft);

        MailError error = await _h.FailureOfAsync(async () => await _h.Tokens.GetAccessTokenAsync(_h.MicrosoftClient, refresh, OAuthScopeKind.Contacts, Token));

        Assert.Equal(MailErrorReason.ScopeNotGranted, error.Reason);
        Assert.Contains("AADSTS65001", error.Diagnostic, StringComparison.Ordinal);
        await _h.Tokens.GetAccessTokenAsync(_h.MicrosoftClient, refresh, Token);
    }

    [Fact]
    public async Task Google_refresh_without_the_contacts_scope_in_the_response_is_scope_not_granted()
    {
        SecretId refresh = _h.ProvisionRefreshToken(_h.Google);

        MailError error = await _h.FailureOfAsync(async () => await _h.Tokens.GetAccessTokenAsync(_h.GoogleClient, refresh, OAuthScopeKind.Contacts, Token));

        Assert.Equal(MailErrorReason.ScopeNotGranted, error.Reason);
        Assert.DoesNotContain(_h.Google.TokenRequests, form => form.ContainsKey("scope"));
    }

    [Fact]
    public async Task Google_returns_the_contacts_token_when_the_refresh_token_covers_the_scope()
    {
        SecretId refresh = _h.ProvisionRefreshToken(_h.Google);
        _h.Google.Grant(GoogleContacts);

        OAuthAccessToken contacts = await _h.Tokens.GetAccessTokenAsync(_h.GoogleClient, refresh, OAuthScopeKind.Contacts, Token);

        Assert.Equal(_h.Google.LastAccessToken, contacts.Value);
    }

    [Fact]
    public async Task An_unsupported_kind_fails_without_a_token_request()
    {
        SecretId refresh = _h.ProvisionRefreshToken(_h.Microsoft);

        MailError error = await _h.FailureOfAsync(async () => await _h.Tokens.GetAccessTokenAsync(_h.MicrosoftClient, refresh, OAuthScopeKind.Calendar, Token));

        Assert.Equal(MailErrorReason.ScopeNotGranted, error.Reason);
        Assert.Empty(_h.Microsoft.TokenRequests);
    }

    [Fact]
    public async Task Refreshes_of_different_kinds_for_one_refresh_token_run_one_after_another_and_keep_the_rotated_token()
    {
        SecretId refresh = _h.ProvisionRefreshToken(_h.Microsoft);
        _h.Microsoft.Grant(GraphContacts);
        _h.Microsoft.RotateRefreshTokens = true;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _h.Microsoft.RefreshGate = gate;

        Task<OAuthAccessToken> mail = _h.Tokens.GetAccessTokenAsync(_h.MicrosoftClient, refresh, Token).AsTask();
        await _h.Microsoft.RefreshArrived.WaitAsync(OAuthHarness.Patience, Token);
        Task<OAuthAccessToken> contacts = _h.Tokens.GetAccessTokenAsync(_h.MicrosoftClient, refresh, OAuthScopeKind.Contacts, Token).AsTask();
        await Task.Delay(50, Token);

        // 第二個刷新等第一個結束才送出：伺服器只收到一個請求
        Assert.Single(_h.Microsoft.TokenRequests);
        gate.SetResult();
        await Task.WhenAll(mail, contacts).WaitAsync(OAuthHarness.Patience, Token);

        Assert.Equal(2, _h.Microsoft.TokenRequests.Count);
        Assert.Equal(_h.Microsoft.CurrentRefreshToken, ((SecretFound)_h.Secrets.Read(refresh)).Value);
    }
}
