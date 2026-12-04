using System.Runtime.Versioning;
using System.Text;
using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Integration.Tests.MailKit;
using MailDesk.Integration.Tests.Mime;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Smtp;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Integration.Tests.Accounts;

/// <summary>
/// M19：兩個帳號都同步過之後移除帳號 A——A 的郵件、集合、檢查點、收件者歷史、全文索引、設定與機密都被刪除，
/// 只有 A 參照的內容檔案被刪除；B 的資料、設定、機密、內容檔案與 OAuth 用戶端登錄完全不變（以前後的完整內容比對）。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
[SupportedOSPlatform("windows")]
public sealed class AccountRemovalTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Removing_account_a_deletes_all_of_its_data_and_secrets_and_leaves_account_b_exactly_as_it_was()
    {
        await using AccountEnvironment environment = AccountEnvironment.Create();
        await using ScriptedSmtpServer smtp = ScriptedSmtpServer.Start();
        ImapTestAccount a = fixture.CreateAccount();
        ImapTestAccount b = fixture.CreateAccount();
        await a.SeedAsync("INBOX", TestMessageBuilder.CreateMany(4, firstSeed: 1), _cancellationToken);
        await b.SeedAsync("INBOX", TestMessageBuilder.CreateMany(3, firstSeed: 100), _cancellationToken);
        string clientFile = """{"installed":{"client_id":"fictional-desktop-client.example.com","client_secret":"fictional-client-secret"}}""";
        Assert.True((await environment.Clients.ImportGoogleAsync(clientFile, _cancellationToken)).Succeeded);

        AccountId accountA = await environment.AddAsync(
            AccountEnvironment.PasswordRequest(a, fixture.Server.Host, fixture.Server.Port, smtp.Host, smtp.Port), a.Password);
        AccountId accountB = await environment.AddAsync(
            AccountEnvironment.PasswordRequest(b, fixture.Server.Host, fixture.Server.Port, smtp.Host, smtp.Port), b.Password);
        await environment.WaitForSyncedAsync(accountA);
        await environment.WaitForSyncedAsync(accountB);

        // 內容檔案：一個只屬於 A，一個 A 與 B 都參照。由另一個實例寫入，代表上一次執行下載的內容：
        // 內容檔案區不在寫入它的那次執行中刪除檔案（參照可能還沒提交）
        var previousRun = new ContentStore(environment.Profile.ContentDirectory, NullLogger<ContentStore>.Instance);
        StoredContent onlyA = await previousRun.WriteAsync(Encoding.UTF8.GetBytes("content only account A refers to"), _cancellationToken);
        StoredContent shared = await previousRun.WriteAsync(Encoding.UTF8.GetBytes("content both accounts refer to"), _cancellationToken);
        List<long> messagesA = await environment.QueryAsync<long>("SELECT id FROM message WHERE account_id = @Id ORDER BY id", new { Id = accountA.Value });
        List<long> messagesB = await environment.QueryAsync<long>("SELECT id FROM message WHERE account_id = @Id ORDER BY id", new { Id = accountB.Value });
        Assert.Equal(4, messagesA.Count);
        Assert.Equal(3, messagesB.Count);
        await environment.Writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                environment.Store.WriteRawContent(transaction, new MessageId(messagesA[0]), onlyA.Hash.Value);
                environment.Store.WriteRawContent(transaction, new MessageId(messagesA[1]), shared.Hash.Value);
                environment.Store.WriteRawContent(transaction, new MessageId(messagesB[0]), shared.Hash.Value);
            },
            _cancellationToken);

        // 兩個帳號各有一個還沒送出的操作：移除 A 之後它的操作與目標一併消失，B 的完全不變
        var log = new OperationLog(TimeProvider.System);
        await environment.Writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction =>
            {
                MarkRead(transaction, log, accountA, messagesA[0]);
                MarkRead(transaction, log, accountB, messagesB[0]);
            },
            _cancellationToken);

        IReadOnlySet<SecretId> secretsA = await environment.Settings.ListSecretsAsync(accountA, _cancellationToken);
        IReadOnlySet<SecretId> secretsB = await environment.Settings.ListSecretsAsync(accountB, _cancellationToken);
        Assert.NotEmpty(secretsA);
        Assert.Empty(secretsA.Intersect(secretsB));
        Assert.NotEmpty(await DumpAsync(environment, "SELECT * FROM recipient WHERE account_id = @Id", accountA));
        Assert.NotEmpty(await DumpAsync(environment, "SELECT s.* FROM folder_sync s JOIN folder f ON f.id = s.folder_id WHERE f.account_id = @Id", accountA));
        Dictionary<string, List<string>> beforeB = await SnapshotAsync(environment, accountB);
        Dictionary<SecretId, string> secretValuesB = secretsB.ToDictionary(id => id, id => Assert.IsType<SecretFound>(environment.Secrets.Read(id)).Value);
        OAuthClientRegistration? clientBefore = await environment.Clients.GetAsync(OAuthProvider.Google, _cancellationToken);
        string[] contentBefore = ContentFiles(environment);
        string[] secretFilesBefore = SecretFiles(environment);

        AccountRemovalResult result = await environment.UseCases.RemoveAccountAsync(accountA);

        Assert.True(result.Removed);
        Assert.Null(result.Revocation);
        Assert.Null(environment.Supervisor.StatusOf(accountA));
        Assert.Equal(AccountSyncState.Synced, environment.Supervisor.StatusOf(accountB)?.State);

        // A 的一切都不在了
        Assert.All(await SnapshotAsync(environment, accountA), table => Assert.True(table.Value.Count == 0, $"{table.Key} still has rows of account A: {string.Join("; ", table.Value)}"));
        Assert.Empty(await environment.QueryAsync<long>("SELECT rowid FROM search_unigram WHERE rowid IN @Ids", new { Ids = messagesA }));
        Assert.All(secretsA, id => Assert.IsType<SecretMissing>(environment.Secrets.Read(id)));
        Assert.Equal(contentBefore.Except([ContentName(onlyA)]).Order(StringComparer.Ordinal), ContentFiles(environment));
        Assert.Equal(secretFilesBefore.Except(secretsA.Select(id => id.Value + ".bin")).Order(StringComparer.Ordinal), SecretFiles(environment));

        // B 完全不變
        Dictionary<string, List<string>> afterB = await SnapshotAsync(environment, accountB);
        Assert.Equal(beforeB.Keys, afterB.Keys);
        foreach ((string table, List<string> rows) in beforeB)
        {
            Assert.True(rows.SequenceEqual(afterB[table]), $"The rows of account B in {table} changed.");
        }

        Assert.All(secretValuesB, secret => Assert.Equal(secret.Value, Assert.IsType<SecretFound>(environment.Secrets.Read(secret.Key)).Value));
        Assert.Equal(clientBefore, await environment.Clients.GetAsync(OAuthProvider.Google, _cancellationToken));
        Assert.IsType<SecretFound>(environment.Secrets.Read(clientBefore!.ClientSecret!.Value));
        Assert.True(environment.Content.TryOpenRead(shared.Hash, out Stream? stream));
        await stream.DisposeAsync();

        // B 仍然與伺服器一致，同步照常
        DateTimeOffset requested = DateTimeOffset.UtcNow;
        environment.Supervisor.SyncNow(accountB);
        await environment.WaitForSyncedAsync(accountB, after: requested);
    }

    /// <summary>在日誌中加入一個把郵件的第一份副本設為已讀的操作。</summary>
    private static void MarkRead(IWriteTransaction transaction, OperationLog log, AccountId account, long message)
    {
        (long folderId, long epoch, long uid) = transaction.Connection.Query<(long, long, long)>(
            "SELECT folder_id, uid_validity, uid FROM placement WHERE message_id = @message ORDER BY id LIMIT 1",
            new { message },
            transaction.Transaction).Single();
        var folder = new FolderId(folderId);
        long batch = log.CreateBatch(transaction, "MarkRead", 1, OperationSource.User);
        log.Append(transaction, batch, new PlannedOperation(
            account,
            folder,
            new SetFlagIntent(MailFlagKind.Seen, true),
            [new OperationTarget(new MessageId(message), new ConfirmedCopy(folder, (uint)epoch, (uint)uid)) { Previous = false }]));
    }

    /// <summary>屬於一個帳號的所有資料列：每個資料表一份清單，每一列是它所有欄位的值。</summary>
    private static async Task<Dictionary<string, List<string>>> SnapshotAsync(AccountEnvironment environment, AccountId account)
    {
        const string Messages = "SELECT id FROM message WHERE account_id = @Id";
        var tables = new Dictionary<string, string>
        {
            ["account"] = "SELECT * FROM account WHERE id = @Id",
            ["folder"] = "SELECT * FROM folder WHERE account_id = @Id ORDER BY id",
            ["folder_sync"] = "SELECT s.* FROM folder_sync s JOIN folder f ON f.id = s.folder_id WHERE f.account_id = @Id ORDER BY s.folder_id",
            ["thread"] = "SELECT * FROM thread WHERE account_id = @Id ORDER BY id",
            ["thread_reference"] = "SELECT * FROM thread_reference WHERE account_id = @Id ORDER BY header_message_id",
            ["thread_folder"] = "SELECT * FROM thread_folder WHERE thread_id IN (SELECT id FROM thread WHERE account_id = @Id) ORDER BY thread_id, folder_id",
            ["message"] = "SELECT * FROM message WHERE account_id = @Id ORDER BY id",
            ["placement"] = $"SELECT * FROM placement WHERE message_id IN ({Messages}) ORDER BY message_id, folder_id, uid",
            ["message_label"] = $"SELECT * FROM message_label WHERE message_id IN ({Messages}) ORDER BY message_id, label_id",
            ["message_part"] = $"SELECT * FROM message_part WHERE message_id IN ({Messages}) ORDER BY message_id, section",
            ["search_unigram"] = $"SELECT rowid, * FROM search_unigram WHERE rowid IN ({Messages}) ORDER BY rowid",
            ["recipient"] = "SELECT * FROM recipient WHERE account_id = @Id ORDER BY address",
            ["operation"] = "SELECT * FROM operation WHERE account_id = @Id ORDER BY id",
            ["operation_target"] =
                "SELECT t.* FROM operation_target t JOIN operation o ON o.id = t.operation_id WHERE o.account_id = @Id ORDER BY t.id",

            // 批次可以跨帳號，所以只看這個帳號還有操作的批次：帳號的操作都刪除之後它們就不再屬於這個帳號
            ["operation_batch"] =
                "SELECT b.* FROM operation_batch b WHERE EXISTS (SELECT 1 FROM operation o WHERE o.batch_id = b.id AND o.account_id = @Id) ORDER BY b.id",
        };
        var snapshot = new Dictionary<string, List<string>>();
        foreach ((string table, string sql) in tables)
        {
            snapshot[table] = await DumpAsync(environment, sql, account);
        }

        return snapshot;
    }

    private static Task<List<string>> DumpAsync(AccountEnvironment environment, string sql, AccountId account) =>
        environment.Reader.ReadAsync(
            (connection, transaction) => connection.Query(sql, new { Id = account.Value }, transaction)
                .Select(row => string.Join("|", ((IDictionary<string, object?>)row).Select(column => $"{column.Key}={Format(column.Value)}")))
                .ToList(),
            TestContext.Current.CancellationToken);

    private static string? Format(object? value) =>
        value is byte[] bytes ? Convert.ToHexString(bytes) : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);

    private static string ContentName(StoredContent content) => content.Hash.Value;

    private static string[] ContentFiles(AccountEnvironment environment) =>
        [.. Directory.EnumerateFiles(environment.Profile.ContentDirectory, "*", SearchOption.AllDirectories)
            .Select(Path.GetFileName)
            .Where(name => ContentHash.TryParse(name, out _))
            .Select(name => name!)
            .Order(StringComparer.Ordinal)];

    private static string[] SecretFiles(AccountEnvironment environment) =>
        [.. Directory.EnumerateFiles(environment.Profile.SecretsDirectory).Select(path => Path.GetFileName(path)!).Order(StringComparer.Ordinal)];
}
