using System.Threading.Channels;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Lists;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Storage.Lists;

/// <summary>
/// 以真正的寫入者與讀取端執行的即時查詢：變更集在寫入者的執行緒上只排程、不讀取；世代；
/// 釋放時丟棄進行中的結果；載入更多與重新查詢依序執行，結果依發生的順序送達。
/// 時間只在測試推進時前進，讀取以 <see cref="ProbeReader"/> 擋住以決定交錯的順序，不依賴睡眠。
/// </summary>
public sealed class LiveQueryConcurrencyTests : IDisposable
{
    private const string WriterThreadName = "MailDesk storage writer";

    private readonly StorageScratch _scratch = new StorageScratch().WithDatabase(StorageSchema.Migrations);
    private readonly ManualTimeProvider _time = new(MailFixture.Start);
    private readonly MailStore _store;
    private readonly StorageWriter _writer;
    private readonly StorageReader _reader;
    private readonly ProbeReader _probe;
    private readonly ThreadListSource _source;
    private AccountId _account;
    private FolderId _inbox;
    private long _uid;

    public LiveQueryConcurrencyTests()
    {
        _store = new MailStore(_time);
        _writer = _scratch.Writer(_time, participants: _store);
        _reader = _scratch.Reader();
        _probe = new ProbeReader(_reader);
        _source = new ThreadListSource(_probe, _writer, _time, NullLogger<ThreadListSource>.Instance);
    }

    private static MailboxView Inbox => new(MailboxViewKind.UnifiedInbox);

    public void Dispose()
    {
        _writer.Dispose();
        _reader.Dispose();
        _scratch.Dispose();
    }

    [Fact]
    public async Task Change_sets_are_only_scheduled_on_the_writer_thread_and_the_change_is_raised_elsewhere_after_the_quiet_period()
    {
        await SetUpAsync();
        using IThreadListQuery query = _source.Open(Inbox);
        Recorder recorder = new(query);
        await LoadAsync(query, 10);
        int reads = _probe.Reads;

        StoredMessage t10 = await DeliverAsync("t10", 10);
        _time.Advance(TimeSpan.FromMilliseconds(49));
        Assert.Equal(reads, _probe.Reads);

        _time.Advance(TimeSpan.FromMilliseconds(1));
        (ThreadListChange change, string? thread) = await recorder.NextAsync();

        Assert.Equal([t10.Thread], change.Added.Select(i => i.Id));
        Assert.NotEqual(WriterThreadName, thread);
        Assert.Equal(reads + 1, _probe.Reads);
    }

    [Fact]
    public async Task Each_open_gets_a_larger_generation_that_tags_its_pages_and_changes()
    {
        await SetUpAsync();
        using IThreadListQuery first = _source.Open(Inbox);
        using IThreadListQuery second = _source.Open(Inbox);
        Recorder firstChanges = new(first);
        Recorder secondChanges = new(second);

        ThreadListPage firstPage = await LoadAsync(first, 10);
        ThreadListPage secondPage = await LoadAsync(second, 10);
        await DeliverAsync("t10", 10);
        _time.Advance(TimeSpan.FromMilliseconds(50));

        Assert.True(second.Generation > first.Generation);
        Assert.Equal(first.Generation, firstPage.Generation);
        Assert.Equal(second.Generation, secondPage.Generation);
        Assert.Equal(first.Generation, (await firstChanges.NextAsync()).Change.Generation);
        Assert.Equal(second.Generation, (await secondChanges.NextAsync()).Change.Generation);
    }

    [Fact]
    public async Task A_requery_that_finishes_after_the_query_is_disposed_raises_nothing()
    {
        await SetUpAsync();
        IThreadListQuery query = _source.Open(Inbox);
        Recorder recorder = new(query);
        await LoadAsync(query, 10);

        _probe.Holding = true;
        await DeliverAsync("t10", 10);
        _time.Advance(TimeSpan.FromMilliseconds(50));
        await _probe.WaitForHeldAsync();
        query.Dispose();
        await _probe.ReleaseAsync();

        Assert.False(recorder.TryNext(out _));
    }

