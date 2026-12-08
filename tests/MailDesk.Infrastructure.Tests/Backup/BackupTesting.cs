using System.Globalization;
using System.IO.Compression;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Restore;
using MailDesk.Infrastructure.Backup;
using MailDesk.Infrastructure.Conversion;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Secrets;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Settings;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Signatures;
using MailDesk.SyntheticMail;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Backup;

/// <summary>
/// 暫存目錄中的一個完整的設定檔：合成的帳號與郵件（內文在內容檔案區，可回收）、編輯中的草稿與附件、待寄（待送出與排程中）與它們的快照、
/// 本機排程（延後寄送與稍後處理）、規則、範本與它的內嵌圖片、聯絡人、衍生內容（只被它參照的檔案）、AI 結果快取、設定檔，
/// 以及機密儲存中的一個已知的機密。另外有放目標資料夾與備份檔的空間。釋放時整個刪除。
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class BackupTestProfile : IDisposable
{
    public const string AppVersion = "9.9.9-test";

    private BackupTestProfile(string root, ProfileLayout profile)
    {
        Root = root;
        Profile = profile;
        Connections = new StorageConnectionFactory(profile.DatabaseFile);
        Reader = new StorageReader(Connections);
        Content = new ContentStore(profile.ContentDirectory, NullLogger<ContentStore>.Instance);
    }

    /// <summary>暫存的根目錄；設定檔在其中的 <c>profile</c>。</summary>
    public string Root { get; }

    public ProfileLayout Profile { get; }

    public StorageConnectionFactory Connections { get; }

    public StorageReader Reader { get; }

    public ContentStore Content { get; }

    /// <summary>產品登錄的所有內容參照來源（郵件的部分與原始內容、衍生內容、待寄的快照、草稿的附件、簽名與範本的圖片）。</summary>
    public IContentReferenceSource[] Sources { get; } =
    [
        new MessagePartContentSource(),
        new RawMessageContentSource(),
        new DerivedContentReferenceSource(),
        new SubmissionContentSource(),
        new DraftAttachmentContentSource(),
        new ComposeAssetContentSource(),
    ];

    /// <summary>機密儲存中的機密的明文：每次不同，不可能碰巧出現在其他地方。</summary>
    public string SecretValue { get; } = "Secret-" + Guid.NewGuid().ToString("N");

    public SecretId Secret { get; private set; }

    /// <summary>不可回收的內容：草稿的附件、待寄的快照與範本的圖片。</summary>
    public HashSet<string> UserContent { get; } = new(StringComparer.Ordinal);

    /// <summary>只被衍生內容參照的檔案：任何範圍都不包含。</summary>
    public string DerivedOnlyContent { get; private set; } = string.Empty;

    public long DraftId { get; private set; }

    public static async Task<BackupTestProfile> CreateAsync(int messages = 40)
    {
        string root = Path.Combine(Path.GetTempPath(), "maildesk-tests", "backup-" + Guid.NewGuid().ToString("N"));
        SyntheticMailResult generated = await SyntheticMailGenerator.GenerateAsync(
            new SyntheticMailOptions { ProfileDirectory = Path.Combine(root, "profile"), MessageCount = messages, AccountCount = 2, Seed = 11 },
            cancellationToken: TestContext.Current.CancellationToken);
        var profile = new BackupTestProfile(root, generated.Profile);
        await profile.PopulateAsync();
        return profile;
    }

    /// <summary>一個只有已移轉的空資料庫、沒有任何資料的設定檔（新電腦的情況），位置在 <paramref name="name"/>。</summary>
    public ProfileLayout CreateEmptyProfile(string name)
    {
        ProfileLayout empty = ProfileLayout.Resolve(PathIn(name));
        empty.EnsureCreated();
        new MigrationRunner(new StorageConnectionFactory(empty.DatabaseFile), empty.BackupsDirectory, StorageSchema.Migrations, TimeProvider.System, NullLogger<MigrationRunner>.Instance).Migrate();
        return empty;
    }

    public string PathIn(string name) => Path.Combine(Root, name);

    public BackupService Backup(int pagesPerStep = BackupService.DefaultSnapshotPagesPerStep, ILocalArchiveMessageCounter? localArchive = null) =>
        new(Profile, Connections, Reader, Content, Sources, localArchive, TimeProvider.System, AppVersion, NullLogger<BackupService>.Instance)
        {
            SnapshotPagesPerStep = pagesPerStep,
        };

    /// <summary>以這個設定檔為目前的設定檔的還原；準備步驟預設不做任何事，讓測試不依賴它的行為。</summary>
    public RestoreService Restore(Action<SqliteConnection, RestoreOrigin, DateTimeOffset>? prepare = null) =>
        Restore(Profile, Reader, prepare ?? ((_, _, _) => { }));

    public static RestoreService Restore(ProfileLayout current, IStorageReader reader, Action<SqliteConnection, RestoreOrigin, DateTimeOffset>? prepare, ILocalArchiveMessageCounter? localArchive = null) =>
        new(current, reader, localArchive, TimeProvider.System, NullLoggerFactory.Instance, prepare);

    /// <summary>建立一個備份檔並傳回它的路徑。</summary>
    public async Task<string> CreateBackupAsync(BackupScope scope, string name = "backup.mdbackup")
    {
        string destination = PathIn(name);
        await Backup().CreateAsync(scope, destination, cancellationToken: TestContext.Current.CancellationToken);
        return destination;
    }

    public SqliteConnection OpenWrite() => Connections.OpenWriteConnection();

    public void Dispose()
    {
        Reader.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(Root))
        {
            Directory.Delete(Root, recursive: true);
        }
    }

    private async Task PopulateAsync()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        StoredContent attachment = await Content.WriteAsync(Encoding.UTF8.GetBytes("草稿的附件：第一季的計畫 " + Guid.NewGuid()), cancellationToken);
        StoredContent queuedSnapshot = await Content.WriteAsync(Encoding.UTF8.GetBytes("From: me@example.com\r\nSubject: queued\r\n\r\n待送出的郵件"), cancellationToken);
        StoredContent scheduledSnapshot = await Content.WriteAsync(Encoding.UTF8.GetBytes("From: me@example.com\r\nSubject: later\r\n\r\n延後寄送的郵件"), cancellationToken);
        StoredContent image = await Content.WriteAsync(RandomNumberGenerator.GetBytes(2048), cancellationToken);
        StoredContent derived = await Content.WriteAsync(Encoding.UTF8.GetBytes("[[\"简体\",\"簡體\"]]" + Guid.NewGuid()), cancellationToken);
        UserContent.UnionWith([attachment.Hash.Value, queuedSnapshot.Hash.Value, scheduledSnapshot.Hash.Value, image.Hash.Value]);
        DerivedOnlyContent = derived.Hash.Value;

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        using (SqliteConnection connection = OpenWrite())
        using (SqliteTransaction transaction = connection.BeginTransaction())
        {
            (long message, long thread, long account) = connection.QueryFirst<(long, long, long)>("SELECT id, thread_id, account_id FROM message ORDER BY id LIMIT 1", transaction: transaction);

            DraftId = connection.ExecuteScalar<long>(
                """
                INSERT INTO draft (account_id, kind, header_message_id, subject, addresses, body_html, body_text, created_at, updated_at)
                VALUES (1, 'new', 'draft-1@example.com', '第一季的計畫', '{"to":[{"name":null,"address":"team@example.org"}]}', '<p>內容</p>', '內容', @now, @now)
                RETURNING id
                """,
                new { now },
                transaction);
            connection.Execute(
                """
                INSERT INTO draft_attachment (draft_id, ordinal, file_name, content_type, size, content_hash, source, state)
                VALUES (@draft, 0, 'plan.txt', 'text/plain', @size, @hash, 'file', 'ready')
                """,
                new { draft = DraftId, size = attachment.Length, hash = attachment.Hash.Value },
                transaction);

            InsertSubmission(connection, transaction, queuedSnapshot, "queued", "queued-1@example.com", now);
            long scheduled = InsertSubmission(connection, transaction, scheduledSnapshot, "scheduled", "later-1@example.com", now);
            connection.Execute(
                "INSERT INTO schedule (kind, owner_id, due_at, state, created_at) VALUES ('send', @owner, @due, 'pending', @now)",
                new { owner = scheduled, due = now + 3_600_000, now },
                transaction);
            connection.Execute(
                "INSERT INTO snooze (thread_id, account_id, state, wake_at, snoozed_at) VALUES (@thread, @account, 'snoozed', @wake, @now)",
                new { thread, account, wake = now + 7_200_000, now },
                transaction);
            connection.Execute(
                "INSERT INTO schedule (kind, owner_id, due_at, state, created_at) VALUES ('snooze', @thread, @due, 'pending', @now)",
                new { thread, due = now + 7_200_000, now },
                transaction);

            connection.Execute(
                """
                INSERT INTO mail_rule (account_id, sort_order, name, enabled, match_mode, conditions, actions, stop_processing, created_at, modified_at)
                VALUES (1, 0, '電子報', 1, 'all', '[{"field":"from","comparison":"contains","value":"news@example.com"}]', '[{"kind":"markRead"}]', 0, @now, @now)
                """,
                new { now },
                transaction);

            long template = connection.ExecuteScalar<long>(
                "INSERT INTO template (name, subject, document, html, text, created_at, updated_at) VALUES ('會議通知', '會議', '{}', '<p>會議</p>', '會議', @now, @now) RETURNING id",
                new { now },
                transaction);
            connection.Execute(
                """
                INSERT INTO compose_asset (template_id, content_id, file_name, content_type, size, content_hash)
                VALUES (@template, 'logo@example.com', 'logo.png', 'image/png', @size, @hash)
                """,
                new { template, size = image.Length, hash = image.Hash.Value },
                transaction);

            connection.Execute(
                """
                INSERT INTO contact (address_book_id, fields, display_name, emails, created_at, modified_at)
                VALUES (1, '{"displayName":"王小明","emails":[{"address":"ming@example.net","kind":"other"}],"organization":"範例公司"}', '王小明', '["ming@example.net"]', @now, @now)
                """,
                new { now },
                transaction);

            connection.Execute(
                """
                INSERT INTO derived_content (message_id, body_hash, mode, engine_version, dictionary_version, terms_version, pipeline_version, content_hash, size, last_used_at)
                VALUES (@message, @body, 'taiwanCharacters', 'opencc-test', 'dictionary-test', 0, 1, @hash, @size, @now)
                """,
                new { message, body = new string('a', 64), hash = derived.Hash.Value, size = derived.Length, now },
                transaction);

            long result = connection.ExecuteScalar<long>(
                """
                INSERT INTO ai_result (cache_key, action, account_id, text, provider_id, model_profile_id, model_profile_version, model_display_name, created_at)
                VALUES (@key, 'summarize', 1, 'AI 摘要的結果', 'provider', 'model', 1, 'Test model', @now)
                RETURNING id
                """,
                new { key = new string('b', 64), now },
                transaction);
            connection.Execute("INSERT INTO ai_result_source (result_id, message_id) VALUES (@result, @message)", new { result, message }, transaction);
            transaction.Commit();
        }

        var secrets = new DpapiSecretStore(Profile, NullLogger<DpapiSecretStore>.Instance);
        Secret = secrets.Create(SecretValue);
        JsonSettingsStore settings = JsonSettingsStore.Open(Profile.SettingsFile, TimeProvider.System, NullLogger.Instance);
        settings.Write("appearance", new { theme = "dark", density = "compact" });
        settings.Write("testAiProvider", new { name = "Example AI", apiKey = Secret.Value });
    }

    private static long InsertSubmission(SqliteConnection connection, SqliteTransaction transaction, StoredContent snapshot, string state, string messageId, long now) =>
        connection.ExecuteScalar<long>(
            """
            INSERT INTO submission (account_id, content_hash, size, envelope, header_message_id, identity_version, outgoing_version, subject, recipients,
                                    is_delayed, state, copy_policy, created_at)
            VALUES (1, @hash, @size, '{"from":"me@example.com","recipients":["team@example.org"]}', @messageId, 1, 1, '主旨', '[{"name":null,"address":"team@example.org"}]',
                    @delayed, @state, 'check_then_append', @now)
            RETURNING id
            """,
            new { hash = snapshot.Hash.Value, size = snapshot.Length, messageId, delayed = state == "scheduled" ? 1 : 0, state, now },
            transaction);
}

