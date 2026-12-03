using MailDesk.Core.Accounts;

namespace MailDesk.Core.Tests.Accounts;

public sealed class AccountConnectionSettingsTests
{
    private static readonly SecretId Password = SecretId.New();
    private static readonly SecretId Token = SecretId.New();

    [Fact]
    public void Text_form_shows_the_connection_and_the_secret_reference_but_not_the_user_name()
    {
        var settings = new AccountConnectionSettings(Server("imap.example.com", 993, Password), Server("smtp.example.com", 465, Token));

        string text = settings.ToString();

        Assert.Contains("imap.example.com:993 SslOnConnect Password secret " + Password.Value, text, StringComparison.Ordinal);
        Assert.Contains("smtp.example.com:465", text, StringComparison.Ordinal);
        Assert.DoesNotContain("someone", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Settings_with_the_same_values_are_equal()
    {
        Assert.Equal(
            new AccountConnectionSettings(Server("imap.example.com", 993, Password), Server("smtp.example.com", 465, Token)),
            new AccountConnectionSettings(Server("imap.example.com", 993, Password), Server("smtp.example.com", 465, Token)));
        Assert.NotEqual(Server("imap.example.com", 993, Password), Server("imap.example.com", 993, Token));
    }

    [Fact]
    public void Secret_references_list_each_secret_once()
    {
        Assert.Equal(
            new HashSet<SecretId> { Password, Token },
            new AccountConnectionSettings(Server("imap.example.com", 993, Password), Server("smtp.example.com", 465, Token)).SecretReferences);
        Assert.Equal(
            [Password],
            new AccountConnectionSettings(Server("imap.example.com", 993, Password), Server("smtp.example.com", 465, Password)).SecretReferences);
    }

    public static TheoryData<string, Func<ServerSettings>> InvalidServers => new()
    {
        { "blank host", () => new ServerSettings(" ", 993, ConnectionSecurity.SslOnConnect, "someone", AuthenticationMethod.Password, Password) },
        { "port zero", () => new ServerSettings("imap.example.com", 0, ConnectionSecurity.SslOnConnect, "someone", AuthenticationMethod.Password, Password) },
        { "port above 65535", () => new ServerSettings("imap.example.com", 65536, ConnectionSecurity.SslOnConnect, "someone", AuthenticationMethod.Password, Password) },
        { "undefined security", () => new ServerSettings("imap.example.com", 993, (ConnectionSecurity)7, "someone", AuthenticationMethod.Password, Password) },
        { "blank user name", () => new ServerSettings("imap.example.com", 993, ConnectionSecurity.SslOnConnect, "", AuthenticationMethod.Password, Password) },
        { "undefined authentication", () => new ServerSettings("imap.example.com", 993, ConnectionSecurity.SslOnConnect, "someone", (AuthenticationMethod)7, Password) },
        { "uninitialised secret", () => new ServerSettings("imap.example.com", 993, ConnectionSecurity.SslOnConnect, "someone", AuthenticationMethod.Password, default) },
    };

    [Theory]
    [MemberData(nameof(InvalidServers))]
    public void Invalid_server_settings_cannot_be_created(string description, Func<ServerSettings> create)
    {
        Exception? exception = Record.Exception(create);

        Assert.True(exception is ArgumentException, $"{description}: {exception?.GetType().Name ?? "no exception"}");
    }

    [Fact]
    public void Read_result_carries_settings_only_when_loaded()
    {
        var settings = new AccountConnectionSettings(Server("imap.example.com", 993, Password), Server("smtp.example.com", 465, Token));

        AccountSettingsReadResult loaded = AccountSettingsReadResult.Loaded(settings);
        Assert.True(loaded.IsLoaded);
        Assert.False(loaded.NeedsReconfiguration);
        Assert.Same(settings, loaded.Settings);

        foreach (AccountSettingsStatus status in new[] { AccountSettingsStatus.NotConfigured, AccountSettingsStatus.Unreadable, AccountSettingsStatus.NewerVersion })
        {
            AccountSettingsReadResult result = AccountSettingsReadResult.Unavailable(status);
            Assert.False(result.IsLoaded);
            Assert.True(result.NeedsReconfiguration);
            Assert.Null(result.Settings);
        }

        Assert.False(AccountSettingsReadResult.Unavailable(AccountSettingsStatus.AccountNotFound).NeedsReconfiguration);
        Assert.Throws<ArgumentOutOfRangeException>(() => AccountSettingsReadResult.Unavailable(AccountSettingsStatus.Loaded));
    }

    private static ServerSettings Server(string host, int port, SecretId secret) =>
        new(host, port, ConnectionSecurity.SslOnConnect, "someone@example.com", AuthenticationMethod.Password, secret);
}
