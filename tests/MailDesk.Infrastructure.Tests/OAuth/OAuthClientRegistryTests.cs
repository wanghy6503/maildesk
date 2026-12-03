using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.OAuth;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Tests.Storage;
using MailDesk.Infrastructure.Tests.Storage.Core;

namespace MailDesk.Infrastructure.Tests.OAuth;

public sealed class OAuthClientRegistryTests : IDisposable
{
    private const string GoogleClientId = "123456789012-fictional.apps.example.com";
    private const string GoogleSecret = "fictional-google-client-secret-value";
    private const string SecondSecret = "second-fictional-secret";

    private readonly TestStorage _storage = new();
    private readonly InMemorySecretStore _secrets = new();
    private readonly TestLog _log = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero));
    private readonly OAuthClientRegistry _registry;

    public OAuthClientRegistryTests()
    {
        _registry = new OAuthClientRegistry(_storage, _storage, _secrets, _time, _log.For<OAuthClientRegistry>());
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _storage.Dispose();

        // 用戶端密鑰不得出現在日誌中
        Assert.DoesNotContain(_log.Entries, entry => entry.Message.Contains(GoogleSecret, StringComparison.Ordinal) || entry.Message.Contains(SecondSecret, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Google_client_file_contributes_only_its_identifier_and_secret()
    {
        // 檔案中的網址指向別處：端點一律來自供應者描述，這些網址被忽略
        string file = GoogleFile(GoogleClientId, GoogleSecret, tokenUri: "https://token.example.net/steal");

        OAuthClientImportResult result = await _registry.ImportGoogleAsync(file, Cancellation);

        Assert.True(result.Succeeded);
        OAuthClientRegistration registration = result.Registration!;
        Assert.Equal(OAuthProvider.Google, registration.Provider);
        Assert.Equal(GoogleClientId, registration.ClientId);
        Assert.Null(registration.Tenant);
        Assert.Equal(GoogleSecret, _secrets.ValueOf(registration.ClientSecret!.Value));
        Assert.Equal(registration, await _registry.GetAsync(OAuthProvider.Google, Cancellation));
        (string clientId, string clientSecret, long importedAt) = _storage.Connection.QuerySingle<(string, string, long)>(
            "SELECT client_id, client_secret, imported_at FROM oauth_client WHERE provider = 'google'");
        Assert.Equal(GoogleClientId, clientId);
        Assert.Equal(registration.ClientSecret.Value.Value, clientSecret);
        Assert.Equal(_time.GetUtcNow().ToUnixTimeMilliseconds(), importedAt);
        Assert.DoesNotContain(GoogleSecret, _storage.Connection.QuerySingle<string>("SELECT group_concat(client_id || coalesce(client_secret, '')) FROM oauth_client"), StringComparison.Ordinal);
        Assert.Equal("https://oauth2.googleapis.com/token", OAuthProviderDescriptor.Google.TokenEndpointFor(registration).AbsoluteUri);
    }

    public static TheoryData<string, OAuthClientImportProblem> UnusableGoogleFiles => new()
    {
        { "not json at all", OAuthClientImportProblem.NotClientFile },
        { "[1, 2]", OAuthClientImportProblem.NotClientFile },
        { "{}", OAuthClientImportProblem.NotClientFile },
        { """{"installed": "text"}""", OAuthClientImportProblem.NotClientFile },
        { """{"web": {"client_id": "web-client.apps.example.com", "client_secret": "web-secret"}}""", OAuthClientImportProblem.NotDesktopClient },
        { """{"installed": {"client_secret": "only-a-secret"}}""", OAuthClientImportProblem.MissingClientId },
        { """{"installed": {"client_id": "  ", "client_secret": "only-a-secret"}}""", OAuthClientImportProblem.MissingClientId },
        { """{"installed": {"client_id": 42, "client_secret": "only-a-secret"}}""", OAuthClientImportProblem.MissingClientId },
        { """{"installed": {"client_id": "client.apps.example.com"}}""", OAuthClientImportProblem.MissingClientSecret },
        { """{"installed": {"client_id": "client.apps.example.com", "client_secret": ""}}""", OAuthClientImportProblem.MissingClientSecret },
        { """{"installed": {"client_id": "two words", "client_secret": "secret"}}""", OAuthClientImportProblem.InvalidClientId },
    };

    [Theory]
    [MemberData(nameof(UnusableGoogleFiles))]
    public async Task Unusable_Google_file_is_rejected_and_changes_nothing(string content, OAuthClientImportProblem problem)
    {
        OAuthClientImportResult result = await _registry.ImportGoogleAsync(content, Cancellation);

        Assert.False(result.Succeeded);
        Assert.Equal(problem, result.Problem);
        Assert.Empty(_secrets.Values);
        Assert.Null(await _registry.GetAsync(OAuthProvider.Google, Cancellation));
    }

    [Fact]
    public async Task Oversized_file_is_not_a_client_file()
    {
        OAuthClientImportResult result = await _registry.ImportGoogleAsync(GoogleFile(GoogleClientId, GoogleSecret) + new string(' ', 70 * 1024), Cancellation);

        Assert.Equal(OAuthClientImportProblem.NotClientFile, result.Problem);
    }

    [Fact]
    public async Task Reimport_replaces_the_registration_and_deletes_the_old_secret_after_the_new_one_is_referenced()
    {
        OAuthClientRegistration first = (await _registry.ImportGoogleAsync(GoogleFile(GoogleClientId, GoogleSecret), Cancellation)).Registration!;

        OAuthClientRegistration second = (await _registry.ImportGoogleAsync(GoogleFile("second-client.apps.example.com", SecondSecret), Cancellation)).Registration!;

        Assert.Equal(second, await _registry.GetAsync(OAuthProvider.Google, Cancellation));
        Assert.Null(_secrets.ValueOf(first.ClientSecret!.Value));
        Assert.Equal(SecondSecret, _secrets.ValueOf(second.ClientSecret!.Value));
        Assert.Equal(
            ["create:" + first.ClientSecret.Value.LogPrefix, "create:" + second.ClientSecret.Value.LogPrefix, "delete:" + first.ClientSecret.Value.LogPrefix],
            _secrets.Operations);
        Assert.Equal(1, _storage.Connection.QuerySingle<int>("SELECT count(*) FROM oauth_client"));
    }

    [Fact]
    public async Task Failed_replacement_deletes_the_new_secret_and_keeps_the_old_registration()
    {
        OAuthClientRegistration first = (await _registry.ImportGoogleAsync(GoogleFile(GoogleClientId, GoogleSecret), Cancellation)).Registration!;
        var failing = new OAuthClientRegistry(new FailingWriter(), _storage, _secrets, _time, _log.For<OAuthClientRegistry>());

        await Assert.ThrowsAsync<IOException>(() => failing.ImportGoogleAsync(GoogleFile("second-client.apps.example.com", SecondSecret), Cancellation));

        Assert.Equal(first, await _registry.GetAsync(OAuthProvider.Google, Cancellation));
        Assert.Equal(GoogleSecret, _secrets.ValueOf(first.ClientSecret!.Value));
        Assert.Equal([first.ClientSecret.Value], _secrets.Values.Keys);
    }

    [Fact]
    public async Task Cancelled_import_changes_nothing()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _registry.ImportGoogleAsync(GoogleFile(GoogleClientId, GoogleSecret), cancelled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _registry.ImportMicrosoftAsync("00000000-0000-4000-8000-000000000001", null, cancelled.Token));

        Assert.Empty(_secrets.Values);
        Assert.Equal(0, _storage.Connection.QuerySingle<int>("SELECT count(*) FROM oauth_client"));
    }

    [Fact]
    public async Task Old_secret_that_cannot_be_deleted_does_not_fail_the_import()
    {
        OAuthClientRegistration first = (await _registry.ImportGoogleAsync(GoogleFile(GoogleClientId, GoogleSecret), Cancellation)).Registration!;
        _secrets.FailDelete = true;

        OAuthClientImportResult second = await _registry.ImportGoogleAsync(GoogleFile("second-client.apps.example.com", SecondSecret), Cancellation);

        Assert.True(second.Succeeded);
        Assert.Equal(second.Registration, await _registry.GetAsync(OAuthProvider.Google, Cancellation));
        Assert.Contains(_log.Entries, entry => entry.Message.Contains(first.ClientSecret!.Value.LogPrefix, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Microsoft_import_normalizes_the_application_identifier_and_tenant()
    {
        OAuthClientImportResult withTenant = await _registry.ImportMicrosoftAsync("  0000000A-0000-4000-8000-00000000000B ", " example.com ", Cancellation);

        Assert.Equal(new OAuthClientRegistration(OAuthProvider.Microsoft, "0000000a-0000-4000-8000-00000000000b", null, "example.com"), withTenant.Registration);
        Assert.Empty(_secrets.Values);

        OAuthClientImportResult common = await _registry.ImportMicrosoftAsync("0000000a-0000-4000-8000-00000000000c", "   ", Cancellation);

        Assert.Null(common.Registration!.Tenant);
        Assert.Equal(common.Registration, await _registry.GetAsync(OAuthProvider.Microsoft, Cancellation));
        Assert.Equal("https://login.microsoftonline.com/common/oauth2/v2.0/token", OAuthProviderDescriptor.Microsoft.TokenEndpointFor(common.Registration).AbsoluteUri);
    }

    [Theory]
    [InlineData("", null, OAuthClientImportProblem.MissingClientId)]
    [InlineData("not-a-guid", null, OAuthClientImportProblem.InvalidClientId)]
    [InlineData("0000000a-0000-4000-8000-00000000000b", "example.com/../evil", OAuthClientImportProblem.InvalidTenant)]
    [InlineData("0000000a-0000-4000-8000-00000000000b", "tenant with spaces", OAuthClientImportProblem.InvalidTenant)]
    public async Task Unusable_Microsoft_values_are_rejected_and_change_nothing(string clientId, string? tenant, OAuthClientImportProblem problem)
    {
        OAuthClientImportResult result = await _registry.ImportMicrosoftAsync(clientId, tenant, Cancellation);

        Assert.Equal(problem, result.Problem);
        Assert.Null(await _registry.GetAsync(OAuthProvider.Microsoft, Cancellation));
    }

    [Fact]
    public async Task Providers_have_one_registration_each()
    {
        await _registry.ImportGoogleAsync(GoogleFile(GoogleClientId, GoogleSecret), Cancellation);
        await _registry.ImportMicrosoftAsync("0000000a-0000-4000-8000-00000000000b", null, Cancellation);
        await _registry.ImportMicrosoftAsync("0000000a-0000-4000-8000-00000000000c", null, Cancellation);

        Assert.Equal(GoogleClientId, (await _registry.GetAsync(OAuthProvider.Google, Cancellation))!.ClientId);
        Assert.Equal("0000000a-0000-4000-8000-00000000000c", (await _registry.GetAsync(OAuthProvider.Microsoft, Cancellation))!.ClientId);
        Assert.Equal(2, _storage.Connection.QuerySingle<int>("SELECT count(*) FROM oauth_client"));
    }

    [Fact]
    public async Task Copy_for_an_account_creates_a_separate_secret_with_the_same_value()
    {
        OAuthClientRegistration registered = (await _registry.ImportGoogleAsync(GoogleFile(GoogleClientId, GoogleSecret), Cancellation)).Registration!;

        OAuthClientRegistration copy = (await _registry.CopyForAccountAsync(OAuthProvider.Google, Cancellation))!;

        Assert.Equal(GoogleClientId, copy.ClientId);
        Assert.NotEqual(registered.ClientSecret, copy.ClientSecret);
        Assert.Equal(GoogleSecret, _secrets.ValueOf(copy.ClientSecret!.Value));

        // 重新匯入另一個用戶端不影響帳號的那一份
        await _registry.ImportGoogleAsync(GoogleFile("second-client.apps.example.com", SecondSecret), Cancellation);
        Assert.Equal(GoogleSecret, _secrets.ValueOf(copy.ClientSecret.Value));
    }

    [Fact]
    public async Task Copy_of_a_Microsoft_client_has_no_secret_and_copy_without_a_registration_is_null()
    {
        Assert.Null(await _registry.CopyForAccountAsync(OAuthProvider.Microsoft, Cancellation));
        await _registry.ImportMicrosoftAsync("0000000a-0000-4000-8000-00000000000b", "example.com", Cancellation);

        OAuthClientRegistration copy = (await _registry.CopyForAccountAsync(OAuthProvider.Microsoft, Cancellation))!;

        Assert.Equal(new OAuthClientRegistration(OAuthProvider.Microsoft, "0000000a-0000-4000-8000-00000000000b", null, "example.com"), copy);
        Assert.Empty(_secrets.Values);
    }

    [Theory]
    [InlineData(false, MailErrorReason.SecretMissing)]
    [InlineData(true, MailErrorReason.SecretUndecryptable)]
    public async Task Copy_fails_when_the_registered_secret_cannot_be_read_and_creates_nothing(bool undecryptable, MailErrorReason reason)
    {
        SecretId secret = (await _registry.ImportGoogleAsync(GoogleFile(GoogleClientId, GoogleSecret), Cancellation)).Registration!.ClientSecret!.Value;
        if (undecryptable)
        {
            _secrets.MakeUndecryptable(secret);
        }
        else
        {
            _secrets.Delete(secret);
        }

        int secretsBefore = _secrets.Values.Count;
        MailErrorException exception = await Assert.ThrowsAsync<MailErrorException>(() => _registry.CopyForAccountAsync(OAuthProvider.Google, Cancellation));

        Assert.Equal(reason, exception.Error.Reason);
        Assert.Equal(secretsBefore, _secrets.Values.Count);
    }

    [Fact]
    public async Task Referenced_secrets_are_every_registered_client_secret()
    {
        Assert.Empty(await _registry.ListSecretsAsync(Cancellation));
        OAuthClientRegistration google = (await _registry.ImportGoogleAsync(GoogleFile(GoogleClientId, GoogleSecret), Cancellation)).Registration!;
        await _registry.ImportMicrosoftAsync("0000000a-0000-4000-8000-00000000000b", null, Cancellation);

        // 帳號的那一份不屬於登錄，由帳號的連線設定參照
        await _registry.CopyForAccountAsync(OAuthProvider.Google, Cancellation);

        Assert.Equal([google.ClientSecret!.Value], await _registry.ListSecretsAsync(Cancellation));
    }

    private static string GoogleFile(string clientId, string clientSecret, string tokenUri = "https://oauth2.googleapis.com/token") =>
        $$"""
        {
          "installed": {
            "client_id": "{{clientId}}",
            "project_id": "fictional-project",
            "auth_uri": "https://auth.example.net/authorize",
            "token_uri": "{{tokenUri}}",
            "auth_provider_x509_cert_url": "https://certs.example.net/certs",
            "client_secret": "{{clientSecret}}",
            "redirect_uris": ["http://localhost"]
          }
        }
        """;

    /// <summary>每個寫入都以 I/O 錯誤失敗，模擬磁碟已滿。</summary>
    private sealed class FailingWriter : IStorageWriter
    {
        public Task<T> ExecuteAsync<T>(WritePriority priority, ChangeOrigin origin, Func<IWriteTransaction, T> work, CancellationToken cancellationToken = default) =>
            Task.FromException<T>(new IOException("The disk is full."));
    }
}
