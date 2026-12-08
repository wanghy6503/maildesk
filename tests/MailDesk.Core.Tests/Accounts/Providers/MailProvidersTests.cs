using System.Globalization;
using MailDesk.Core.Accounts;
using MailDesk.Core.Accounts.Providers;

namespace MailDesk.Core.Tests.Accounts.Providers;

public sealed class MailProvidersTests
{
    public static TheoryData<string, string, AuthenticationMethod, OAuthProvider?, bool, string, int, ConnectionSecurity, string, int, ConnectionSecurity, UserNameForm> BuiltInProviders => new()
    {
        { "google", "Google", AuthenticationMethod.OAuth2, OAuthProvider.Google, false, "imap.gmail.com", 993, ConnectionSecurity.SslOnConnect, "smtp.gmail.com", 465, ConnectionSecurity.SslOnConnect, UserNameForm.FullAddress },
        { "microsoft", "Microsoft", AuthenticationMethod.OAuth2, OAuthProvider.Microsoft, false, "outlook.office365.com", 993, ConnectionSecurity.SslOnConnect, "smtp.office365.com", 587, ConnectionSecurity.StartTls, UserNameForm.FullAddress },
        { "icloud", "iCloud", AuthenticationMethod.Password, null, true, "imap.mail.me.com", 993, ConnectionSecurity.SslOnConnect, "smtp.mail.me.com", 587, ConnectionSecurity.StartTls, UserNameForm.FullAddress },
        { "yahoo", "Yahoo", AuthenticationMethod.Password, null, true, "imap.mail.yahoo.com", 993, ConnectionSecurity.SslOnConnect, "smtp.mail.yahoo.com", 465, ConnectionSecurity.SslOnConnect, UserNameForm.FullAddress },
        { "fastmail", "Fastmail", AuthenticationMethod.Password, null, true, "imap.fastmail.com", 993, ConnectionSecurity.SslOnConnect, "smtp.fastmail.com", 465, ConnectionSecurity.SslOnConnect, UserNameForm.FullAddress },
    };

    [Theory]
    [MemberData(nameof(BuiltInProviders))]
    public void Each_built_in_provider_describes_its_servers_sign_in_and_user_name(
        string id,
        string displayName,
        AuthenticationMethod authentication,
        OAuthProvider? oAuthProvider,
        bool requiresAppPassword,
        string imapHost,
        int imapPort,
        ConnectionSecurity imapSecurity,
        string smtpHost,
        int smtpPort,
        ConnectionSecurity smtpSecurity,
        UserNameForm userNameForm)
    {
        MailProviderDescriptor? provider = MailProviders.FindById(id);

        Assert.NotNull(provider);
        Assert.Equal(id, provider.Id);
        Assert.Equal(displayName, provider.DisplayName);
        Assert.Equal(authentication, provider.Authentication);
        Assert.Equal(oAuthProvider, provider.OAuthProvider);
        Assert.Equal(requiresAppPassword, provider.RequiresAppPassword);
        Assert.Equal(new ServerEndpoint(imapHost, imapPort, imapSecurity), provider.Incoming);
        Assert.Equal(new ServerEndpoint(smtpHost, smtpPort, smtpSecurity), provider.Outgoing);
        Assert.Equal(userNameForm, provider.UserNameForm);
        Assert.Equal("ProviderSetupHelp_" + id, provider.SetupHelpResourceKey);
    }

    [Fact]
    public void The_table_lists_exactly_the_described_providers_in_display_order()
    {
        Assert.Equal(["google", "microsoft", "icloud", "yahoo", "fastmail"], MailProviders.All.Select(p => p.Id));
    }

    [Theory]
    [InlineData("gmail.com", "google")]
    [InlineData("googlemail.com", "google")]
    [InlineData("outlook.com", "microsoft")]
    [InlineData("hotmail.com", "microsoft")]
    [InlineData("live.com", "microsoft")]
    [InlineData("msn.com", "microsoft")]
    [InlineData("icloud.com", "icloud")]
    [InlineData("me.com", "icloud")]
    [InlineData("mac.com", "icloud")]
    [InlineData("yahoo.com", "yahoo")]
    [InlineData("yahoo.com.tw", "yahoo")]
    [InlineData("ymail.com", "yahoo")]
    [InlineData("fastmail.com", "fastmail")]
    [InlineData("fastmail.fm", "fastmail")]
    public void Common_domains_belong_to_their_provider(string domain, string id)
    {
        Assert.Equal(id, MailProviders.FindByDomain(domain)?.Id);
    }

    [Theory]
    [InlineData("yahoo.co.jp")]
    [InlineData("example.com")]
    [InlineData("mail.gmail.com")]
    [InlineData("GMAIL.COM")]
    public void Domains_outside_the_table_or_not_normalised_belong_to_no_provider(string domain)
    {
        Assert.Null(MailProviders.FindByDomain(domain));
    }