/// <summary>讀出資料庫與備份檔的內容，供比較。</summary>
internal static class BackupInspector
{
    /// <summary>每個實體的資料表（不含虛擬表；全文索引的影子資料表照常比較）的所有列，依內容排序，與 rowid 無關。</summary>
    public static Dictionary<string, List<string>> Tables(string databasePath)
    {
        using var connection = Open(databasePath);
        var tables = connection.Query<string>(
            "SELECT name FROM sqlite_schema WHERE type = 'table' AND sql NOT LIKE 'CREATE VIRTUAL TABLE%' ORDER BY name").AsList();
        var dump = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (string table in tables)
        {
            var rows = new List<string>();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM [{table}]";
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                var values = new string[reader.FieldCount];
                for (int column = 0; column < reader.FieldCount; column++)
                {
                    values[column] = reader.GetValue(column) switch
                    {
                        DBNull => "null",
                        byte[] bytes => "blob:" + Convert.ToHexString(bytes),
                        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
                        object value => "text:" + value,
                    };
                }

                rows.Add(string.Join("|", values));
            }

            rows.Sort(StringComparer.Ordinal);
            dump[table] = rows;
        }

        return dump;
    }

    public static string Scalar(string databasePath, string sql)
    {
        using var connection = Open(databasePath);
        return Convert.ToString(connection.ExecuteScalar(sql), CultureInfo.InvariantCulture) ?? string.Empty;
    }

    /// <summary>內容檔案區中所有內容檔案的雜湊，並確認每個檔案的內容與它的名稱相符。</summary>
    public static HashSet<string> ContentFiles(string contentDirectory)
    {
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        if (!Directory.Exists(contentDirectory))
        {
            return hashes;
        }

        foreach (string file in Directory.EnumerateFiles(contentDirectory, "*", SearchOption.AllDirectories))
        {
            string name = Path.GetFileName(file);
            if (Path.GetFileName(Path.GetDirectoryName(file)) == "tmp")
            {
                continue;
            }

            Assert.Equal(name, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file))));
            hashes.Add(name);
        }

        return hashes;
    }

    /// <summary>以來源讀出資料庫中參照的雜湊；<paramref name="userOnly"/> 時只取不可回收的來源。</summary>
    public static HashSet<string> References(string databasePath, IEnumerable<IContentReferenceSource> sources, bool userOnly)
    {
        using var connection = Open(databasePath);
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        return new HashSet<string>(
            sources.Where(source => !userOnly || !source.IsEvictable).SelectMany(source => source.ReadReferencedHashes(connection, transaction)),
            StringComparer.Ordinal);
    }

    /// <summary>備份檔中每個項目的名稱與解壓縮後的內容。</summary>
    public static Dictionary<string, byte[]> Entries(string backupPath)
    {
        using ZipArchive archive = ZipFile.OpenRead(backupPath);
        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            using Stream stream = entry.Open();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            entries[entry.FullName] = buffer.ToArray();
        }

        return entries;
    }

    public static JsonObject Manifest(string backupPath) => JsonNode.Parse(Entries(backupPath)["manifest.json"])!.AsObject();

    /// <summary>把備份檔中的資料庫解出到 <paramref name="destination"/>。</summary>
    public static string ExtractDatabase(string backupPath, string destination)
    {
        File.WriteAllBytes(destination, Entries(backupPath)["mail.db"]);
        return destination;
    }

    private static SqliteConnection Open(string databasePath)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }
}

