using MailDesk.Core.Accounts;
using MailDesk.Core.Accounts.Providers;

namespace MailDesk.Core.Tests.Accounts.Providers;

public sealed class ProviderAutofillTests
{
    [Theory]
    [InlineData("someone@gmail.com", "google", "someone@gmail.com")]
    [InlineData("Someone@GMAIL.com", "google", "Someone@gmail.com")]
    [InlineData("  someone@Gmail.Com \t", "google", "someone@gmail.com")]
    [InlineData("someone@hotmail.com", "microsoft", "someone@hotmail.com")]
    [InlineData("someone@YAHOO.COM.TW", "yahoo", "someone@yahoo.com.tw")]
    [InlineData("someone@me.com", "icloud", "someone@me.com")]
    [InlineData("someone@fastmail.fm", "fastmail", "someone@fastmail.fm")]
    [InlineData("\"a@b\"@gmail.com", "google", "\"a@b\"@gmail.com")]
    public void An_address_in_a_provider_domain_uses_that_provider(string input, string id, string address)
    {
        Assert.True(ProviderAutofill.TrySuggest(input, out ConnectionSuggestion? suggestion));

        MailProviderDescriptor provider = MailProviders.FindById(id)!;
        Assert.Equal(SuggestionSource.MatchedProvider, suggestion.Source);
        Assert.Same(provider, suggestion.Provider);
        Assert.Equal(provider.OAuthProvider, suggestion.OAuthProvider);
        Assert.Equal(address, suggestion.Address);
        Assert.Equal(
            new ServerSuggestion(provider.Incoming.Host, provider.Incoming.Port, provider.Incoming.Security, address, provider.Authentication),
            suggestion.Incoming);
        Assert.Equal(
            new ServerSuggestion(provider.Outgoing.Host, provider.Outgoing.Port, provider.Outgoing.Security, address, provider.Authentication),
            suggestion.Outgoing);
    }

    [Fact]
    public void A_google_address_signs_in_with_google_oauth_on_both_servers()
    {
        Assert.True(ProviderAutofill.TrySuggest("someone@gmail.com", out ConnectionSuggestion? suggestion));

        Assert.Equal(OAuthProvider.Google, suggestion.OAuthProvider);
        Assert.Equal(AuthenticationMethod.OAuth2, suggestion.Incoming.Authentication);
        Assert.Equal(AuthenticationMethod.OAuth2, suggestion.Outgoing.Authentication);
    }

    [Theory]
    [InlineData("someone@example.com", "example.com", "someone@example.com")]
    [InlineData("someone@Mail.Example.ORG", "mail.example.org", "someone@mail.example.org")]
    [InlineData("someone@mail.gmail.com", "mail.gmail.com", "someone@mail.gmail.com")]
    [InlineData("someone@gmail.com.example.net", "gmail.com.example.net", "someone@gmail.com.example.net")]
    [InlineData("someone@yahoo.co.jp", "yahoo.co.jp", "someone@yahoo.co.jp")]
    public void Other_domains_including_subdomains_of_a_provider_are_guessed_from_the_domain(string input, string domain, string address)
    {
        Assert.True(ProviderAutofill.TrySuggest(input, out ConnectionSuggestion? suggestion));

        Assert.Equal(SuggestionSource.GuessedFromDomain, suggestion.Source);
        Assert.Null(suggestion.Provider);
        Assert.Null(suggestion.OAuthProvider);
        Assert.Equal(address, suggestion.Address);
        Assert.Equal(new ServerSuggestion("imap." + domain, 993, ConnectionSecurity.SslOnConnect, address, AuthenticationMethod.Password), suggestion.Incoming);
        Assert.Equal(new ServerSuggestion("smtp." + domain, 465, ConnectionSecurity.SslOnConnect, address, AuthenticationMethod.Password), suggestion.Outgoing);
    }

    [Theory]
    [InlineData("someone@bücher.example", "xn--bcher-kva.example")]
    [InlineData("someone@BÜCHER.example", "xn--bcher-kva.example")]
    [InlineData("someone@例子.example", "xn--fsqu00a.example")]
    [InlineData("someone@xn--bcher-kva.example", "xn--bcher-kva.example")]
    public void International_domains_are_matched_and_used_in_their_ascii_form(string input, string asciiDomain)
    {
        Assert.True(ProviderAutofill.TrySuggest(input, out ConnectionSuggestion? suggestion));

        Assert.Equal(SuggestionSource.GuessedFromDomain, suggestion.Source);
        Assert.Equal("someone@" + asciiDomain, suggestion.Address);
        Assert.Equal("imap." + asciiDomain, suggestion.Incoming.Host);
        Assert.Equal("smtp." + asciiDomain, suggestion.Outgoing.Host);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("someone")]
    [InlineData("someone@")]
    [InlineData("someone@   ")]
    [InlineData("@gmail.com")]
    [InlineData("someone@gmail.com.")]
    [InlineData("someone@gm ail.com")]
    [InlineData("someone @ gmail.com")]
    [InlineData("someone@gmail..com")]
    [InlineData("someone@.gmail.com")]
    [InlineData("someone@under_score.example")]
    [InlineData("someone@exa\u0000mple.com")]
    public void Input_without_a_usable_domain_is_rejected(string? input)
    {
        Assert.False(ProviderAutofill.TrySuggest(input, out ConnectionSuggestion? suggestion));
        Assert.Null(suggestion);
        Assert.False(ProviderAutofill.TrySuggestFor(MailProviders.Google, input, out suggestion));
        Assert.Null(suggestion);
    }

