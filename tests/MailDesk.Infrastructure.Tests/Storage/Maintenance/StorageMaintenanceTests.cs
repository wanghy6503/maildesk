using System.Text;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Maintenance;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Storage.Maintenance;

/// <summary>
/// 背景維護：啟動後的內容清理與快取回收（含刪除不再被參照的內容檔案與批次上限）、不再清除孤兒，
/// 以及每小時的排程、停止與失敗後繼續。
/// </summary>
public sealed class StorageMaintenanceTests : IDisposable
{
    private readonly MailFixture _mail = new();
    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));
    private readonly string _contentDirectory;

    // 上一次執行寫入的內容：本次執行的內容檔案區不知道它們，清理與回收才可以刪除
    private readonly ContentStore _earlierRun;
    private readonly ContentStore _content;
    private readonly IContentReferenceSource[] _sources = [new MessagePartContentSource(), new RawMessageContentSource()];
    private AccountId _account;
    private FolderId _inbox;
    private long _uid;

    public StorageMaintenanceTests()
    {
        Directory.CreateDirectory(_scratch);
        _contentDirectory = ProfileLayout.Resolve(_scratch).ContentDirectory;
        _earlierRun = new ContentStore(_contentDirectory, NullLogger<ContentStore>.Instance);
        _content = new ContentStore(_contentDirectory, NullLogger<ContentStore>.Instance);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private MailStore Store => _mail.Store;

    public void Dispose()
    {
        _mail.Dispose();
        Directory.Delete(_scratch, recursive: true);
    }

    [Fact]
    public async Task Cleanup_deletes_temporary_files_and_unreferenced_files_from_before_the_start_and_keeps_referenced_ones()
    {
        await SetUpAsync();
        StoredMessage message = await DeliverAsync("kept", MailFixture.Start);
        StoredContent referenced = await WriteBodyAsync(message, "referenced");
        StoredContent unreferenced = await _earlierRun.WriteAsync(Encoding.UTF8.GetBytes("unreferenced"), Token);
        string temporary = Path.Combine(_contentDirectory, "tmp", "left-over");
        await File.WriteAllTextAsync(temporary, "partial", Token);
        Age(referenced, unreferenced);

        ContentCleanupResult result = await Maintenance().CleanUpContentAsync(Token);

        Assert.Equal(2, result.DeletedFiles);
        Assert.True(File.Exists(PathOf(referenced.Hash)));
        Assert.False(File.Exists(PathOf(unreferenced.Hash)));
        Assert.False(File.Exists(temporary));
    }

    [Fact]
    public async Task Collection_no_longer_purges_orphans_because_the_sync_actor_purges_them_per_account()
    {
        await SetUpAsync();
        StoredMessage message = await DeliverAsync("orphan", MailFixture.Start);
        StoredContent body = await WriteBodyAsync(message, "body of an orphan");
        await _mail.WriteAsync(t => Store.RemovePlacement(t, _inbox, 1, _uid));
        StorageMaintenance maintenance = Maintenance();

        // 搬移到一個一直同步失敗的資料夾的郵件也是這樣的孤兒：背景維護不能在它被看到之前清除它
        _mail.Time.Advance(TimeSpan.FromDays(30));
        Assert.Equal(new CollectionResult(EvictedMessages: 0, DeletedFiles: 0), await maintenance.CollectAsync(Token));

        Assert.True(File.Exists(PathOf(body.Hash)));
        Assert.Equal(message.Id.Value, _mail.Scalar<long>("SELECT id FROM message WHERE orphaned_at IS NOT NULL"));
    }

    [Fact]
    public async Task Collection_evicts_the_content_of_old_messages_fetched_long_ago_and_keeps_recent_ones()
    {
        await SetUpAsync();
        StoredMessage old = await DeliverAsync("old", MailFixture.Start.AddDays(-100));
        StoredMessage recent = await DeliverAsync("recent", MailFixture.Start.AddDays(-10));
        StoredContent oldBody = await WriteBodyAsync(old, "old body");
        StoredContent recentBody = await WriteBodyAsync(recent, "recent body");
        StorageMaintenance maintenance = Maintenance();

        // 內容是剛抓取的：抓取未滿 14 天不回收
        Assert.Equal(new CollectionResult(0, 0), await maintenance.CollectAsync(Token));

        _mail.Time.Advance(TimeSpan.FromDays(15));
        Assert.Equal(new CollectionResult(EvictedMessages: 1, DeletedFiles: 1), await maintenance.CollectAsync(Token));

        Assert.False(File.Exists(PathOf(oldBody.Hash)));
        Assert.True(File.Exists(PathOf(recentBody.Hash)));
        Assert.Equal(0, _mail.Scalar<long>("SELECT download_state FROM message WHERE id = @id", new { id = old.Id.Value }));
        Assert.Equal(1, _mail.Scalar<long>("SELECT download_state FROM message WHERE id = @id", new { id = recent.Id.Value }));
    }

    [Fact]
    public async Task Collection_handles_at_most_fifty_messages_per_transaction_at_background_priority()
    {
        await SetUpAsync();
        DateTimeOffset received = MailFixture.Start.AddDays(-100);
        await _mail.WriteAsync(t =>
        {
            for (int index = 0; index < 120; index++)
            {
                StoredMessage stored = Store.WriteMessage(
                    t,
                    _account,
                    TestMail.Message($"<bulk{index}@test>", subject: $"bulk {index}", date: received, received: received, parts: [new MessagePart("1", "text/plain", PartRole.Body)]));
                Store.UpsertPlacement(t, stored.Id, _inbox, 1, ++_uid, PlacementFlagSet.Seen);
                Store.WritePartContent(t, stored.Id, "1", TestMail.Hash(index), 10);
            }
        });
        _mail.Time.Advance(TimeSpan.FromDays(15));
        var writes = new RecordingWriter(_mail.Storage);
        int published = _mail.Storage.Published.Count;

        CollectionResult result = await Maintenance(writes).CollectAsync(Token);

        Assert.Equal(120, result.EvictedMessages);
        Assert.Equal([50, 50, 20], _mail.Storage.Published.Skip(published).Select(set => set.Messages.Count));
        Assert.All(writes.Requests, request => Assert.Equal((WritePriority.Background, ChangeOrigin.Maintenance), request));
    }

    [Fact]
    public async Task The_service_cleans_up_once_and_then_collects_every_hour_until_it_is_stopped()
    {
        await SetUpAsync();
        string temporary = Path.Combine(_contentDirectory, "tmp", "left-over");
        Directory.CreateDirectory(Path.GetDirectoryName(temporary)!);
        await File.WriteAllTextAsync(temporary, "partial", Token);
        var time = new ManualTimeProvider(MailFixture.Start);
        var logger = new RecordingLogger<StorageMaintenance>();
        using var maintenance = new StorageMaintenance(_mail.Storage, _mail.Storage, Store, new OperationLog(time), _content, _sources, time, logger);

        await maintenance.StartAsync(Token);
        await logger.WaitForAsync("CollectionCompleted", 1).WaitAsync(StorageScratch.Timeout, Token);
        Assert.False(File.Exists(temporary));

        // 不到一小時不再執行
        await Task.Delay(200, Token);
        time.Advance(StorageMaintenance.Interval - TimeSpan.FromMinutes(1));
        await Task.Delay(200, Token);
        Assert.Single(logger.Entries, entry => entry.EventName == "CollectionCompleted");

        await AdvanceUntilAsync(time, logger.WaitForAsync("CollectionCompleted", 2));

        Task stopped = maintenance.StopAsync(Token);
        await stopped.WaitAsync(StorageScratch.Timeout, Token);
        Assert.DoesNotContain(logger.Entries, entry => entry.Level >= Microsoft.Extensions.Logging.LogLevel.Error);
    }

    [Fact]
    public async Task A_failed_collection_is_only_logged_and_the_next_scheduled_run_still_happens()
    {
        await SetUpAsync();
        var time = new ManualTimeProvider(MailFixture.Start);
        var logger = new RecordingLogger<StorageMaintenance>();
        var writer = new RecordingWriter(_mail.Storage) { FailFirst = true };
        using var maintenance = new StorageMaintenance(writer, _mail.Storage, Store, new OperationLog(time), _content, _sources, time, logger);

        await maintenance.StartAsync(Token);
        await logger.WaitForAsync("CollectionFailed", 1).WaitAsync(StorageScratch.Timeout, Token);
        await AdvanceUntilAsync(time, logger.WaitForAsync("CollectionCompleted", 1));

        await maintenance.StopAsync(Token).WaitAsync(StorageScratch.Timeout, Token);
        Assert.Single(logger.Entries, entry => entry.EventName == "CollectionFailed");
    }

    /// <summary>
    /// 推進一個間隔直到 <paramref name="reached"/> 完成。服務在背景排定下一次執行，
    /// 推進可能早於它建立計時器，所以重複推進；多出的推進最多讓服務多執行幾次，不影響「至少執行」的判斷。
    /// </summary>
    private static async Task AdvanceUntilAsync(ManualTimeProvider time, Task reached)
    {
        DateTime deadline = DateTime.UtcNow + StorageScratch.Timeout;
        while (!reached.IsCompleted)
        {
            Assert.True(DateTime.UtcNow < deadline, "The scheduled run did not happen.");
            time.Advance(StorageMaintenance.Interval);
            await Task.WhenAny(reached, Task.Delay(50, Token));
        }

        await reached;
    }

    private StorageMaintenance Maintenance(IStorageWriter? writer = null) =>
        new(writer ?? _mail.Storage, _mail.Storage, Store, new OperationLog(_mail.Time), _content, _sources, _mail.Time, NullLogger<StorageMaintenance>.Instance);

    private string PathOf(ContentHash hash) => Path.Combine(_contentDirectory, hash.Value[..2], hash.Value);

    /// <summary>讓檔案看起來是在本次啟動之前建立的。</summary>
    private void Age(params StoredContent[] contents)
    {
        foreach (StoredContent content in contents)
        {
            File.SetCreationTimeUtc(PathOf(content.Hash), DateTime.UtcNow.AddHours(-1));
        }
    }

    [Fact]
    public async Task Operations_that_finished_longer_ago_than_the_retention_are_deleted_with_their_batches()
    {
        await SetUpAsync();
        StoredMessage message = await DeliverAsync("done", MailFixture.Start);
        long operation = await _mail.WriteAsync(
            t => _mail.Operations.Append(
                t,
                _mail.Operations.CreateBatch(t, "MarkRead", 1, OperationSource.User),
                new PlannedOperation(
                    _account,
                    _inbox,
                    new SetFlagIntent(MailFlagKind.Seen, true),
                    [new OperationTarget(message.Id, new ConfirmedCopy(_inbox, 1, (uint)_uid)) { Previous = false }])),
            ChangeOrigin.LocalAction);
        await _mail.WriteAsync(t => _mail.Operations.Complete(t, operation), ChangeOrigin.LocalAction);

        Assert.Equal(0, await Maintenance().PurgeOperationsAsync(Token));

        _mail.Time.Advance(StorageMaintenance.OperationRetention + TimeSpan.FromMinutes(1));
        Assert.Equal(1, await Maintenance().PurgeOperationsAsync(Token));

        Assert.Empty(_mail.Query<long>("SELECT id FROM operation"));
        Assert.Empty(_mail.Query<long>("SELECT id FROM operation_batch"));
    }

    private async Task SetUpAsync()
    {
        _account = await _mail.AddAccountAsync();
        _inbox = await _mail.CollectionAsync(_account, "INBOX", CollectionRole.Inbox);
    }

    private Task<StoredMessage> DeliverAsync(string name, DateTimeOffset received) =>
        _mail.DeliverAsync(
            _account,
            _inbox,
            TestMail.Message($"<{name}@test>", subject: name, date: received, received: received, parts: [new MessagePart("1", "text/plain", PartRole.Body)]),
            ++_uid,
            PlacementFlagSet.Seen);

    /// <summary>以上一次執行的內容檔案區寫入內文，再由交易參照它。</summary>
    private async Task<StoredContent> WriteBodyAsync(StoredMessage message, string text)
    {
        StoredContent stored = await _earlierRun.WriteAsync(Encoding.UTF8.GetBytes(text), Token);
        await _mail.WriteAsync(t => Store.WritePartContent(t, message.Id, "1", stored.Hash.Value, stored.Length));
        return stored;
    }

    /// <summary>記錄寫入請求的優先級與來源；可以讓第一個請求失敗。</summary>
    private sealed class RecordingWriter(IStorageWriter inner) : IStorageWriter
    {
        private readonly Lock _gate = new();
        private readonly List<(WritePriority, ChangeOrigin)> _requests = [];

        public bool FailFirst { get; init; }

        public IReadOnlyList<(WritePriority Priority, ChangeOrigin Origin)> Requests
        {
            get
            {
                lock (_gate)
                {
                    return [.. _requests];
                }
            }
        }

        public Task<T> ExecuteAsync<T>(WritePriority priority, ChangeOrigin origin, Func<IWriteTransaction, T> work, CancellationToken cancellationToken = default)
        {
            bool fail;
            lock (_gate)
            {
                _requests.Add((priority, origin));
                fail = FailFirst && _requests.Count == 1;
            }

            return fail
                ? Task.FromException<T>(new InvalidOperationException("The first write fails on purpose."))
                : inner.ExecuteAsync(priority, origin, work, cancellationToken);
        }
    }
}
