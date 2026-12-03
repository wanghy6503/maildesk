using System.Runtime.Versioning;
using System.Security.Cryptography;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Accounts;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Secrets;
using MailDesk.Infrastructure.Tests.Accounts;
using MailDesk.Infrastructure.Tests.Storage;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Tests.Secrets;

[SupportedOSPlatform("windows")]
public sealed class SecretStoreTests : IDisposable
{
    private readonly ProfileLayout _profile = ProfileLayout.Resolve(
        Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N")));

    private readonly RecordingLogger<DpapiSecretStore> _logger = new();
    private readonly DpapiSecretStore _store;

    public SecretStoreTests()
    {
        _profile.EnsureCreated();
        _store = new DpapiSecretStore(_profile, _logger);
    }

    public void Dispose()
    {
        Directory.Delete(_profile.Root, recursive: true);
    }

    [Fact]
    public void Created_secret_reads_back_the_same_value()
    {
        SecretId id = _store.Create("p@ss wörd 密碼 🔑");

        Assert.Equal("p@ss wörd 密碼 🔑", Assert.IsType<SecretFound>(_store.Read(id)).Value);
    }

    [Fact]
    public void Each_secret_is_one_file_named_by_its_identifier_in_a_secrets_directory_created_on_first_use()
    {
        Assert.False(Directory.Exists(_profile.SecretsDirectory));

        SecretId first = _store.Create("one");
        SecretId second = _store.Create("two");

        Assert.NotEqual(first, second);
        Assert.Equal(
            new[] { first.Value + ".bin", second.Value + ".bin" }.Order(StringComparer.Ordinal),
            Directory.GetFiles(_profile.SecretsDirectory).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray()!);
    }

    [Fact]
    public void Secret_renamed_to_another_identifier_cannot_be_decrypted()
    {
        SecretId original = _store.Create("refresh-token-value");
        SecretId other = SecretId.New();
        File.Move(PathOf(original), PathOf(other));

        Assert.IsType<SecretUndecryptable>(_store.Read(other));
        Assert.IsType<SecretMissing>(_store.Read(original));

        // 熵值包含識別碼：不帶熵值也解不開，所以不是只靠檔名比對
        Assert.ThrowsAny<CryptographicException>(() => ProtectedData.Unprotect(File.ReadAllBytes(PathOf(other)), null, DataProtectionScope.CurrentUser));
    }

    [Theory]
    [InlineData("flip")]
    [InlineData("truncate")]
    [InlineData("empty")]
    [InlineData("plaintext")]
    public void Damaged_secret_reads_as_undecryptable_and_its_file_is_left_byte_for_byte_unchanged(string damage)
    {
        SecretId id = _store.Create("value");
        byte[] content = File.ReadAllBytes(PathOf(id));
        byte[] damaged = damage switch
        {
            "flip" => [.. content[..^1], (byte)(content[^1] ^ 0xFF)],
            "truncate" => content[..(content.Length / 2)],
            "empty" => [],
            _ => "value"u8.ToArray(),
        };
        File.WriteAllBytes(PathOf(id), damaged);

        Assert.IsType<SecretUndecryptable>(_store.Read(id));
        Assert.IsType<SecretUndecryptable>(_store.Read(id));
        Assert.Equal(damaged, File.ReadAllBytes(PathOf(id)));
    }

    [Fact]
    public void Secret_that_was_never_created_reads_as_missing_with_or_without_the_secrets_directory()
    {
        Assert.IsType<SecretMissing>(_store.Read(SecretId.New()));

        _store.Create("something else");
        Assert.IsType<SecretMissing>(_store.Read(SecretId.New()));
    }

    [Fact]
    public void Replace_overwrites_the_value_and_delete_removes_the_secret()
    {
        SecretId id = _store.Create("old");

        _store.Replace(id, "new");
        Assert.Equal("new", Assert.IsType<SecretFound>(_store.Read(id)).Value);

        _store.Delete(id);
        Assert.IsType<SecretMissing>(_store.Read(id));
        Assert.Empty(Directory.GetFiles(_profile.SecretsDirectory));

        // 刪除不存在的機密不做任何事，移除帳號的流程因此可以整組重試
        _store.Delete(id);
        new DpapiSecretStore(ProfileLayout.Resolve(Path.Combine(_profile.Root, "never-created")), _logger).Delete(id);
    }

    [Fact]
    public void Explicit_replace_is_the_only_write_that_overwrites_an_undecryptable_secret()
    {
        SecretId id = _store.Create("old");
        File.WriteAllBytes(PathOf(id), [1, 2, 3]);
        Assert.IsType<SecretUndecryptable>(_store.Read(id));

        _store.Replace(id, "after signing in again");

        Assert.Equal("after signing in again", Assert.IsType<SecretFound>(_store.Read(id)).Value);
    }

    [Fact]
    public async Task Undecryptable_secret_is_not_changed_by_reads_creates_or_account_settings_writes()
    {
        SecretId id = _store.Create("value");
        File.WriteAllBytes(PathOf(id), [9, 8, 7, 6]);
        DateTime written = File.GetLastWriteTimeUtc(PathOf(id));

        using var storage = new TestStorage();
        TestAccounts.Insert(storage.Connection, 1);
        var accounts = new AccountSettingsStore(storage, storage, new RecordingLogger<AccountSettingsStore>());
        var settings = new AccountConnectionSettings(
            new ServerSettings("imap.example.com", 993, ConnectionSecurity.SslOnConnect, "user@example.com", AuthenticationMethod.Password, id),
            new ServerSettings("smtp.example.com", 587, ConnectionSecurity.StartTls, "user@example.com", AuthenticationMethod.Password, id));

        for (int round = 0; round < 3; round++)
        {
            Assert.IsType<SecretUndecryptable>(_store.Read(id));
            _store.Create("another secret");
            Assert.True(await accounts.WriteAsync(new AccountId(1), settings, TestContext.Current.CancellationToken));
            Assert.True((await accounts.ReadAsync(new AccountId(1), TestContext.Current.CancellationToken)).IsLoaded);
            Assert.Equal([id], await accounts.ListSecretsAsync(new AccountId(1), TestContext.Current.CancellationToken));
        }

        Assert.Equal([9, 8, 7, 6], File.ReadAllBytes(PathOf(id)));
        Assert.Equal(written, File.GetLastWriteTimeUtc(PathOf(id)));
        Assert.False(File.Exists(TemporaryPathOf(id)));
    }

    [Fact]
    public void Temporary_file_left_by_an_interrupted_write_does_not_affect_the_existing_value()
    {
        SecretId id = _store.Create("committed");

        // 寫入暫存檔途中程序被終止：暫存檔只有一部分，原本的機密檔案還沒被換掉
        File.WriteAllBytes(TemporaryPathOf(id), [1, 2, 3]);

        Assert.Equal("committed", Assert.IsType<SecretFound>(_store.Read(id)).Value);

        _store.Replace(id, "next");
        Assert.Equal("next", Assert.IsType<SecretFound>(_store.Read(id)).Value);
        Assert.False(File.Exists(TemporaryPathOf(id)));

        File.WriteAllBytes(TemporaryPathOf(id), [1, 2, 3]);
        _store.Delete(id);
        Assert.Empty(Directory.GetFiles(_profile.SecretsDirectory));
    }

    [Fact]
    public void Replace_that_cannot_swap_in_the_new_file_fails_and_leaves_the_existing_value_readable()
    {
        SecretId id = _store.Create("committed");

        using (new FileStream(PathOf(id), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Exception failure = Assert.ThrowsAny<Exception>(() => _store.Replace(id, "lost"));
            Assert.True(failure is IOException or UnauthorizedAccessException, failure.ToString());
        }

        Assert.Equal("committed", Assert.IsType<SecretFound>(_store.Read(id)).Value);
        Assert.False(File.Exists(TemporaryPathOf(id)));
        Assert.Contains(_logger.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("could not be written", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("lone surrogate")]
    public void Empty_or_invalid_text_is_rejected_without_touching_the_existing_secret(string kind)
    {
        // 不合法的 UTF-16 在測試資料序列化時會被換成替代字元，所以在這裡組出來
        string value = kind == "empty" ? string.Empty : "abc" + (char)0xD800;
        SecretId id = _store.Create("committed");
        byte[] content = File.ReadAllBytes(PathOf(id));

        Assert.ThrowsAny<ArgumentException>(() => _store.Replace(id, value));
        Assert.ThrowsAny<ArgumentException>(() => _store.Create(value));

        Assert.Equal(content, File.ReadAllBytes(PathOf(id)));
        Assert.Single(Directory.GetFiles(_profile.SecretsDirectory));
    }

    [Fact]
    public void Log_records_only_the_identifier_prefix_and_the_error_category()
    {
        SecretId id = _store.Create("hunter2-secret-value");
        _store.Replace(id, "hunter3-secret-value");
        File.WriteAllBytes(PathOf(id), [1]);
        _store.Read(id);
        _store.Delete(id);

        Assert.Equal(4, _logger.Entries.Count);
        Assert.All(_logger.Entries, entry =>
        {
            Assert.Contains(id.LogPrefix, entry.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(id.Value, entry.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("secret-value", entry.Message, StringComparison.Ordinal);
        });
        Assert.Contains(_logger.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("decryption-failed", StringComparison.Ordinal));
    }

    private string PathOf(SecretId id) => Path.Combine(_profile.SecretsDirectory, id.Value + ".bin");

    private string TemporaryPathOf(SecretId id) => Path.Combine(_profile.SecretsDirectory, id.Value + ".tmp");
}
