using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Storage.Core;

/// <summary>
/// 讀取以唯讀連線在讀取交易中進行：不被寫入阻擋、看不到未提交的資料，
/// 而收到某個變更集之後才開始的讀取一定看得到該次提交。
/// </summary>
public sealed class StorageReaderTests : IDisposable
{
    private readonly StorageScratch _scratch = new StorageScratch().WithDatabase();

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public async Task Read_during_a_write_transaction_sees_only_data_committed_before_it()
    {
        using StorageWriter writer = _scratch.Writer();
        using StorageReader reader = _scratch.Reader();
        await writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, transaction => TestSchema.Insert(transaction, "committed"), TestContext.Current.CancellationToken);
        var gate = new Gate();
        var inserted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task pending = writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, transaction =>
        {
            TestSchema.Insert(transaction, "uncommitted");
            inserted.SetResult();
            gate.Wait();
        }, TestContext.Current.CancellationToken);
        await inserted.Task.WaitAsync(StorageScratch.Timeout, TestContext.Current.CancellationToken);

        // 寫入交易停在提交之前，已經寫入了一列；讀取不被它阻擋，也看不到那一列
        List<string> during = await reader.ReadAsync(TestSchema.Values, TestContext.Current.CancellationToken);
        gate.Open();
        await pending;
        List<string> after = await reader.ReadAsync(TestSchema.Values, TestContext.Current.CancellationToken);

        Assert.Equal(["committed"], during);
        Assert.Equal(["committed", "uncommitted"], after);
    }

    [Fact]
    public async Task Read_started_after_change_set_N_arrives_sees_commit_N()
    {
        const int Commits = 50;
        using StorageWriter writer = _scratch.Writer();
        using StorageReader reader = _scratch.Reader();
        var reads = new List<(long Sequence, Task<long> Count)>();

        // 在處理常式中（寫入者執行緒上、請求完成之前）開始讀取，這是收到變更集之後最早能開始的讀取；
        // 處理常式等讀取完成才返回，期間寫入者不會有下一次提交，所以讀到的列數必須恰好等於序號
        using IDisposable subscription = writer.Subscribe(set =>
        {
            var finished = new Gate();
            Task<long> read = reader.ReadAsync(TestSchema.Count, TestContext.Current.CancellationToken);
            read.ContinueWith(_ => finished.Open(), TaskScheduler.Default);
            finished.Wait();
            reads.Add((set.Sequence, read));
        });
        Task[] commits = [.. Enumerable.Range(1, Commits).Select(index => writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, transaction =>
        {
            TestSchema.Insert(transaction, "row");
            transaction.Changes.AccountChanged(new AccountId(index));
        }, TestContext.Current.CancellationToken))];
        await Task.WhenAll(commits);

        Assert.Equal(Commits, reads.Count);
        foreach ((long sequence, Task<long> count) in reads)
        {
            Assert.Equal(sequence, await count);
        }
    }

    [Fact]
    public async Task Reads_run_on_the_thread_pool_and_not_on_the_caller()
    {
        using StorageReader reader = _scratch.Reader();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();

        // 測試本身也在執行緒集區上執行，比較執行緒編號沒有意義：呼叫端 await 讓出執行緒後，集區可能把讀取排到同一條執行緒。
        // 要證明的是讀取不在呼叫端的呼叫堆疊上同步執行：查詢被擋住時 ReadAsync 仍然已經返回。
        Task<bool> read = reader.ReadAsync(
            (_, _) =>
            {
                started.Set();
                release.Wait(TimeSpan.FromSeconds(10));
                return Thread.CurrentThread.IsThreadPoolThread;
            },
            TestContext.Current.CancellationToken);

        Assert.False(read.IsCompleted);
        Assert.True(started.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        release.Set();
        Assert.True(await read);
    }

    [Fact]
    public async Task Reads_cannot_modify_the_database()
    {
        using StorageReader reader = _scratch.Reader();

        Task write = reader.ReadAsync((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO item (value) VALUES ('x')";
            return command.ExecuteNonQuery();
        }, TestContext.Current.CancellationToken);

        SqliteException exception = await Assert.ThrowsAsync<SqliteException>(() => write);
        Assert.Equal(8, exception.SqliteErrorCode); // SQLITE_READONLY
    }

    [Fact]
    public async Task Failed_query_reaches_the_caller_and_later_reads_still_work()
    {
        using StorageReader reader = _scratch.Reader();

        await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadAsync<int>((_, _) => throw new InvalidOperationException("query failed"), TestContext.Current.CancellationToken));

        Assert.Equal(0L, await reader.ReadAsync(TestSchema.Count, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Reads_after_dispose_fail()
    {
        StorageReader reader = _scratch.Reader();
        await reader.ReadAsync(TestSchema.Count, TestContext.Current.CancellationToken);

        reader.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => reader.ReadAsync(TestSchema.Count, TestContext.Current.CancellationToken));
    }
}
