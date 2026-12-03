using System.Runtime.Versioning;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Accounts;
using MailDesk.Infrastructure.OAuth;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Secrets;
using MailDesk.Infrastructure.Tests.OAuth;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Accounts;

/// <summary>
/// 啟動後的機密清理：只刪除建立於本次啟動之前、而且沒有任何來源參照的機密檔案；任何來源讀取失敗時不刪除任何機密。
/// 以真正的 DPAPI 機密儲存在暫存的設定檔目錄中執行，檔案的建立時間以檔案系統設定。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SecretCleanupTests : IDisposable
{
    private static readonly DateTimeOffset StartedAt = DateTimeOffset.UtcNow;

    private readonly ProfileLayout _profile = ProfileLayout.Resolve(Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N")));
    private readonly DpapiSecretStore _secrets;
    private readonly MailFixture _mail = new();

    public SecretCleanupTests()
    {
        _profile.EnsureCreated();
        _secrets = new DpapiSecretStore(_profile, NullLogger<DpapiSecretStore>.Instance);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _mail.Dispose();
        Directory.Delete(_profile.Root, recursive: true);
    }

    [Fact]
    public async Task Only_unreferenced_secrets_created_before_this_start_are_deleted()
    {
        SecretId referencedByAccount = Old(_secrets.Create("password"));
        SecretId referencedByUnreadableSettings = Old(_secrets.Create("token"));
        SecretId referencedByRegistry = Old(_secrets.Create("client-secret"));
        SecretId orphan = Old(_secrets.Create("orphan"));
        SecretId createdThisRun = _secrets.Create("new");
        string foreign = Path.Combine(_profile.SecretsDirectory, "notes.bin");
        await File.WriteAllTextAsync(foreign, "not a secret", Token);
        File.SetCreationTimeUtc(foreign, StartedAt.UtcDateTime.AddDays(-1));

        await WriteAccountAsync("user@example.com", referencedByAccount);
        AccountId unreadable = await _mail.AddAccountAsync("other@example.com");
        TestAccounts.WriteSettings(_mail.Connection, unreadable.Value, $$$"""{"version":99,"incoming":{"secret":"{{{referencedByUnreadableSettings.Value}}}"}}""");

        SecretCleanupResult result = await Cleanup(new FixedSource(referencedByRegistry)).RunAsync(StartedAt, Token);

        Assert.Equal(new SecretCleanupResult(Completed: true, DeletedSecrets: 1, FailedDeletions: 0), result);
        Assert.IsType<SecretMissing>(_secrets.Read(orphan));
        Assert.IsType<SecretFound>(_secrets.Read(referencedByAccount));
        Assert.IsType<SecretFound>(_secrets.Read(referencedByUnreadableSettings));
        Assert.IsType<SecretFound>(_secrets.Read(referencedByRegistry));
        Assert.IsType<SecretFound>(_secrets.Read(createdThisRun));
        Assert.True(File.Exists(foreign));
    }

    [Fact]
    public async Task A_source_that_cannot_be_read_stops_the_cleanup_without_deleting_anything()
    {
        SecretId orphan = Old(_secrets.Create("orphan"));

        SecretCleanupResult result = await Cleanup(new FailingSource()).RunAsync(StartedAt, Token);

        Assert.False(result.Completed);
        Assert.Equal(0, result.DeletedSecrets);
        Assert.IsType<SecretFound>(_secrets.Read(orphan));
    }

    [Fact]
    public async Task A_leftover_temporary_file_of_an_interrupted_write_is_cleaned_like_its_secret()
    {
        SecretId interrupted = SecretId.New();
        string temporary = Path.Combine(_profile.SecretsDirectory, interrupted.Value + ".tmp");
        Directory.CreateDirectory(_profile.SecretsDirectory);
        await File.WriteAllBytesAsync(temporary, [1, 2, 3], Token);
        File.SetCreationTimeUtc(temporary, StartedAt.UtcDateTime.AddDays(-1));

        SecretCleanupResult result = await Cleanup().RunAsync(StartedAt, Token);

        Assert.Equal(1, result.DeletedSecrets);
        Assert.False(File.Exists(temporary));
    }

    [Fact]
    public async Task Without_a_secrets_directory_there_is_nothing_to_clean()
    {
        SecretCleanupResult result = await Cleanup(new FailingSource()).RunAsync(StartedAt, Token);

        Assert.Equal(new SecretCleanupResult(Completed: true, DeletedSecrets: 0, FailedDeletions: 0), result);
    }

    [Fact]
    public async Task The_hosted_service_cleans_once_in_the_background_after_the_host_starts()
    {
        SecretId orphan = Old(_secrets.Create("orphan"));
        using var service = new SecretCleanupService(Cleanup(), StartedAt, NullLogger<SecretCleanupService>.Instance);

        await service.StartAsync(Token);
        await service.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(30), Token);
        await service.StopAsync(Token);

        Assert.IsType<SecretMissing>(_secrets.Read(orphan));
    }

    [Fact]
    public void A_cleanup_without_any_reference_source_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new SecretCleanup(_profile, _secrets, [], NullLogger<SecretCleanup>.Instance));
    }

    [Fact]
    public async Task The_registered_oauth_client_secret_is_a_reference()
    {
        await using var oauth = new OAuthHarness();
        var registry = new OAuthClientRegistry(_mail.Storage, _mail.Storage, oauth.Secrets, oauth.Time, oauth.Log.For<OAuthClientRegistry>());
        OAuthClientRegistration registered = (await registry.ImportMicrosoftAsync(OAuthHarness.MicrosoftClientId, null, Token)).Registration!;
        Assert.Null(registered.ClientSecret);
        Assert.Empty(await new OAuthClientSecretSource(registry).ListReferencedSecretsAsync(Token));

        string file = $$$"""{"installed":{"client_id":"{{{OAuthHarness.GoogleClientId}}}","client_secret":"fictional"}}""";
        OAuthClientRegistration google = (await registry.ImportGoogleAsync(file, Token)).Registration!;

        Assert.Equal([google.ClientSecret!.Value], await new OAuthClientSecretSource(registry).ListReferencedSecretsAsync(Token));
    }

    private SecretCleanup Cleanup(params ISecretReferenceSource[] extra) =>
        new(_profile, _secrets, [new AccountSettingsSecretSource(_mail.Storage), .. extra], NullLogger<SecretCleanup>.Instance);

    /// <summary>把機密檔案的建立時間改到本次啟動之前一天。</summary>
    private SecretId Old(SecretId id)
    {
        File.SetCreationTimeUtc(Path.Combine(_profile.SecretsDirectory, id.Value + ".bin"), StartedAt.UtcDateTime.AddDays(-1));
        return id;
    }

    private async Task WriteAccountAsync(string address, SecretId secret)
    {
        AccountId account = await _mail.AddAccountAsync(address);
        var store = new AccountSettingsStore(_mail.Storage, _mail.Storage, NullLogger<AccountSettingsStore>.Instance);
        await store.WriteAsync(
            account,
            new AccountConnectionSettings(
                new ServerSettings("imap.example.com", 993, ConnectionSecurity.SslOnConnect, address, AuthenticationMethod.Password, secret),
                new ServerSettings("smtp.example.com", 465, ConnectionSecurity.SslOnConnect, address, AuthenticationMethod.Password, secret)),
            Token);
    }

    private sealed class FixedSource(params SecretId[] secrets) : ISecretReferenceSource
    {
        public Task<IReadOnlySet<SecretId>> ListReferencedSecretsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlySet<SecretId>>(secrets.ToHashSet());
    }

    private sealed class FailingSource : ISecretReferenceSource
    {
        public Task<IReadOnlySet<SecretId>> ListReferencedSecretsAsync(CancellationToken cancellationToken = default) =>
            Task.FromException<IReadOnlySet<SecretId>>(new IOException("The registry could not be read."));
    }
}
