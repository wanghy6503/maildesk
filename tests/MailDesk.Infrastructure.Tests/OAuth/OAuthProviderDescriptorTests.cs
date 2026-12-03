using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.OAuth;

namespace MailDesk.Infrastructure.Tests.OAuth;

public sealed class OAuthProviderDescriptorTests
{
    private static readonly OAuthClientRegistration GoogleClient =
        new(OAuthProvider.Google, OAuthHarness.GoogleClientId, SecretId.Parse("0123456789abcdef0123456789abcdef"), null);

    [Fact]
    public void Google_uses_its_endpoints_offline_consent_and_the_mail_scope()
    {
        OAuthProviderDescriptor google = OAuthProviderDescriptor.For(OAuthProvider.Google);

        Assert.Same(OAuthProviderDescriptor.Google, google);
        Assert.Equal("https://accounts.google.com/o/oauth2/v2/auth", google.AuthorizationEndpointFor(GoogleClient).AbsoluteUri);
        Assert.Equal("https://oauth2.googleapis.com/token", google.TokenEndpointFor(GoogleClient).AbsoluteUri);
        Assert.Equal("https://oauth2.googleapis.com/revoke", google.RevocationEndpointFor(GoogleClient)!.AbsoluteUri);
        Assert.Equal(["https://mail.google.com/", "openid", "email"], google.Scopes);
        Assert.Equal(["https://mail.google.com/"], google.MailScopes);
        Assert.Equal([new("access_type", "offline"), new("prompt", "consent")], google.AuthorizationParameters);
        Assert.True(google.RequiresClientSecret);
        Assert.False(google.SendsScopeInTokenRequests);
        Assert.Equal(["email"], google.AddressClaims);
        Assert.Equal("http://127.0.0.1:50123", google.RedirectUriFor(50123));
    }

    [Theory]
    [InlineData(null, "common")]
    [InlineData("example.com", "example.com")]
    [InlineData("00000000-0000-4000-8000-000000000001", "00000000-0000-4000-8000-000000000001")]
    public void Microsoft_endpoints_use_the_client_tenant_or_common(string? tenant, string expected)
    {
        var client = new OAuthClientRegistration(OAuthProvider.Microsoft, OAuthHarness.MicrosoftClientId, null, tenant);
        OAuthProviderDescriptor microsoft = OAuthProviderDescriptor.Microsoft;

        Assert.Equal($"https://login.microsoftonline.com/{expected}/oauth2/v2.0/authorize", microsoft.AuthorizationEndpointFor(client).AbsoluteUri);
        Assert.Equal($"https://login.microsoftonline.com/{expected}/oauth2/v2.0/token", microsoft.TokenEndpointFor(client).AbsoluteUri);
        Assert.Null(microsoft.RevocationEndpointFor(client));
    }

    [Fact]
    public void Microsoft_asks_for_IMAP_SMTP_and_offline_access_and_sends_the_scope_without_a_secret()
    {
        OAuthProviderDescriptor microsoft = OAuthProviderDescriptor.Microsoft;

        Assert.Equal(
            "https://outlook.office.com/IMAP.AccessAsUser.All https://outlook.office.com/SMTP.Send offline_access openid email",
            microsoft.ScopeParameter);
        Assert.Equal(["https://outlook.office.com/IMAP.AccessAsUser.All", "https://outlook.office.com/SMTP.Send"], microsoft.MailScopes);
        Assert.Equal([new("prompt", "select_account")], microsoft.AuthorizationParameters);
        Assert.False(microsoft.RequiresClientSecret);
        Assert.True(microsoft.SendsScopeInTokenRequests);
        Assert.Equal(["email", "preferred_username"], microsoft.AddressClaims);
        Assert.Equal("http://localhost:50123", microsoft.RedirectUriFor(50123));
    }

    [Theory]
    [InlineData("http://accounts.example.com/authorize")]
    [InlineData("/relative/authorize")]
    [InlineData("https://accounts.example.com/authorize?extra=1")]
    [InlineData("https://user:password@accounts.example.com/authorize")]
    [InlineData("")]
    public void Endpoints_must_be_absolute_https_addresses(string endpoint)
    {
        Assert.Throws<ArgumentException>(() => Descriptor(authorizationEndpoint: endpoint));
        Assert.Throws<ArgumentException>(() => Descriptor(tokenEndpoint: endpoint));
        Assert.Throws<ArgumentException>(() => Descriptor(revocationEndpoint: endpoint));
    }

    [Fact]
    public void Descriptor_rejects_inconsistent_values()
    {
        Assert.Throws<ArgumentException>(() => Descriptor(mailScopes: ["https://mail.example.com/not-requested"]));
        Assert.Throws<ArgumentException>(() => Descriptor(scopes: ["two words"]));
        Assert.Throws<ArgumentException>(() => Descriptor(redirectHost: "0.0.0.0"));
        Assert.Throws<ArgumentException>(() => Descriptor(redirectPath: "callback"));
        Assert.Throws<ArgumentException>(() => Descriptor(redirectPath: "/callback?x=1"));
        Assert.Throws<ArgumentException>(() => Descriptor(addressClaims: []));
        Assert.Throws<ArgumentException>(() => Descriptor(parameters: [new("state", "fixed")]));
        Assert.Throws<ArgumentException>(() => Descriptor(tokenEndpoint: "https://login.example.com/{tenant}/token", defaultTenant: null));
    }

    [Fact]
    public void Redirect_address_keeps_a_path_other_than_the_root()
    {
        Assert.Equal("http://localhost:50123/desktop", Descriptor(redirectHost: "localhost", redirectPath: "/desktop").RedirectUriFor(50123));
    }

    [Fact]
    public void Client_of_another_provider_is_rejected()
    {
        var microsoftClient = new OAuthClientRegistration(OAuthProvider.Microsoft, OAuthHarness.MicrosoftClientId, null, null);

        Assert.Throws<ArgumentException>(() => OAuthProviderDescriptor.Google.TokenEndpointFor(microsoftClient));
    }

    private static OAuthProviderDescriptor Descriptor(
        string authorizationEndpoint = "https://accounts.example.com/authorize",
        string tokenEndpoint = "https://accounts.example.com/token",
        string? revocationEndpoint = null,
        string[]? scopes = null,
        string[]? mailScopes = null,
        KeyValuePair<string, string>[]? parameters = null,
        string redirectHost = "127.0.0.1",
        string redirectPath = "/",
        string[]? addressClaims = null,
        string? defaultTenant = null) =>
        new(
            OAuthProvider.Google,
            authorizationEndpoint,
            tokenEndpoint,
            revocationEndpoint,
            scopes ?? ["https://mail.example.com/", "openid"],
            mailScopes ?? ["https://mail.example.com/"],
            parameters ?? [],
            redirectHost,
            redirectPath,
            requiresClientSecret: true,
            sendsScopeInTokenRequests: false,
            addressClaims ?? ["email"],
            defaultTenant);
}
