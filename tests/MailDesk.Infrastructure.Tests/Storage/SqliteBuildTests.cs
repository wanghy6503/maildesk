using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Storage;

/// <summary>
/// 固定產品依賴的 SQLite 事實：內附的原生版本、FTS5 與 trigram 分詞器的選項、WAL 與連線設定。
/// 套件升級若改變其中任何一項，建置就會失敗，必須重新評估搜尋與儲存的設計。
/// </summary>
public sealed class SqliteBuildTests : IDisposable
{
    private static readonly Version MinimumVersion = new(3, 53, 4);

    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_scratch))
        {
            Directory.Delete(_scratch, recursive: true);
        }
    }

    [Fact]
    public void Bundled_sqlite_is_at_least_the_verified_version()
    {
        using SqliteConnection connection = OpenMemory();

        var version = new Version(Scalar(connection, "SELECT sqlite_version()"));

        Assert.True(version >= MinimumVersion, $"Bundled SQLite {version} is older than the verified {MinimumVersion}.");
    }

    [Fact]
    public void Bundled_sqlite_is_compiled_with_fts5()
    {
        using SqliteConnection connection = OpenMemory();

        Assert.Equal(1L, ScalarInt(connection, "SELECT sqlite_compileoption_used('ENABLE_FTS5')"));
    }

    [Theory]
    [InlineData("trigram")]
    [InlineData("trigram case_sensitive 1")]
    [InlineData("trigram case_sensitive 0 remove_diacritics 1")]
    [InlineData("unicode61 remove_diacritics 2")]
    public void Tokenizer_configuration_is_accepted(string tokenizer)
    {
        using SqliteConnection connection = OpenMemory();

        Execute(connection, $"CREATE VIRTUAL TABLE t USING fts5(a, tokenize='{tokenizer}')");
    }

    [Fact]
    public void Trigram_rejects_case_sensitive_together_with_remove_diacritics()
    {
        using SqliteConnection connection = OpenMemory();

        Assert.Throws<SqliteException>(() =>
            Execute(connection, "CREATE VIRTUAL TABLE t USING fts5(a, tokenize='trigram case_sensitive 1 remove_diacritics 1')"));
    }

    [Fact]
    public void Contentless_delete_table_supports_delete_and_full_row_update()
    {
        using SqliteConnection connection = OpenMemory();
        Execute(connection, "CREATE VIRTUAL TABLE t USING fts5(a, b, content='', contentless_delete=1, tokenize='trigram')");
        Execute(connection, "INSERT INTO t(rowid, a, b) VALUES (1, 'alpha beta', 'x'), (2, 'gamma delta', 'y')");

        Execute(connection, "DELETE FROM t WHERE rowid = 1");
        Execute(connection, "UPDATE t SET a = 'alphabet', b = 'z' WHERE rowid = 2");

        Assert.Equal(2L, ScalarInt(connection, "SELECT rowid FROM t WHERE t MATCH '\"alpha\"'"));
        Assert.Equal(0L, ScalarInt(connection, "SELECT count(*) FROM t WHERE t MATCH '\"delta\"'"));
    }

    [Fact]
    public void File_database_switches_to_wal_with_the_planned_connection_settings()
    {
        Directory.CreateDirectory(_scratch);
        string path = Path.Combine(_scratch, "wal.db");
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();

        Assert.Equal("wal", Scalar(connection, "PRAGMA journal_mode=WAL"));
        Execute(connection, "PRAGMA synchronous=NORMAL");
        Execute(connection, "PRAGMA foreign_keys=ON");
        Execute(connection, "PRAGMA busy_timeout=5000");

        Assert.Equal(1L, ScalarInt(connection, "PRAGMA synchronous"));
        Assert.Equal(1L, ScalarInt(connection, "PRAGMA foreign_keys"));
        Assert.Equal(5000L, ScalarInt(connection, "PRAGMA busy_timeout"));
    }

    [Fact]
    public void Read_only_connection_sees_commits_of_the_wal_writer()
    {
        Directory.CreateDirectory(_scratch);
        string path = Path.Combine(_scratch, "reader.db");
        using var writer = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        writer.Open();
        Execute(writer, "PRAGMA journal_mode=WAL");
        Execute(writer, "CREATE TABLE t(x)");
        using var reader = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        reader.Open();

        Execute(writer, "INSERT INTO t VALUES (1)");

        Assert.Equal(1L, ScalarInt(reader, "SELECT count(*) FROM t"));
        Assert.Throws<SqliteException>(() => Execute(reader, "INSERT INTO t VALUES (2)"));
    }

    private static SqliteConnection OpenMemory()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        return connection;
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static string Scalar(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture)!;
    }

    private static long ScalarInt(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }
}