/// <summary>修改備份檔：改動一個項目的內容、移除項目，或改動清單並重新計算清單的雜湊（模擬較新版本寫出的備份）。</summary>
internal static class BackupTampering
{
    /// <summary>把項目中間的一個位元組反轉。ZIP 的檢查碼隨著重新寫入而更新，只有備份自己的雜湊能發現。</summary>
    public static void FlipByte(string backupPath, string entryName) =>
        Rewrite(backupPath, entryName, bytes =>
        {
            byte[] changed = [.. bytes];
            changed[changed.Length / 2] ^= 0x01;
            return changed;
        });

    public static void Rewrite(string backupPath, string entryName, Func<byte[], byte[]> change)
    {
        using ZipArchive archive = ZipFile.Open(backupPath, ZipArchiveMode.Update);
        ZipArchiveEntry entry = archive.GetEntry(entryName) ?? throw new InvalidOperationException($"No entry {entryName}.");
        byte[] bytes;
        using (Stream stream = entry.Open())
        using (var buffer = new MemoryStream())
        {
            stream.CopyTo(buffer);
            bytes = buffer.ToArray();
        }

        entry.Delete();
        using Stream target = archive.CreateEntry(entryName).Open();
        target.Write(change(bytes));
    }

    public static void Remove(string backupPath, string entryName)
    {
        using ZipArchive archive = ZipFile.Open(backupPath, ZipArchiveMode.Update);
        (archive.GetEntry(entryName) ?? throw new InvalidOperationException($"No entry {entryName}.")).Delete();
    }

