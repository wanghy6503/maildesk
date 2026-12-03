using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Tests.Storage.Content;

/// <summary>
/// 內容檔案區測試的環境：獨立的暫存設定檔目錄、測試用的儲存，以及一個可回收、一個不可回收的參照來源。
/// 參照記在測試自己建立的資料表中，由寫入者提交、由讀取者在讀取交易中列出，與真正的來源走同樣的路徑。
/// </summary>
internal sealed class ContentTestContext : IDisposable
{
    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));

    public ContentTestContext()
    {
        Directory.CreateDirectory(_scratch);
        ContentDirectory = ProfileLayout.Resolve(_scratch).ContentDirectory;
        using SqliteCommand command = Storage.Connection.CreateCommand();
        command.CommandText = "CREATE TABLE test_content_reference (hash TEXT NOT NULL, evictable INTEGER NOT NULL)";
        command.ExecuteNonQuery();
    }

    public string ContentDirectory { get; }

    public string TemporaryDirectory => Path.Combine(ContentDirectory, "tmp");

    public TestStorage Storage { get; } = new();

    public RecordingLogger Logger { get; } = new();

    public IContentReferenceSource[] Sources { get; } = [new TableSource(isEvictable: true), new TableSource(isEvictable: false)];

    /// <summary>新的實例代表一次新的執行：不知道之前的實例寫入過什麼。</summary>
    public ContentStore CreateStore() => new(ContentDirectory, Logger);

    public string PathOf(ContentHash hash) => Path.Combine(ContentDirectory, hash.Value[..2], hash.Value);

    /// <summary>以一個寫入交易提交參照，就像郵件儲存在檔案寫好之後才參照它。</summary>
    public Task ReferenceAsync(ContentHash hash, bool evictable) =>
        Storage.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            transaction =>
            {
                using SqliteCommand command = transaction.Connection.CreateCommand();
                command.Transaction = transaction.Transaction;
                command.CommandText = "INSERT INTO test_content_reference (hash, evictable) VALUES ($hash, $evictable)";
                command.Parameters.AddWithValue("$hash", hash.Value);
                command.Parameters.AddWithValue("$evictable", evictable);
                command.ExecuteNonQuery();
            },
            TestContext.Current.CancellationToken);

    /// <summary>移除參照，就像回收移除 MIME 部分的內容。</summary>
    public Task UnreferenceAsync(ContentHash hash) =>
        Storage.ExecuteAsync(
            WritePriority.Background,
            ChangeOrigin.Maintenance,
            transaction =>
            {
                using SqliteCommand command = transaction.Connection.CreateCommand();
                command.Transaction = transaction.Transaction;
                command.CommandText = "DELETE FROM test_content_reference WHERE hash = $hash";
                command.Parameters.AddWithValue("$hash", hash.Value);
                command.ExecuteNonQuery();
            },
            TestContext.Current.CancellationToken);

    /// <summary>內容檔案區中所有的檔案（含暫存檔），以相對路徑列出，失敗時看得出多了或少了什麼。</summary>
    public IReadOnlyList<string> AllFiles() =>
        Directory.Exists(ContentDirectory)
            ? [.. Directory.EnumerateFiles(ContentDirectory, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(ContentDirectory, path)).Order(StringComparer.Ordinal)]
            : [];

    public IReadOnlyList<string> TemporaryFiles() =>
        Directory.Exists(TemporaryDirectory) ? [.. Directory.EnumerateFiles(TemporaryDirectory)] : [];

    public string RelativePathOf(ContentHash hash) => Path.GetRelativePath(ContentDirectory, PathOf(hash));

    /// <summary>把檔案標成在本次啟動之前建立，代表上一次執行留下的檔案。</summary>
    public static void MarkCreatedBeforeStartup(string path) => File.SetCreationTimeUtc(path, DateTime.UtcNow.AddHours(-1));

    /// <summary>本次啟動的時刻；早於測試中寫入的任何檔案，晚於標成之前建立的檔案。</summary>
    public static DateTimeOffset StartedAt => DateTimeOffset.UtcNow.AddMinutes(-1);

    public void Dispose()
    {
        Storage.Dispose();
        Directory.Delete(_scratch, recursive: true);
    }

    private sealed class TableSource(bool isEvictable) : IContentReferenceSource
    {
        public bool IsEvictable { get; } = isEvictable;

        public IEnumerable<string> ReadReferencedHashes(SqliteConnection connection, SqliteTransaction transaction)
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT hash FROM test_content_reference WHERE evictable = $evictable";
            command.Parameters.AddWithValue("$evictable", IsEvictable);
            using SqliteDataReader reader = command.ExecuteReader();
            var hashes = new List<string>();
            while (reader.Read())
            {
                hashes.Add(reader.GetString(0));
            }

            return hashes;
        }
    }
}

/// <summary>記錄所有日誌訊息，用來確認日誌不含完整的雜湊。</summary>
internal sealed class RecordingLogger : ILogger<ContentStore>
{
    private readonly Lock _gate = new();
    private readonly List<string> _messages = [];

    public IReadOnlyList<string> Messages
    {
        get
        {
            lock (_gate)
            {
                return [.. _messages];
            }
        }
    }

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (_gate)
        {
            _messages.Add(formatter(state, exception) + (exception is null ? string.Empty : Environment.NewLine + exception));
        }
    }
}
