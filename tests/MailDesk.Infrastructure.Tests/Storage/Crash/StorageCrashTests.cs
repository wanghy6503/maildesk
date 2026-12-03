using System.Diagnostics;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using MailDesk.StorageCrashHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Storage.Crash;

/// <summary>
/// 在寫入的關鍵位置真的強制終止寫入的程序，重新開啟後檢查：沒有半套的交易、
/// 郵件旗標、討論串、成員關係與計數都等於從頭計算的結果、資料庫參照的內容檔案都存在，
/// 而且應用程式可以接著正常寫入。
/// </summary>
public sealed class StorageCrashTests : IDisposable
{
    private static readonly TimeSpan ChildTimeout = TimeSpan.FromSeconds(60);

    private readonly ProfileLayout _profile = ProfileLayout.Resolve(Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N")));

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_profile.Root))
        {
            Directory.Delete(_profile.Root, recursive: true);
        }
    }

    [Fact]
    public async Task Killed_in_the_middle_of_a_transaction_keeps_only_the_committed_batches()
    {
        await RunUntilPausedAsync(Protocol.PauseInWork);

        AssertConsistent(expectedMessages: 2 * Protocol.BatchSize);
        await AssertWritableAfterRestartAsync();
    }

    [Fact]
    public async Task Killed_after_threads_and_counts_were_recomputed_but_before_commit_keeps_only_the_committed_batches()
    {
        await RunUntilPausedAsync(Protocol.PauseInParticipant);

        AssertConsistent(expectedMessages: 2 * Protocol.BatchSize);
        await AssertWritableAfterRestartAsync();
    }

    [Fact]
    public async Task Killed_after_commit_while_the_change_set_is_being_published_keeps_the_committed_batch()
    {
        await RunUntilPausedAsync(Protocol.PauseAfterCommit);

        AssertConsistent(expectedMessages: 3 * Protocol.BatchSize);
        await AssertWritableAfterRestartAsync();
    }

    [Fact]
    public async Task Content_written_but_never_referenced_is_removed_by_the_next_startup_cleanup()
    {
        List<string> output = await RunUntilPausedAsync(Protocol.PauseBeforeContentReference);
        ContentHash hash = ContentHash.Parse(output.Single());
        var content = new ContentStore(_profile.ContentDirectory, NullLogger<ContentStore>.Instance);
        Assert.True(content.TryOpenRead(hash, out Stream? stream));
        stream.Dispose();

        // 郵件仍然只有標頭：沒有出現「已有內文」但內容不存在的狀態
        AssertConsistent(expectedMessages: 1);
        Assert.Equal(0L, Scalar("SELECT download_state FROM message"));
        Assert.Equal(0L, Scalar("SELECT count(*) FROM message_part WHERE content_hash IS NOT NULL"));

        ContentCleanupResult cleanup = await CleanUpAsync(content);

        Assert.Equal(1, cleanup.DeletedFiles);
        Assert.False(content.TryOpenRead(hash, out _));
        AssertReferencedContentExists(content);
    }

    [Fact]
    public async Task Content_referenced_before_the_crash_survives_the_next_startup_cleanup()
    {
        List<string> output = await RunUntilPausedAsync(Protocol.PauseAfterContentReference);
        ContentHash hash = ContentHash.Parse(output.Single());
        var content = new ContentStore(_profile.ContentDirectory, NullLogger<ContentStore>.Instance);

        AssertConsistent(expectedMessages: 1);
        Assert.Equal(1L, Scalar("SELECT download_state FROM message"));

        ContentCleanupResult cleanup = await CleanUpAsync(content);

        Assert.Equal(0, cleanup.DeletedFiles);
        Assert.True(content.TryOpenRead(hash, out Stream? stream));
        stream.Dispose();
        AssertReferencedContentExists(content);
    }

    [Fact]
    public async Task Killed_during_a_migration_leaves_the_previous_version_with_its_data_and_the_migration_succeeds_on_restart()
    {
        await RunUntilPausedAsync(Protocol.PauseAfterCommit);
        long messages = Scalar("SELECT count(*) FROM message");
        string wal = _profile.DatabaseFile + "-wal";

        using (Process child = StartHost(Protocol.Migrate))
        {
            Task<string> errors = child.StandardError.ReadToEndAsync(Cancellation);
            Assert.Equal(Protocol.Migrating, await child.StandardOutput.ReadLineAsync(Cancellation));
            Task<string?> next = child.StandardOutput.ReadLineAsync(Cancellation).AsTask();

            // 大量寫入的交易在提交之前就把未提交的頁面寫進 WAL；WAL 夠大而移轉尚未完成，就是在交易中途
            var watch = Stopwatch.StartNew();
            while (!(File.Exists(wal) && new FileInfo(wal).Length > 8 * 1024 * 1024))
            {
                if (next.IsCompleted || child.HasExited || watch.Elapsed > ChildTimeout)
                {
                    Assert.Fail($"The migration was not caught in the middle: {await next} {await errors}");
                }

                await Task.Delay(5, Cancellation);
            }

            child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync(Cancellation);
        }

        Assert.Equal(StorageSchema.LatestVersion, Scalar("PRAGMA user_version"));
        Assert.Equal(0L, Scalar($"SELECT count(*) FROM sqlite_schema WHERE name = '{Protocol.FillerTable}'"));
        AssertConsistent(expectedMessages: messages);
        Assert.Single(Directory.GetFiles(_profile.BackupsDirectory, "*.db"));

        MigrationResult result = Runner(Protocol.SlowMigrations).Migrate();

        Assert.Equal(StorageSchema.LatestVersion + 1, result.CurrentVersion);
        Assert.Equal((long)Protocol.FillerRows, Scalar($"SELECT count(*) FROM {Protocol.FillerTable}"));
        Assert.Empty(Directory.GetFiles(_profile.BackupsDirectory, "*.partial"));
        AssertConsistent(expectedMessages: messages, Protocol.SlowMigrations);
    }

    /// <summary>啟動子程序執行情境，讀取它暫停之前輸出的每一行，然後強制終止它。</summary>
    private async Task<List<string>> RunUntilPausedAsync(string scenario)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(ChildTimeout);
        using Process child = StartHost(scenario);
        Task<string> errors = child.StandardError.ReadToEndAsync(timeout.Token);
        var output = new List<string>();
        try
        {
            while (true)
            {
                string? line = await child.StandardOutput.ReadLineAsync(timeout.Token);
                if (line == Protocol.Paused)
                {
                    return output;
                }

                if (line is null)
                {
                    await child.WaitForExitAsync(timeout.Token);
                    Assert.Fail($"The host exited with code {child.ExitCode} before pausing: {string.Join(" / ", output)}{Environment.NewLine}{await errors}");
                }

                output.Add(line);
            }
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
            }

            await child.WaitForExitAsync(timeout.Token);
        }
    }

    private Process StartHost(string scenario)
    {
        string assembly = typeof(Protocol).Assembly.Location;
        string host = Path.ChangeExtension(assembly, ".exe");
        ProcessStartInfo start = File.Exists(host) ? new ProcessStartInfo(host) : new ProcessStartInfo("dotnet") { ArgumentList = { assembly } };
        start.ArgumentList.Add(scenario);
        start.ArgumentList.Add(_profile.Root);
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        return Process.Start(start) ?? throw new InvalidOperationException("The crash host did not start.");
    }

    /// <summary>以產品的移轉開啟資料庫（重啟時的第一步），再以從頭計算核對所有衍生的資料。</summary>
    private void AssertConsistent(long expectedMessages, IReadOnlyList<Migration>? migrations = null)
    {
        Runner(migrations ?? StorageSchema.Migrations).Migrate();
        using SqliteConnection connection = Open();
        Assert.Equal("ok", new SqliteCommand("PRAGMA integrity_check", connection).ExecuteScalar());
        Assert.Empty(MailOracle.Verify(connection));
        Assert.Equal(expectedMessages, Scalar("SELECT count(*) FROM message"));

        // 全文索引與郵件在同一個交易中寫入：兩個索引都恰好有每封郵件一列
        string messages = Ids(connection, "SELECT id FROM message ORDER BY id");
        Assert.Equal(messages, Ids(connection, "SELECT rowid FROM search_unigram ORDER BY rowid"));
        Assert.Equal(messages, Ids(connection, "SELECT rowid FROM search_trigram ORDER BY rowid"));
    }

    /// <summary>重啟後應用程式可以照常寫入，結果仍然一致。</summary>
    private async Task AssertWritableAfterRestartAsync()
    {
        long before = Scalar("SELECT count(*) FROM message");
        var connections = new StorageConnectionFactory(_profile.DatabaseFile);
        var store = new MailStore(TimeProvider.System);
        var content = new ContentStore(_profile.ContentDirectory, NullLogger<ContentStore>.Instance);
        using (var writer = new StorageWriter(connections, [store, new SearchIndex(content)], TimeProvider.System, NullLogger<StorageWriter>.Instance))
        {
            await writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, t =>
            {
                var inbox = new FolderId(Scalar("SELECT id FROM folder WHERE role = 'inbox'"));
                StoredMessage message = store.WriteMessage(t, new AccountId(1), TestMail.Message("<after-restart@crash.example>"));
                store.UpsertPlacement(t, message.Id, inbox, 1, 100_000, PlacementFlagSet.None);
            }, Cancellation);
        }

        AssertConsistent(before + 1);
    }

    private async Task<ContentCleanupResult> CleanUpAsync(ContentStore content)
    {
        using var reader = new StorageReader(new StorageConnectionFactory(_profile.DatabaseFile));
        return await content.CleanUpAsync(
            [new MessagePartContentSource(), new RawMessageContentSource()],
            reader,
            DateTimeOffset.UtcNow,
            Cancellation);
    }

    /// <summary>D11：資料庫參照的每個內容檔案都存在。</summary>
    private void AssertReferencedContentExists(ContentStore content)
    {
        using SqliteConnection connection = Open();
        using var command = new SqliteCommand(
            "SELECT content_hash FROM message_part WHERE content_hash IS NOT NULL UNION SELECT raw_content_hash FROM message WHERE raw_content_hash IS NOT NULL",
            connection);
        using SqliteDataReader rows = command.ExecuteReader();
        while (rows.Read())
        {
            Assert.True(content.TryOpenRead(ContentHash.Parse(rows.GetString(0)), out Stream? stream), $"Referenced content {rows.GetString(0)} is missing.");
            stream.Dispose();
        }
    }

    private static string Ids(SqliteConnection connection, string sql)
    {
#pragma warning disable CA2100 // 測試中的 SQL 都是常數
        using var command = new SqliteCommand(sql, connection);
#pragma warning restore CA2100
        using SqliteDataReader rows = command.ExecuteReader();
        var ids = new List<long>();
        while (rows.Read())
        {
            ids.Add(rows.GetInt64(0));
        }

        return string.Join(',', ids);
    }

    private MigrationRunner Runner(IReadOnlyList<Migration> migrations) =>
        new(new StorageConnectionFactory(_profile.DatabaseFile), _profile.BackupsDirectory, migrations, TimeProvider.System, NullLogger<MigrationRunner>.Instance);

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={_profile.DatabaseFile}");
        connection.Open();
        return connection;
    }

    private long Scalar(string sql)
    {
        using SqliteConnection connection = Open();
#pragma warning disable CA2100 // 測試中的 SQL 都是常數
        using var command = new SqliteCommand(sql, connection);
#pragma warning restore CA2100
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }
}