    /// <summary>改動清單（以及需要時的資料庫），再重新計算清單中資料庫的大小與雜湊、清單本身的雜湊，像是另一個版本正常寫出的備份。</summary>
    public static void Reseal(string backupPath, Action<JsonObject> changeManifest, Func<byte[], byte[]>? changeDatabase = null)
    {
        if (changeDatabase is not null)
        {
            Rewrite(backupPath, "mail.db", changeDatabase);
        }

        byte[] database = BackupInspector.Entries(backupPath)["mail.db"];
        JsonObject manifest = BackupInspector.Manifest(backupPath);
        foreach (JsonNode? item in manifest["items"]!.AsArray())
        {
            if ((string?)item!["path"] == "mail.db")
            {
                item["size"] = database.Length;
                item["sha256"] = Convert.ToHexStringLower(SHA256.HashData(database));
            }
        }

        changeManifest(manifest);
        byte[] bytes = Encoding.UTF8.GetBytes(manifest.ToJsonString());
        Rewrite(backupPath, "manifest.json", _ => bytes);
        Rewrite(backupPath, "manifest.sha256", _ => Encoding.ASCII.GetBytes(Convert.ToHexStringLower(SHA256.HashData(bytes))));
    }

    /// <summary>把 SQLite 資料庫標頭中的使用者版本（schema 版本）改成 <paramref name="version"/>。</summary>
    public static byte[] WithUserVersion(byte[] database, int version)
    {
        byte[] changed = [.. database];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(changed.AsSpan(60, 4), version);
        return changed;
    }
}
