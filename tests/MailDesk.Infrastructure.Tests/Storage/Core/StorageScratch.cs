using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Storage.Core;

/// <summary>一個測試專用的暫存目錄，內含郵件資料庫與備份資料夾；釋放時整個刪除。</summary>
internal sealed class StorageScratch : IDisposable
{
    /// <summary>等待非同步結果的上限；只界定失敗，通過的測試不會等到它。</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public StorageScratch()
    {
        Root = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        Connections = new StorageConnectionFactory(Path.Combine(Root, "mail.db"));
    }

    public string Root { get; }

    public StorageConnectionFactory Connections { get; }

    public string DatabasePath => Connections.DatabasePath;

    public string WalPath => DatabasePath + "-wal";

    public string BackupsDirectory => Path.Combine(Root, "backups");

    public MigrationRunner Runner(IReadOnlyList<Migration> migrations, TimeProvider? timeProvider = null, ILogger<MigrationRunner>? logger = null) =>
        new(Connections, BackupsDirectory, migrations, timeProvider ?? TimeProvider.System, logger ?? NullLogger<MigrationRunner>.Instance);

    /// <summary>以指定的移轉建立資料庫，預設是只有一個測試資料表的 schema。</summary>
    public StorageScratch WithDatabase(IReadOnlyList<Migration>? migrations = null)
    {
        Runner(migrations ?? TestSchema.Migrations).Migrate();
        return this;
    }

    public StorageWriter Writer(TimeProvider? timeProvider = null, ILogger<StorageWriter>? logger = null, params ITransactionParticipant[] participants) =>
        new(Connections, participants, timeProvider ?? TimeProvider.System, logger ?? NullLogger<StorageWriter>.Instance);

    public StorageReader Reader() => new(Connections);

    public void Dispose()
    {
        // 測試結束時背景的工作（例如搜尋的監督者）可能還短暫持有連線：清掉集區後重試，約 5 秒後仍被佔用才失敗
        for (int attempt = 0; ; attempt++)
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(Root, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 50)
            {
                Thread.Sleep(100);
            }
        }
    }
}
