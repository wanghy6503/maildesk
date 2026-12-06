using System.Text.Json.Nodes;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Accounts;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Tests.Secrets;
using MailDesk.Infrastructure.Tests.Storage;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Tests.Accounts;

public sealed class AccountSettingsStoreTests : IDisposable
{
    /// <summary>與 <see cref="Sample"/> 相同的設定，以目前版本的格式寫成。</summary>
    private const string ValidDocument =
        """{"version":2,"incoming":{"host":"imap.example.com","port":993,"security":"SslOnConnect","userName":"user@example.com","authentication":"Password","secret":"0123456789abcdef0123456789abcdef","pinnedCertificate":"00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff"},"outgoing":{"host":"smtp.example.com","port":587,"security":"StartTls","userName":"user@example.com","authentication":"OAuth2","secret":"fedcba9876543210fedcba9876543210"},"oauth":{"provider":"Google","clientId":"desktop-client.example","clientSecret":"11111111111111111111111111111111"}}""";

    /// <summary>第 1 版寫出的設定：沒有放行憑證與 OAuth 用戶端。</summary>
    private const string Version1Document =
        """{"version":1,"incoming":{"host":"imap.example.com","port":993,"security":"SslOnConnect","userName":"user@example.com","authentication":"Password","secret":"0123456789abcdef0123456789abcdef"},"outgoing":{"host":"smtp.example.com","port":587,"security":"StartTls","userName":"user@example.com","authentication":"Password","secret":"0123456789abcdef0123456789abcdef"}}""";

    private const string Fingerprint = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";

    private static readonly AccountId Account = new(1);
    private static readonly SecretId Password = SecretId.Parse("0123456789abcdef0123456789abcdef");
    private static readonly SecretId RefreshToken = SecretId.Parse("fedcba9876543210fedcba9876543210");
    private static readonly SecretId ClientSecret = SecretId.Parse("11111111111111111111111111111111");

    private readonly TestStorage _storage = new();
    private readonly RecordingLogger<AccountSettingsStore> _logger = new();
    private readonly AccountSettingsStore _store;

    public AccountSettingsStoreTests()
    {
        _store = new AccountSettingsStore(_storage, _storage, _logger);
        TestAccounts.Insert(_storage.Connection, Account.Value);
    }

    public void Dispose() => _storage.Dispose();

    [Fact]
    public async Task Written_settings_read_back_equal()
    {
        AccountConnectionSettings settings = Sample();

        Assert.True(await _store.WriteAsync(Account, settings, TestContext.Current.CancellationToken));
        AccountSettingsReadResult result = await _store.ReadAsync(Account, TestContext.Current.CancellationToken);

        Assert.Equal(AccountSettingsStatus.Loaded, result.Status);
        Assert.Equal(settings, result.Settings);
        Assert.False(result.NeedsReconfiguration);
    }

    [Fact]
    public async Task Settings_are_versioned_json_with_enum_names_and_only_references_to_secrets()
    {
        await _store.WriteAsync(Account, Sample(), TestContext.Current.CancellationToken);

        JsonObject root = (JsonObject)JsonNode.Parse(RawSettings())!;

        Assert.Equal(2, (int)root["version"]!);
        Assert.Equal("imap.example.com", (string)root["incoming"]!["host"]!);
        Assert.Equal(993, (int)root["incoming"]!["port"]!);
        Assert.Equal("SslOnConnect", (string)root["incoming"]!["security"]!);
        Assert.Equal("Password", (string)root["incoming"]!["authentication"]!);
        Assert.Equal("user@example.com", (string)root["incoming"]!["userName"]!);
        Assert.Equal(Password.Value, (string)root["incoming"]!["secret"]!);
        Assert.Equal(Fingerprint, (string)root["incoming"]!["pinnedCertificate"]!);
        Assert.Equal("StartTls", (string)root["outgoing"]!["security"]!);
        Assert.Equal("OAuth2", (string)root["outgoing"]!["authentication"]!);
        Assert.Equal(RefreshToken.Value, (string)root["outgoing"]!["secret"]!);
        Assert.False(((JsonObject)root["outgoing"]!).ContainsKey("pinnedCertificate"));
        Assert.Equal("Google", (string)root["oauth"]!["provider"]!);
        Assert.Equal("desktop-client.example", (string)root["oauth"]!["clientId"]!);
        Assert.Equal(ClientSecret.Value, (string)root["oauth"]!["clientSecret"]!);
        Assert.False(((JsonObject)root["oauth"]!).ContainsKey("tenant"));

        // 其他測試以這份內容為基礎製造損壞的設定，所以它必須正是目前版本寫出的內容
        Assert.Equal(ValidDocument, RawSettings());
    }