    [Fact]
    public void Every_domain_belongs_to_exactly_one_provider()
    {
        var owners = MailProviders.All
            .SelectMany(p => p.Domains, (p, domain) => (domain, p.Id))
            .GroupBy(entry => entry.domain, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => $"{group.Key}: {string.Join(", ", group.Select(entry => entry.Id))}")
            .ToList();

        Assert.True(owners.Count == 0, "Domains listed more than once: " + string.Join("; ", owners));
    }

    [Fact]
    public void Every_domain_is_lowercase_ascii_and_already_in_its_normalised_form()
    {
        var idn = new IdnMapping { UseStd3AsciiRules = true };
        var invalid = MailProviders.All
            .SelectMany(p => p.Domains)
            .Where(domain => !domain.All(char.IsAscii) || domain.Any(char.IsAsciiLetterUpper) || idn.GetAscii(domain) != domain)
            .ToList();

        Assert.True(invalid.Count == 0, "Domains not in normalised form: " + string.Join(", ", invalid));
    }

    [Fact]
    public void Built_in_providers_never_suggest_an_unencrypted_server()
    {
        Assert.All(MailProviders.All, provider =>
        {
            Assert.NotEqual(ConnectionSecurity.None, provider.Incoming.Security);
            Assert.NotEqual(ConnectionSecurity.None, provider.Outgoing.Security);
        });
    }

    [Fact]
    public void Identifiers_are_matched_exactly()
    {
        Assert.Same(MailProviders.Google, MailProviders.FindById("google"));
        Assert.Null(MailProviders.FindById("Google"));
        Assert.Null(MailProviders.FindById("gmail"));
    }

    [Fact]
    public void A_suggested_server_cannot_be_unencrypted()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServerEndpoint("imap.example.com", 143, ConnectionSecurity.None));
    }

    public static TheoryData<string, Func<MailProviderDescriptor>> InvalidDescriptors => new()
    {
        { "uppercase identifier", () => Descriptor(id: "Example") },
        { "oauth without its provider", () => Descriptor(authentication: AuthenticationMethod.OAuth2) },
        { "password with an oauth provider", () => Descriptor(oAuthProvider: OAuthProvider.Google) },
        { "oauth requiring an app password", () => Descriptor(authentication: AuthenticationMethod.OAuth2, oAuthProvider: OAuthProvider.Google, requiresAppPassword: true) },
        { "no domains", () => Descriptor(domains: []) },
        { "uppercase domain", () => Descriptor(domains: ["Example.com"]) },
        { "unicode domain", () => Descriptor(domains: ["bücher.example"]) },
        { "duplicate domain", () => Descriptor(domains: ["example.com", "example.com"]) },
        { "contacts server over http", () => Descriptor(contactsServer: "http://dav.example.com/") },
        { "relative calendar server", () => Descriptor(calendarServer: "/dav/") },
    };

    public static TheoryData<string, string?, string?> ServicesOfBuiltInProviders => new()
    {
        { "google", null, "https://apidata.googleusercontent.com/caldav/v2/" },
        { "microsoft", null, null },
        { "icloud", "https://contacts.icloud.com/", "https://caldav.icloud.com/" },
        { "yahoo", null, "https://caldav.calendar.yahoo.com/" },
        { "fastmail", "https://carddav.fastmail.com/", "https://caldav.fastmail.com/" },
    };

    [Theory]
    [MemberData(nameof(ServicesOfBuiltInProviders))]
    public void Each_built_in_provider_names_its_contacts_and_calendar_servers_over_https(string id, string? contacts, string? calendar)
    {
        MailProviderDescriptor provider = MailProviders.FindById(id)!;

        Assert.Equal(contacts, provider.ContactsServer?.AbsoluteUri);
        Assert.Equal(calendar, provider.CalendarServer?.AbsoluteUri);
    }

    [Theory]
    [MemberData(nameof(InvalidDescriptors))]
    public void Inconsistent_descriptors_are_rejected(string description, Func<MailProviderDescriptor> create)
    {
        ArgumentNullException.ThrowIfNull(create);
        Assert.True(Record.Exception(create) is ArgumentException, $"Expected {description} to be rejected.");
    }

    private static MailProviderDescriptor Descriptor(
        string id = "example",
        AuthenticationMethod authentication = AuthenticationMethod.Password,
        OAuthProvider? oAuthProvider = null,
        bool requiresAppPassword = false,
        string[]? domains = null,
        string? contactsServer = null,
        string? calendarServer = null) =>
        new(
            id,
            "Example",
            authentication,
            oAuthProvider,
            requiresAppPassword,
            new ServerEndpoint("imap.example.com", 993, ConnectionSecurity.SslOnConnect),
            new ServerEndpoint("smtp.example.com", 465, ConnectionSecurity.SslOnConnect),
            UserNameForm.FullAddress,
            domains ?? ["example.com"])
        {
            ContactsServer = contactsServer is null ? null : new Uri(contactsServer, UriKind.RelativeOrAbsolute),
            CalendarServer = calendarServer is null ? null : new Uri(calendarServer, UriKind.RelativeOrAbsolute),
        };
}
