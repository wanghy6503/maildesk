using System.Globalization;
using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Storage.Core;

/// <summary>
/// 每條連線都明確套用儲存的設定，不依賴內附建置的預設值（預設 <c>synchronous=FULL</c>、WAL 檔不限大小）。
/// 讀回的是寫入者與讀取端實際使用的連線上的值。
/// </summary>
public sealed class StorageConnectionFactoryTests : IDisposable
{
    private static readonly (string Pragma, string Expected)[] ExpectedSettings =
    [
        ("journal_mode", "wal"),
        ("synchronous", "1"),
        ("foreign_keys", "1"),
        ("busy_timeout", "5000"),
        ("journal_size_limit", "67108864"),
    ];

    private readonly StorageScratch _scratch = new StorageScratch().WithDatabase();

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public void Write_and_read_connections_from_the_factory_apply_the_storage_settings()
    {
        using SqliteConnection write = _scratch.Connections.OpenWriteConnection();
        using SqliteConnection read = _scratch.Connections.OpenReadConnection();

        Assert.Equal(ExpectedSettings, ReadSettings(write, null));
        Assert.Equal(ExpectedSettings, ReadSettings(read, null));
    }

    [Fact]
    public async Task Writer_and_reader_work_on_connections_with_the_storage_settings()
    {
        using StorageWriter writer = _scratch.Writer();
        using StorageReader reader = _scratch.Reader();

        (string, string)[] writing = await writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, transaction => ReadSettings(transaction.Connection, transaction.Transaction), TestContext.Current.CancellationToken);
        (string, string)[] reading = await reader.ReadAsync(ReadSettings, TestContext.Current.CancellationToken);

        Assert.Equal(ExpectedSettings, writing);
        Assert.Equal(ExpectedSettings, reading);
    }

    [Fact]
    public void Read_connection_refuses_writes()
    {
        using SqliteConnection read = _scratch.Connections.OpenReadConnection();
        using SqliteCommand command = read.CreateCommand();
        command.CommandText = "INSERT INTO item (value) VALUES ('x')";

        Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
    }

    private static (string, string)[] ReadSettings(SqliteConnection connection, SqliteTransaction? transaction) =>
    [
        .. ExpectedSettings.Select(setting =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
#pragma warning disable CA2100 // PRAGMA 名稱是測試中的常數
            command.CommandText = "PRAGMA " + setting.Pragma;
#pragma warning restore CA2100
            return (setting.Pragma, Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture)!);
        }),
    ];
}