    [Fact]
    public async Task Write_is_an_interactive_local_change_of_the_account()
    {
        await _store.WriteAsync(Account, Sample(), TestContext.Current.CancellationToken);

        ChangeSet set = Assert.Single(_storage.Published);
        Assert.Equal(ChangeOrigin.LocalAction, set.Origin);
        Assert.Equal([Account], set.Accounts);
        Assert.Empty(set.Folders);
        Assert.Empty(set.Threads);
        Assert.Empty(set.Messages);
    }

    [Fact]
    public async Task Writing_to_an_account_that_does_not_exist_returns_false_and_publishes_nothing()
    {
        Assert.False(await _store.WriteAsync(new AccountId(42), Sample(), TestContext.Current.CancellationToken));

        Assert.Empty(_storage.Published);
        Assert.Equal(AccountSettingsStatus.AccountNotFound, (await _store.ReadAsync(new AccountId(42), TestContext.Current.CancellationToken)).Status);
    }

    [Fact]
    public async Task New_account_row_has_not_been_configured_yet()
    {
        AccountSettingsReadResult result = await _store.ReadAsync(Account, TestContext.Current.CancellationToken);

        Assert.Equal(AccountSettingsStatus.NotConfigured, result.Status);
        Assert.True(result.NeedsReconfiguration);
        Assert.Null(result.Settings);
        Assert.Empty(await _store.ListSecretsAsync(Account, TestContext.Current.CancellationToken));
    }

    public static TheoryData<string, string> UnreadableContents => new()
    {
        { "not json", """{ "version": 1, "incoming": """ },
        { "not an object", """[1, 2]""" },
        { "version is text", """{ "version": "1" }""" },
        { "version is zero", """{ "version": 0, "incoming": {} }""" },
        { "no version", """{ "incoming": {} }""" },
        { "missing server", Replace("\"outgoing\":", "\"other\":") },
        { "null host", Replace("\"host\":\"imap.example.com\"", "\"host\":null") },
        { "blank host", Replace("\"host\":\"imap.example.com\"", "\"host\":\" \"") },
        { "port as text", Replace("\"port\":993", "\"port\":\"993\"") },
        { "port out of range", Replace("\"port\":993", "\"port\":70000") },
        { "secret is a path", Replace("\"0123456789abcdef0123456789abcdef\"", "\"..\\\\..\\\\settings.json\"") },
        { "secret in upper case", Replace("\"0123456789abcdef0123456789abcdef\"", "\"0123456789ABCDEF0123456789ABCDEF\"") },
        { "unknown security name", Replace("\"SslOnConnect\"", "\"QuantumTunnel\"") },
        { "security as a number", Replace("\"SslOnConnect\"", "0") },
        { "security as a numeric name", Replace("\"SslOnConnect\"", "\"2\"") },
        { "unknown authentication name", Replace("\"OAuth2\"", "\"Kerberos\"") },
        { "oauth server without a client", Replace(",\"oauth\":{\"provider\":\"Google\",\"clientId\":\"desktop-client.example\",\"clientSecret\":\"11111111111111111111111111111111\"}", string.Empty) },
        { "client without an oauth server", Replace("\"authentication\":\"OAuth2\"", "\"authentication\":\"Password\"") },
        { "unknown oauth provider", Replace("\"Google\"", "\"Yahoo\"") },
        { "google client without its secret", Replace(",\"clientSecret\":\"11111111111111111111111111111111\"", string.Empty) },
        { "google client with a tenant", Replace("\"clientSecret\":", "\"tenant\":\"common\",\"clientSecret\":") },
        { "client secret is a path", Replace("\"11111111111111111111111111111111\"", "\"..\\\\..\\\\settings.json\"") },
        { "blank client id", Replace("\"desktop-client.example\"", "\" \"") },
        { "pinned certificate in upper case", Replace(Fingerprint, Fingerprint.ToUpperInvariant()) },
        { "pinned certificate too short", Replace(Fingerprint, Fingerprint[..62]) },
    };

