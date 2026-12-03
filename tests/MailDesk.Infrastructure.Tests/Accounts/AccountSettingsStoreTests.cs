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
        """{"version":1,"incoming":{"host":"imap.example.com","port":993,"security":"SslOnConnect","userName":"user@example.com","authentication":"Password","secret":"0123456789abcdef0123456789abcdef"},"outgoing":{"host":"smtp.example.com","port":587,"security":"StartTls","userName":"user@example.com","authentication":"OAuth2","secret":"fedcba9876543210fedcba9876543210"}}""";

    private static readonly AccountId Account = new(1);
    private static readonly SecretId Password = SecretId.Parse("0123456789abcdef0123456789abcdef");
    private static readonly SecretId RefreshToken = SecretId.Parse("fedcba9876543210fedcba9876543210");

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

        Assert.Equal(1, (int)root["version"]!);
        Assert.Equal("imap.example.com", (string)root["incoming"]!["host"]!);
        Assert.Equal(993, (int)root["incoming"]!["port"]!);
        Assert.Equal("SslOnConnect", (string)root["incoming"]!["security"]!);
        Assert.Equal("Password", (string)root["incoming"]!["authentication"]!);
        Assert.Equal("user@example.com", (string)root["incoming"]!["userName"]!);
        Assert.Equal(Password.Value, (string)root["incoming"]!["secret"]!);
        Assert.Equal("StartTls", (string)root["outgoing"]!["security"]!);
        Assert.Equal("OAuth2", (string)root["outgoing"]!["authentication"]!);
        Assert.Equal(RefreshToken.Value, (string)root["outgoing"]!["secret"]!);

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
        string content = """{ "version": 2, "servers": [ { "secret": "fedcba9876543210fedcba9876543210" } ] }""";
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
        SetRawSettings(Replace("\"SslOnConnect\"", "\"sslonconnect\"").Replace("\"OAuth2\"", "\"oauth2\"", StringComparison.Ordinal));

        AccountSettingsReadResult result = await _store.ReadAsync(Account, TestContext.Current.CancellationToken);

        Assert.Equal(Sample(), result.Settings);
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
        Assert.Equal([Password, RefreshToken], (await _store.ListSecretsAsync(Account, TestContext.Current.CancellationToken)).OrderBy(id => id.Value, StringComparer.Ordinal));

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

    private static AccountConnectionSettings Sample() => new(
        new ServerSettings("imap.example.com", 993, ConnectionSecurity.SslOnConnect, "user@example.com", AuthenticationMethod.Password, Password),
        new ServerSettings("smtp.example.com", 587, ConnectionSecurity.StartTls, "user@example.com", AuthenticationMethod.OAuth2, RefreshToken));

    /// <summary>以合法的內容為基礎，改掉其中一段。</summary>
    private static string Replace(string original, string replacement)
    {
        Assert.Contains(original, ValidDocument, StringComparison.Ordinal);
        return ValidDocument.Replace(original, replacement, StringComparison.Ordinal);
    }

    private string RawSettings() => TestAccounts.ReadSettings(_storage.Connection, Account.Value);

    private void SetRawSettings(string content) => TestAccounts.WriteSettings(_storage.Connection, Account.Value, content);
}
