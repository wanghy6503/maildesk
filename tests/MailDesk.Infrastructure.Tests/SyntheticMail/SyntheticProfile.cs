using MailDesk.Infrastructure.Tests.Storage.Mail;
using MailDesk.SyntheticMail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.SyntheticMail;

/// <summary>暫存目錄中的一個合成設定檔；釋放時整個刪除。</summary>
internal sealed class SyntheticProfile : IDisposable
{
    public SyntheticProfile()
    {
        Root = Path.Combine(Path.GetTempPath(), "maildesk-tests", "synthetic-" + Guid.NewGuid().ToString("N"));
    }

    public string Root { get; }

    public SyntheticMailResult? Result { get; private set; }

    public string Directory(string name) => Path.Combine(Root, name);

    public async Task<SyntheticMailResult> GenerateAsync(int messages, int seed = 7, string name = "profile", bool overwrite = false)
    {
        Result = await SyntheticMailGenerator.GenerateAsync(
            new SyntheticMailOptions { ProfileDirectory = Directory(name), MessageCount = messages, Seed = seed, Overwrite = overwrite },
            cancellationToken: TestContext.Current.CancellationToken);
        return Result;
    }

    /// <summary>以唯讀連線開啟產生的資料庫。</summary>
    public static SqliteConnection Open(SyntheticMailResult result)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = result.Profile.DatabaseFile,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        connection.Open();
        return connection;
    }

    /// <summary>以郵件儲存的從頭計算核對旗標、彙總、成員關係與計數，並確認郵件、副本與討論串的數量。</summary>
    public static void AssertConsistent(SyntheticMailResult result)
    {
        using SqliteConnection connection = Open(result);
        List<string> problems = MailOracle.Verify(connection);
        Assert.True(problems.Count == 0, $"{problems.Count} problems, first ones:{Environment.NewLine}{string.Join(Environment.NewLine, problems.Take(20))}");
        Assert.Equal(result.Messages, Scalar(connection, "SELECT count(*) FROM message"));
        Assert.Equal(result.Placements, Scalar(connection, "SELECT count(*) FROM placement"));

        // 每個計畫中的討論串都歸成一個討論串：回覆常比原郵件先寫入，要靠 References 歸併
        Assert.Equal(result.Threads, Scalar(connection, "SELECT count(*) FROM thread"));
    }

    public static long Scalar(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    public static List<T> Column<T>(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        using SqliteDataReader reader = command.ExecuteReader();
        var values = new List<T>();
        while (reader.Read())
        {
            values.Add(reader.GetFieldValue<T>(0));
        }

        return values;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (System.IO.Directory.Exists(Root))
        {
            System.IO.Directory.Delete(Root, recursive: true);
        }
    }
}

/// <summary>同一個測試類別共用的一千五百封資料集；產生一次約數秒。</summary>
public sealed class SyntheticDataset : IAsyncLifetime
{
    private readonly SyntheticProfile _profile = new();

    internal SyntheticMailResult Result => _profile.Result!;

    public async ValueTask InitializeAsync() => await _profile.GenerateAsync(1_500);

    public ValueTask DisposeAsync()
    {
        _profile.Dispose();
        return ValueTask.CompletedTask;
    }
}