    [Fact]
    public async Task A_load_in_flight_when_the_query_is_disposed_ends_as_canceled()
    {
        await SetUpAsync();
        await DeliverAsync("t10", 10);
        IThreadListQuery query = _source.Open(Inbox);

        _probe.Holding = true;
        Task<ThreadListPage> load = query.LoadMoreAsync(10, TestContext.Current.CancellationToken).AsTask();
        await _probe.WaitForHeldAsync();
        query.Dispose();
        await _probe.ReleaseAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => load);
    }

    [Fact]
    public async Task A_requery_due_while_loading_more_runs_after_the_load_and_both_compose_into_the_current_list()
    {
        await SetUpAsync();
        StoredMessage t10 = await DeliverAsync("t10", 10);
        StoredMessage t20 = await DeliverAsync("t20", 20);
        StoredMessage t30 = await DeliverAsync("t30", 30);
        StoredMessage t40 = await DeliverAsync("t40", 40);
        using IThreadListQuery query = _source.Open(Inbox);
        Recorder recorder = new(query);
        var mirror = new ListMirror();
        mirror.Append(await LoadAsync(query, 2));

        _probe.Holding = true;
        Task<ThreadListPage> load = query.LoadMoreAsync(1, TestContext.Current.CancellationToken).AsTask();
        await _probe.WaitForHeldAsync();
        StoredMessage t50 = await DeliverAsync("t50", 50);
        StoredMessage t25 = await DeliverAsync("t25", 25);
        _time.Advance(TimeSpan.FromMilliseconds(50));

        // 載入的讀取先放行：結果在重新查詢開始之前就已交出
        await _probe.ReleaseAsync();
        Assert.True(load.IsCompleted);
        ThreadListPage page = await load;
        Assert.Equal([t25.Thread], page.Items.Select(i => i.Id));
        await _probe.WaitForHeldAsync();
        Assert.False(recorder.TryNext(out _));

        _probe.Holding = false;
        await _probe.ReleaseAsync();
        Assert.True(recorder.TryNext(out ThreadListChange? change));
        Assert.Equal([t50.Thread], change!.Added.Select(i => i.Id));
        Assert.Equal([t50.Thread, t40.Thread, t30.Thread, t25.Thread], change.Order);

        mirror.Append(page);
        mirror.Apply(change);
        Assert.Equal([t50.Thread, t40.Thread, t30.Thread, t25.Thread], mirror.Ids);
        Assert.True(mirror.HasMore);
        Assert.Equal([t20.Thread, t10.Thread], (await LoadAsync(query, 10)).Items.Select(i => i.Id));
    }

    [Fact]
    public async Task A_load_requested_during_a_requery_waits_for_its_change_and_continues_from_the_boundary()
    {
        await SetUpAsync();
        StoredMessage t10 = await DeliverAsync("t10", 10);
        StoredMessage t20 = await DeliverAsync("t20", 20);
        StoredMessage t30 = await DeliverAsync("t30", 30);
        StoredMessage t40 = await DeliverAsync("t40", 40);
        using IThreadListQuery query = _source.Open(Inbox);
        Task<ThreadListPage>? load = null;
        bool loadDoneWhenChanged = true;
        query.Changed += (_, _) => loadDoneWhenChanged = load!.IsCompleted;
        Recorder recorder = new(query);
        var mirror = new ListMirror();
        mirror.Append(await LoadAsync(query, 2));

        _probe.Holding = true;
        StoredMessage t50 = await DeliverAsync("t50", 50);
        _time.Advance(TimeSpan.FromMilliseconds(50));
        await _probe.WaitForHeldAsync();
        load = query.LoadMoreAsync(2, TestContext.Current.CancellationToken).AsTask();
        _probe.Holding = false;
        await _probe.ReleaseAsync();

        Assert.True(recorder.TryNext(out ThreadListChange? change));
        Assert.False(loadDoneWhenChanged);
        Assert.Equal([t50.Thread, t40.Thread, t30.Thread], change!.Order);
        ThreadListPage page = await load.WaitAsync(StorageScratch.Timeout, TestContext.Current.CancellationToken);
        Assert.Equal([t20.Thread, t10.Thread], page.Items.Select(i => i.Id));
        Assert.False(page.HasMore);

        mirror.Apply(change);
        mirror.Append(page);
        Assert.Equal([t50.Thread, t40.Thread, t30.Thread, t20.Thread, t10.Thread], mirror.Ids);
    }

    private async Task SetUpAsync() =>
        (_account, _inbox) = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.Sync,
            t =>
            {
                AccountId account = _store.AddAccount(t, new NewAccount("me@example.com", "Me", AccountProvider.Imap));
                return (account, _store.UpsertCollection(t, account, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox));
            },
            TestContext.Current.CancellationToken);

    private Task<StoredMessage> DeliverAsync(string name, int minute)
    {
        long uid = ++_uid;
        return _writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            t =>
            {
                StoredMessage stored = _store.WriteMessage(t, _account, TestMail.Message($"<{name}@test>", subject: name, date: ListFixture.At(minute), received: ListFixture.At(minute)));
                _store.UpsertPlacement(t, stored.Id, _inbox, 1, uid, PlacementFlagSet.Seen);
                return stored;
            },
            TestContext.Current.CancellationToken);
    }

    /// <summary>載入更多；有上限地等待，讀取被誤擋住時測試失敗而不是卡住。</summary>
    private static Task<ThreadListPage> LoadAsync(IThreadListQuery query, int count) =>
        query.LoadMoreAsync(count, TestContext.Current.CancellationToken).AsTask().WaitAsync(StorageScratch.Timeout, TestContext.Current.CancellationToken);

    /// <summary>記錄查詢引發的變動與引發時的執行緒名稱。</summary>
    private sealed class Recorder
    {
        private readonly Channel<(ThreadListChange Change, string? Thread)> _changes = Channel.CreateUnbounded<(ThreadListChange, string?)>();

        public Recorder(IThreadListQuery query) =>
            query.Changed += (_, change) => _changes.Writer.TryWrite((change, Thread.CurrentThread.Name));

        public async Task<(ThreadListChange Change, string? Thread)> NextAsync() =>
            await _changes.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(StorageScratch.Timeout, TestContext.Current.CancellationToken);

        public bool TryNext(out ThreadListChange? change)
        {
            bool found = _changes.Reader.TryRead(out (ThreadListChange Change, string? Thread) item);
            change = found ? item.Change : null;
            return found;
        }
    }
}
