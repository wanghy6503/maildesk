using MailDesk.Core.Accounts;

namespace MailDesk.Core.Tests.Accounts;

public sealed class OAuthClientRegistrationTests
{
    private static readonly SecretId Secret = SecretId.New();

    [Theory]
    [InlineData(null)]
    [InlineData("common")]
    [InlineData("organizations")]
    [InlineData("contoso.onmicrosoft.com")]
    [InlineData("72f988bf-86f1-41af-91ab-2d7cd011db47")]
    public void Microsoft_public_clients_have_no_secret_and_an_optional_tenant(string? tenant)
    {
        var client = new OAuthClientRegistration(OAuthProvider.Microsoft, "client-id", null, tenant);

        Assert.Equal(OAuthProvider.Microsoft, client.Provider);
        Assert.Equal("client-id", client.ClientId);
        Assert.Null(client.ClientSecret);
        Assert.Equal(tenant, client.Tenant);
    }

    [Fact]
    public void Google_desktop_clients_carry_a_reference_to_their_secret()
    {
        var client = new OAuthClientRegistration(OAuthProvider.Google, "client-id.apps.example", Secret, null);

        Assert.Equal(Secret, client.ClientSecret);
        Assert.Null(client.Tenant);
    }

    public static TheoryData<string, Func<OAuthClientRegistration>> InvalidRegistrations => new()
    {
        { "undefined provider", () => new OAuthClientRegistration((OAuthProvider)7, "client-id", null, null) },
        { "blank client id", () => new OAuthClientRegistration(OAuthProvider.Microsoft, " ", null, null) },
        { "uninitialised secret", () => new OAuthClientRegistration(OAuthProvider.Google, "client-id", default(SecretId), null) },
        { "google without a secret", () => new OAuthClientRegistration(OAuthProvider.Google, "client-id", null, null) },
        { "google with a tenant", () => new OAuthClientRegistration(OAuthProvider.Google, "client-id", Secret, "common") },
        { "microsoft with a secret", () => new OAuthClientRegistration(OAuthProvider.Microsoft, "client-id", Secret, null) },
        { "tenant with a path", () => new OAuthClientRegistration(OAuthProvider.Microsoft, "client-id", null, "common/oauth2") },
        { "tenant going up a directory", () => new OAuthClientRegistration(OAuthProvider.Microsoft, "client-id", null, "..%2f") },
        { "tenant with a query", () => new OAuthClientRegistration(OAuthProvider.Microsoft, "client-id", null, "common?x=1") },
        { "blank tenant", () => new OAuthClientRegistration(OAuthProvider.Microsoft, "client-id", null, " ") },
        { "empty tenant", () => new OAuthClientRegistration(OAuthProvider.Microsoft, "client-id", null, string.Empty) },
    };

    [Theory]
    [MemberData(nameof(InvalidRegistrations))]
    public void Invalid_registrations_cannot_be_created(string description, Func<OAuthClientRegistration> create)
    {
        Exception? exception = Record.Exception(create);

        Assert.True(exception is ArgumentException, $"{description}: {exception?.GetType().Name ?? "no exception"}");
    }

    [Fact]
    public void Text_form_names_the_provider_and_tenant_but_not_the_client_id()
    {
        string google = new OAuthClientRegistration(OAuthProvider.Google, "my-own-client-id", Secret, null).ToString();
        string microsoft = new OAuthClientRegistration(OAuthProvider.Microsoft, "my-own-client-id", null, "contoso.onmicrosoft.com").ToString();

        Assert.Equal("Google client", google);
        Assert.Equal("Microsoft client for tenant contoso.onmicrosoft.com", microsoft);
        Assert.DoesNotContain("my-own-client-id", google + microsoft, StringComparison.Ordinal);
    }
}