    [Theory]
    [MemberData(nameof(UnreadableContents))]
    public async Task Unreadable_settings_need_reconfiguration_and_are_left_unchanged(string description, string content)
    {
        SetRawSettings(content);

        AccountSettingsReadResult result = await _store.ReadAsync(Account, TestContext.Current.CancellationToken);

        Assert.True(result.Status == AccountSettingsStatus.Unreadable, $"{description}: {result.Status}");
        Assert.True(result.NeedsReconfiguration);
        Assert.Null(result.Settings);
        Assert.Equal(content, RawSettings());
        Assert.Empty(_storage.Published);
        (LogLevel level, string message) = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Warning, level);
        Assert.Contains("Unreadable", message, StringComparison.Ordinal);
        Assert.DoesNotContain("user@example.com", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Settings_written_by_a_newer_version_need_reconfiguration_and_are_left_unchanged()
    {
        string content = """{ "version": 3, "servers": [ { "secret": "fedcba9876543210fedcba9876543210" } ] }""";
        SetRawSettings(content);

        AccountSettingsReadResult result = await _store.ReadAsync(Account, TestContext.Current.CancellationToken);

        Assert.Equal(AccountSettingsStatus.NewerVersion, result.Status);
        Assert.True(result.NeedsReconfiguration);
        Assert.Equal(content, RawSettings());
        Assert.Contains("NewerVersion", Assert.Single(_logger.Entries).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Enum_names_are_matched_without_regard_to_case()
    {
        SetRawSettings(Replace("\"SslOnConnect\"", "\"sslonconnect\"")
            .Replace("\"OAuth2\"", "\"oauth2\"", StringComparison.Ordinal)
            .Replace("\"Google\"", "\"google\"", StringComparison.Ordinal));

        AccountSettingsReadResult result = await _store.ReadAsync(Account, TestContext.Current.CancellationToken);

        Assert.Equal(Sample(), result.Settings);
    }

    [Fact]
    public async Task Version_1_settings_read_as_the_current_version_without_pinned_certificates_or_a_client()
    {
        SetRawSettings(Version1Document);

        AccountSettingsReadResult result = await _store.ReadAsync(Account, TestContext.Current.CancellationToken);

        Assert.Equal(AccountSettingsStatus.Loaded, result.Status);
        Assert.Null(result.Settings!.Incoming.PinnedCertificate);
        Assert.Null(result.Settings.OAuthClient);
        Assert.Equal(Password, result.Settings.Outgoing.Secret);
        Assert.Equal(Version1Document, RawSettings());
    }

    [Fact]
    public async Task Version_1_oauth_settings_have_no_client_so_they_need_reconfiguration()
    {
        string content = Version1Document.Replace(
            "\"authentication\":\"Password\",\"secret\":\"0123456789abcdef0123456789abcdef\"}}",
            "\"authentication\":\"OAuth2\",\"secret\":\"fedcba9876543210fedcba9876543210\"}}",
            StringComparison.Ordinal);
        Assert.NotEqual(Version1Document, content);
        SetRawSettings(content);

        AccountSettingsReadResult result = await _store.ReadAsync(Account, TestContext.Current.CancellationToken);

        Assert.Equal(AccountSettingsStatus.Unreadable, result.Status);
        Assert.Equal(content, RawSettings());
        Assert.Equal([Password, RefreshToken], (await _store.ListSecretsAsync(Account, TestContext.Current.CancellationToken)).OrderBy(id => id.Value, StringComparer.Ordinal));
    }

    [Fact]
    public async Task Rewriting_after_reconfiguration_replaces_the_unreadable_content()
    {
        SetRawSettings("""{ "version": 1, "incoming": """);

        Assert.True(await _store.WriteAsync(Account, Sample(), TestContext.Current.CancellationToken));

        Assert.Equal(Sample(), (await _store.ReadAsync(Account, TestContext.Current.CancellationToken)).Settings);
    }

    [Fact]
    public async Task Secrets_referenced_by_the_settings_are_listed_once_each()
    {
        await _store.WriteAsync(Account, Sample(), TestContext.Current.CancellationToken);
        Assert.Equal(
            [Password, ClientSecret, RefreshToken],
            (await _store.ListSecretsAsync(Account, TestContext.Current.CancellationToken)).OrderBy(id => id.Value, StringComparer.Ordinal));

        var shared = new AccountConnectionSettings(Sample().Incoming, Sample().Incoming);
        await _store.WriteAsync(Account, shared, TestContext.Current.CancellationToken);
        Assert.Equal([Password], await _store.ListSecretsAsync(Account, TestContext.Current.CancellationToken));

        Assert.Empty(await _store.ListSecretsAsync(new AccountId(42), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("""{ "version": 1, "incoming": { "secret": "0123456789abcdef0123456789abcdef" """)]
    [InlineData("""{ "version": 9, "servers": [ { "secret": "0123456789abcdef0123456789abcdef" } ] }""")]
    public async Task Secrets_are_still_found_in_settings_this_version_cannot_read_so_removing_the_account_leaves_none_behind(string content)
    {
        SetRawSettings(content);

        Assert.Equal([Password], await _store.ListSecretsAsync(Account, TestContext.Current.CancellationToken));
        Assert.Equal(content, RawSettings());
    }

    [Fact]
    public async Task Changing_how_mail_is_sent_raises_the_outgoing_version_but_a_new_secret_alone_does_not()
    {
        await _store.WriteAsync(Account, Sample(), TestContext.Current.CancellationToken);
        long initial = OutgoingVersion();

        // 只換了機密（重新輸入密碼或重新授權）：仍是同一組登入
        AccountConnectionSettings sample = Sample();
        var newSecret = new AccountConnectionSettings(
            sample.Incoming,
            new ServerSettings("SMTP.example.com", 587, ConnectionSecurity.StartTls, "USER@example.com", AuthenticationMethod.OAuth2, Password),
            sample.OAuthClient);
        await _store.WriteAsync(Account, newSecret, TestContext.Current.CancellationToken);
        long afterSecret = OutgoingVersion();

        // 換了寄信伺服器
        var newServer = new AccountConnectionSettings(
            sample.Incoming,
            new ServerSettings("smtp2.example.com", 587, ConnectionSecurity.StartTls, "user@example.com", AuthenticationMethod.OAuth2, RefreshToken),
            sample.OAuthClient);
        await _store.WriteAsync(Account, newServer, TestContext.Current.CancellationToken);
        long afterServer = OutgoingVersion();

        // 只改收信的設定不影響寄送
        var newIncoming = new AccountConnectionSettings(
            new ServerSettings("imap2.example.com", 993, ConnectionSecurity.SslOnConnect, "user@example.com", AuthenticationMethod.Password, Password, Fingerprint),
            newServer.Outgoing,
            sample.OAuthClient);
        await _store.WriteAsync(Account, newIncoming, TestContext.Current.CancellationToken);

        Assert.Equal(initial, afterSecret);
        Assert.Equal(initial + 1, afterServer);
        Assert.Equal(afterServer, OutgoingVersion());
    }

    [Fact]
    public async Task Writing_over_unreadable_settings_raises_the_outgoing_version()
    {
        SetRawSettings("{not json");
        long before = OutgoingVersion();

        await _store.WriteAsync(Account, Sample(), TestContext.Current.CancellationToken);

        Assert.Equal(before + 1, OutgoingVersion());
    }

    private long OutgoingVersion()
    {
        using Microsoft.Data.Sqlite.SqliteCommand command = _storage.Connection.CreateCommand();
        command.CommandText = "SELECT outgoing_version FROM account WHERE id = $id";
        command.Parameters.AddWithValue("$id", Account.Value);
        return (long)command.ExecuteScalar()!;
    }

    private static AccountConnectionSettings Sample() => new(
        new ServerSettings("imap.example.com", 993, ConnectionSecurity.SslOnConnect, "user@example.com", AuthenticationMethod.Password, Password, Fingerprint),
        new ServerSettings("smtp.example.com", 587, ConnectionSecurity.StartTls, "user@example.com", AuthenticationMethod.OAuth2, RefreshToken),
        new OAuthClientRegistration(OAuthProvider.Google, "desktop-client.example", ClientSecret, null));

    /// <summary>以合法的內容為基礎，改掉其中一段。</summary>
    private static string Replace(string original, string replacement)
    {
        Assert.Contains(original, ValidDocument, StringComparison.Ordinal);
        return ValidDocument.Replace(original, replacement, StringComparison.Ordinal);
    }

    private string RawSettings() => TestAccounts.ReadSettings(_storage.Connection, Account.Value);

    private void SetRawSettings(string content) => TestAccounts.WriteSettings(_storage.Connection, Account.Value, content);
}