    [Fact]
    public void A_chosen_provider_applies_to_a_custom_domain()
    {
        Assert.True(ProviderAutofill.TrySuggestFor(MailProviders.Microsoft, "someone@Example.com", out ConnectionSuggestion? suggestion));

        Assert.Equal(SuggestionSource.ChosenProvider, suggestion.Source);
        Assert.Same(MailProviders.Microsoft, suggestion.Provider);
        Assert.Equal(OAuthProvider.Microsoft, suggestion.OAuthProvider);
        Assert.Equal("someone@example.com", suggestion.Address);
        Assert.Equal(new ServerSuggestion("outlook.office365.com", 993, ConnectionSecurity.SslOnConnect, "someone@example.com", AuthenticationMethod.OAuth2), suggestion.Incoming);
        Assert.Equal(new ServerSuggestion("smtp.office365.com", 587, ConnectionSecurity.StartTls, "someone@example.com", AuthenticationMethod.OAuth2), suggestion.Outgoing);
    }

    [Fact]
    public void A_provider_that_wants_the_local_part_gets_the_part_before_the_at_sign_as_user_name()
    {
        var provider = new MailProviderDescriptor(
            "example",
            "Example",
            AuthenticationMethod.Password,
            null,
            false,
            new ServerEndpoint("imap.example.net", 993, ConnectionSecurity.SslOnConnect),
            new ServerEndpoint("smtp.example.net", 465, ConnectionSecurity.SslOnConnect),
            UserNameForm.LocalPart,
            ["example.net"]);

        Assert.True(ProviderAutofill.TrySuggestFor(provider, "someone@example.net", out ConnectionSuggestion? suggestion));

        Assert.Equal("someone", suggestion.Incoming.UserName);
        Assert.Equal("someone", suggestion.Outgoing.UserName);
        Assert.Equal("someone@example.net", suggestion.Address);
    }

    [Fact]
    public void Suggestions_with_user_changes_compose_server_settings_once_the_secret_exists()
    {
        Assert.True(ProviderAutofill.TrySuggest("someone@example.com", out ConnectionSuggestion? suggestion));
        SecretId secret = SecretId.New();
        const string Fingerprint = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";

        ServerSettings incoming = (suggestion.Incoming with { Host = "mail.example.com" }).ToServerSettings(secret, Fingerprint);
        ServerSettings outgoing = (suggestion.Outgoing with { Port = 587, Security = ConnectionSecurity.StartTls }).ToServerSettings(secret);

        Assert.Equal(new ServerSettings("mail.example.com", 993, ConnectionSecurity.SslOnConnect, "someone@example.com", AuthenticationMethod.Password, secret, Fingerprint), incoming);
        Assert.Equal(new ServerSettings("smtp.example.com", 587, ConnectionSecurity.StartTls, "someone@example.com", AuthenticationMethod.Password, secret), outgoing);
    }

    [Fact]
    public void Composing_settings_applies_the_same_validation_as_server_settings()
    {
        Assert.True(ProviderAutofill.TrySuggest("someone@example.com", out ConnectionSuggestion? suggestion));

        Assert.ThrowsAny<ArgumentException>(() => (suggestion.Incoming with { Host = " " }).ToServerSettings(SecretId.New()));
        Assert.ThrowsAny<ArgumentException>(() => (suggestion.Incoming with { Port = 0 }).ToServerSettings(SecretId.New()));
        Assert.ThrowsAny<ArgumentException>(() => suggestion.Incoming.ToServerSettings(default));
        Assert.ThrowsAny<ArgumentException>(
            () => (suggestion.Incoming with { Security = ConnectionSecurity.None }).ToServerSettings(SecretId.New(), new string('a', 64)));
    }

    [Fact]
    public void Text_form_shows_the_servers_but_not_the_address()
    {
        Assert.True(ProviderAutofill.TrySuggest("someone@gmail.com", out ConnectionSuggestion? suggestion));

        string text = suggestion.ToString();

        Assert.Contains("google", text, StringComparison.Ordinal);
        Assert.Contains("imap.gmail.com:993 SslOnConnect OAuth2", text, StringComparison.Ordinal);
        Assert.DoesNotContain("someone", text, StringComparison.Ordinal);
        Assert.DoesNotContain("someone", suggestion.Incoming.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(993, ConnectionSecurity.SslOnConnect)]
    [InlineData(465, ConnectionSecurity.SslOnConnect)]
    [InlineData(143, ConnectionSecurity.StartTls)]
    [InlineData(587, ConnectionSecurity.StartTls)]
    [InlineData(25, ConnectionSecurity.StartTls)]
    [InlineData(110, null)]
    [InlineData(2525, null)]
    [InlineData(80, null)]
    [InlineData(0, null)]
    [InlineData(-1, null)]
    [InlineData(65536, null)]
    public void Well_known_ports_suggest_their_encryption_and_other_ports_suggest_nothing(int port, ConnectionSecurity? expected)
    {
        Assert.Equal(expected, ProviderAutofill.SuggestSecurity(port));
    }

    [Fact]
    public void No_port_ever_suggests_an_unencrypted_connection()
    {
        for (int port = -1; port <= 65536; port++)
        {
            ConnectionSecurity? security = ProviderAutofill.SuggestSecurity(port);
            Assert.True(security != ConnectionSecurity.None, $"Port {port} suggested no encryption.");
        }
    }
}
