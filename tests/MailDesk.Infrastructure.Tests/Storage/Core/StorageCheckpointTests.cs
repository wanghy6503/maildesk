using System.Diagnostics;
using MailDesk.Infrastructure.Storage;

namespace MailDesk.Infrastructure.Tests.Storage.Core;

/// <summary>
/// 持續有讀取時 WAL 無法從頭重用而一直變大；寫入者在佇列清空、間隔已到時以截斷式檢查點把它縮回零，
/// 有讀取交易佔用時不等待，下次再試。時間以手動的時間來源推進，檢查點的時機不依賴實際的等待。
/// </summary>
public sealed class StorageCheckpointTests : IDisposable
{
    private readonly StorageScratch _scratch = new StorageScratch().WithDatabase();

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public async Task Checkpoint_truncates_the_wal_once_reads_have_finished_and_the_writer_is_idle()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero));
        var logger = new RecordingLogger<StorageWriter>();
        using StorageWriter writer = _scratch.Writer(time, logger);
        using StorageReader reader = _scratch.Reader();
        string payload = new('x', 4096);

        // 一個長的讀取交易握著寫入開始前的快照，期間持續寫入並穿插短的讀取
        var gate = new Gate();
        var snapshotTaken = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<long> longRead = reader.ReadAsync(
            (connection, transaction) =>
            {
                long count = TestSchema.Count(connection, transaction);
                snapshotTaken.SetResult();
                gate.Wait();
                return count;
            },
            cancellationToken);
        await snapshotTaken.Task.WaitAsync(StorageScratch.Timeout, cancellationToken);
        for (int batch = 0; batch < 20; batch++)
        {
            await writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, transaction =>
            {
                for (int row = 0; row < 25; row++)
                {
                    TestSchema.Insert(transaction, payload);
                }
            }, cancellationToken);
            await reader.ReadAsync(TestSchema.Count, cancellationToken);
        }

        long walWhileReading = new FileInfo(_scratch.WalPath).Length;
        Assert.True(walWhileReading > 1024 * 1024, $"Expected the WAL to grow past 1 MiB while a reader holds an old snapshot, but it is {walWhileReading} bytes.");

        // 寫入已閒置、間隔已到，但長的讀取仍在：檢查點不等待讀取結束，延後再試
        var elapsed = Stopwatch.StartNew();
        time.Advance(StorageWriter.CheckpointInterval);
        await logger.WaitForAsync("CheckpointBusy", 1).WaitAsync(StorageScratch.Timeout, cancellationToken);
        elapsed.Stop();
        Assert.True(elapsed.Elapsed < StorageConnectionFactory.BusyTimeout, $"The postponed checkpoint took {elapsed.Elapsed}; it must not wait for readers.");
        Assert.True(new FileInfo(_scratch.WalPath).Length >= walWhileReading);
        Assert.DoesNotContain(logger.Entries, entry => entry.EventName == "CheckpointCompleted");

        gate.Open();
        Assert.Equal(0L, await longRead);

        // 讀取結束、寫入仍閒置：下一次嘗試把 WAL 截斷為零，資料完整
        time.Advance(StorageWriter.CheckpointInterval);
        await logger.WaitForAsync("CheckpointCompleted", 1).WaitAsync(StorageScratch.Timeout, cancellationToken);
        Assert.Equal(0L, new FileInfo(_scratch.WalPath).Length);
        Assert.Equal(500L, await reader.ReadAsync(TestSchema.Count, cancellationToken));
        Assert.DoesNotContain(logger.Entries, entry => entry.EventName == "CheckpointFailed");
    }

    [Fact]
    public async Task First_checkpoint_attempt_comes_exactly_one_interval_after_the_writer_started()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var start = new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);
        var time = new ManualTimeProvider(start);
        var logger = new RecordingLogger<StorageWriter>(time);
        using StorageWriter writer = _scratch.Writer(time, logger);

        // 間隔到達之前佇列清空了兩次
        await writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, transaction => TestSchema.Insert(transaction, "row"), cancellationToken);
        time.Advance(StorageWriter.CheckpointInterval - TimeSpan.FromMilliseconds(1));
        await writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, transaction => TestSchema.Insert(transaction, "row"), cancellationToken);
        time.Advance(TimeSpan.FromMilliseconds(1));
        await logger.WaitForAsync("CheckpointCompleted", 1).WaitAsync(StorageScratch.Timeout, cancellationToken);

        // 紀錄帶有當時的時間：提早的嘗試會多出一筆、或時間早於間隔
        LogEntry attempt = Assert.Single(logger.Entries, entry => entry.EventName.StartsWith("Checkpoint", StringComparison.Ordinal));
        Assert.Equal(start + StorageWriter.CheckpointInterval, attempt.Time);
        Assert.Equal(0L, new FileInfo(_scratch.WalPath).Length);
    }
}
