using System.Runtime.Versioning;
using System.Text;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Accounts;
using MailDesk.Infrastructure.Logging;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Secrets;
using MailDesk.Infrastructure.Settings;
using MailDesk.Infrastructure.Tests.Accounts;
using MailDesk.Infrastructure.Tests.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Serilog.Core;

namespace MailDesk.Infrastructure.Tests.Secrets;

/// <summary>
/// 機密只存在 <c>secrets</c> 目錄：以實際的設定檔、檔案日誌與資料庫走過一次帳號設定的流程後，
/// 這三個地方都找不到機密的明文，機密檔案本身也只有密文。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class SecretContainmentTests : IDisposable
{
    private static readonly AccountId Account = new(1);

    private readonly ProfileLayout _profile = ProfileLayout.Resolve(
        Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N")));

    // 每次執行不同，不可能碰巧出現在其他地方
    private readonly string _password = "Pw-" + Guid.NewGuid().ToString("N");
    private readonly string _refreshToken = "1//rt-" + Guid.NewGuid().ToString("N");
    private readonly string _rotatedToken = "1//rt-" + Guid.NewGuid().ToString("N");

    public SecretContainmentTests()
    {
        _profile.EnsureCreated();
    }

    public void Dispose()
    {
        Directory.Delete(_profile.Root, recursive: true);
    }

    [Fact]
    public async Task Account_setup_leaves_no_plaintext_secret_in_the_settings_file_the_log_or_the_database()
    {
        SecretId password;
        SecretId refreshToken;
        List<string> databaseTexts;
        using (Logger fileLogger = FileLogging.Create(_profile))
        using (var storage = new TestStorage())
        {
            var log = new SerilogBridgeLogger<SecretContainmentTests>(fileLogger);
            var secrets = new DpapiSecretStore(_profile, new SerilogBridgeLogger<DpapiSecretStore>(fileLogger));
            var accounts = new AccountSettingsStore(storage, storage, new SerilogBridgeLogger<AccountSettingsStore>(fileLogger));
            JsonSettingsStore settingsFile = JsonSettingsStore.Open(_profile.SettingsFile, TimeProvider.System, new SerilogBridgeLogger<JsonSettingsStore>(fileLogger));
            TestAccounts.Insert(storage.Connection, Account.Value);

            // 建立機密、寫入帳號設定、權杖輪替、讀回並記錄各種結果
            password = secrets.Create(_password);
            refreshToken = secrets.Create(_refreshToken);
            var settings = new AccountConnectionSettings(
                new ServerSettings("imap.example.com", 993, ConnectionSecurity.SslOnConnect, "user@example.com", AuthenticationMethod.Password, password),
                new ServerSettings("smtp.example.com", 465, ConnectionSecurity.SslOnConnect, "user@example.com", AuthenticationMethod.OAuth2, refreshToken),
                new OAuthClientRegistration(OAuthProvider.Microsoft, "00000000-0000-0000-0000-000000000000", null, null));
            Assert.True(await accounts.WriteAsync(Account, settings, TestContext.Current.CancellationToken));
            secrets.Replace(refreshToken, _rotatedToken);

            AccountSettingsReadResult read = await accounts.ReadAsync(Account, TestContext.Current.CancellationToken);
            SecretReadResult passwordResult = secrets.Read(password);
            SecretReadResult tokenResult = secrets.Read(refreshToken);
            Assert.Equal(_password, Assert.IsType<SecretFound>(passwordResult).Value);
            Assert.Equal(_rotatedToken, Assert.IsType<SecretFound>(tokenResult).Value);
            AccountRead(log, Account.Value, read.Settings, read, passwordResult, tokenResult);

            // 設定檔：寫入含帳號設定的區段（介面可能保存最近一次的設定精靈內容）
            settingsFile.Write("accountSetup", read.Settings);
            settingsFile.Write("lastReadResult", Assert.IsType<SecretFound>(passwordResult));

            // 例外與警告的路徑也要經過日誌
            ArgumentException rejected = Assert.ThrowsAny<ArgumentException>(() => secrets.Replace(password, string.Empty));
            ReplaceFailed(log, password.LogPrefix, rejected);
            TestAccounts.WriteSettings(storage.Connection, Account.Value, "{ \"version\": 1, \"incoming\": ");
            Assert.True((await accounts.ReadAsync(Account, TestContext.Current.CancellationToken)).NeedsReconfiguration);
            Assert.True(await accounts.WriteAsync(Account, settings, TestContext.Current.CancellationToken));

            databaseTexts = AllDatabaseTexts(storage.Connection);
        }

        string settingsText = File.ReadAllText(_profile.SettingsFile);
        string logText = string.Concat(Directory.GetFiles(_profile.LogsDirectory).Select(File.ReadAllText));
        string[] secretFiles = Directory.GetFiles(_profile.SecretsDirectory);

        // 先確認掃描的對象確實有內容，否則「找不到」沒有意義
        Assert.Contains(password.Value, settingsText, StringComparison.Ordinal);
        Assert.Contains(databaseTexts, text => text.Contains(refreshToken.Value, StringComparison.Ordinal));
        Assert.Contains($"Secret {password.LogPrefix} created", logText, StringComparison.Ordinal);
        Assert.Contains("Unreadable", logText, StringComparison.Ordinal);
        Assert.Equal(2, secretFiles.Length);

        foreach (string plaintext in new[] { _password, _refreshToken, _rotatedToken })
        {
            Assert.DoesNotContain(plaintext, settingsText, StringComparison.Ordinal);
            Assert.DoesNotContain(plaintext, logText, StringComparison.Ordinal);
            Assert.DoesNotContain(databaseTexts, text => text.Contains(plaintext, StringComparison.Ordinal));
            foreach (string file in secretFiles)
            {
                byte[] content = File.ReadAllBytes(file);
                Assert.False(Contains(content, Encoding.UTF8.GetBytes(plaintext)), $"{Path.GetFileName(file)} contains the UTF-8 plaintext");
                Assert.False(Contains(content, Encoding.Unicode.GetBytes(plaintext)), $"{Path.GetFileName(file)} contains the UTF-16 plaintext");
            }
        }
    }

    /// <summary>資料庫中每個資料表、每一列的每個文字與二進位值（後者以 UTF-8 解讀）。</summary>
    private static List<string> AllDatabaseTexts(SqliteConnection connection)
    {
        var tables = new List<string>();
        using (SqliteCommand list = connection.CreateCommand())
        {
            list.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table'";
            using SqliteDataReader reader = list.ExecuteReader();
            while (reader.Read())
            {
                tables.Add(reader.GetString(0));
            }
        }

        Assert.Contains("account", tables);
        var texts = new List<string>();
        foreach (string table in tables)
        {
            using SqliteCommand select = connection.CreateCommand();
#pragma warning disable CA2100 // 資料表名稱來自資料庫自己的目錄，不是外部輸入
            select.CommandText = $"SELECT * FROM [{table}]";
#pragma warning restore CA2100
            using SqliteDataReader reader = select.ExecuteReader();
            while (reader.Read())
            {
                for (int column = 0; column < reader.FieldCount; column++)
                {
                    switch (reader.GetValue(column))
                    {
                        case string text:
                            texts.Add(text);
                            break;
                        case byte[] bytes:
                            texts.Add(Encoding.UTF8.GetString(bytes));
                            break;
                    }
                }
            }
        }

        return texts;
    }

    private static bool Contains(byte[] haystack, byte[] needle) => haystack.AsSpan().IndexOf(needle) >= 0;

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId} settings {Settings}: {Result}; secrets {Password} and {Token}")]
    private static partial void AccountRead(ILogger logger, long accountId, AccountConnectionSettings? settings, AccountSettingsReadResult result, SecretReadResult password, SecretReadResult token);

    [LoggerMessage(Level = LogLevel.Error, Message = "Replacing secret {SecretPrefix} failed")]
    private static partial void ReplaceFailed(ILogger logger, string secretPrefix, Exception exception);
}
