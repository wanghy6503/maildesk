using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace MailDesk.Infrastructure.Tests.Storage.Core;

/// <summary>
/// 單一寫入者的行為：一條專用執行緒、依優先級與提交順序、每個請求一個交易、失敗時回復、
/// 開始前可以取消、依序發布變更集、處理常式的例外隔離，以及釋放時把排入的請求執行完畢。
/// </summary>
public sealed class StorageWriterTests : IDisposable
{
    private readonly StorageScratch _scratch = new StorageScratch().WithDatabase();

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public async Task Requests_of_one_priority_run_one_at_a_time_in_submission_order_on_a_dedicated_thread()
    {
        using StorageWriter writer = _scratch.Writer();
        var threads = new HashSet<int>();
        int running = 0;
        int overlaps = 0;

        Task[] requests = [.. Enumerable.Range(0, 40).Select(index => writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, transaction =>
        {
            if (Interlocked.Increment(ref running) > 1)
            {
                Interlocked.Increment(ref overlaps);
            }

            threads.Add(Environment.CurrentManagedThreadId);
            Assert.False(Thread.CurrentThread.IsThreadPoolThread);
            TestSchema.Insert(transaction, index.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Interlocked.Decrement(ref running);
        }, TestContext.Current.CancellationToken))];
        await Task.WhenAll(requests);

        List<string> values = await ReadValuesAsync();
        Assert.Equal([.. Enumerable.Range(0, 40).Select(index => index.ToString(System.Globalization.CultureInfo.InvariantCulture))], values);
        Assert.Equal(0, overlaps);
        Assert.Single(threads);
    }

    [Fact]
    public async Task Queued_requests_run_by_priority_and_then_by_submission_order()
    {
        using StorageWriter writer = _scratch.Writer();
        var gate = new Gate();
        var order = new List<string>();
        Task held = await gate.HoldAsync(writer);

        (WritePriority Priority, string Name)[] submissions =
        [
            (WritePriority.Background, "background-1"),
            (WritePriority.Sync, "sync-1"),
            (WritePriority.Interactive, "interactive-1"),
            (WritePriority.Background, "background-2"),
            (WritePriority.Interactive, "interactive-2"),
            (WritePriority.Sync, "sync-2"),
        ];
        Task[] queued = [.. submissions.Select(submission =>
            writer.ExecuteAsync(submission.Priority, ChangeOrigin.Sync, _ => order.Add(submission.Name), TestContext.Current.CancellationToken))];
        gate.Open();
        await held;
        await Task.WhenAll(queued);

        Assert.Equal(["interactive-1", "interactive-2", "sync-1", "sync-2", "background-1", "background-2"], order);
    }

    [Fact]
    public async Task Callers_resume_off_the_writer_thread()
    {
        using StorageWriter writer = _scratch.Writer();
        int writerThread = 0;
        int continuationThread = 0;

        Task<int> request = writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, _ => writerThread = Environment.CurrentManagedThreadId, TestContext.Current.CancellationToken);

        // 要求同步執行的接續動作：工作若在寫入者執行緒上完成，接續動作就會在那裡執行
        await request.ContinueWith(
            _ => continuationThread = Environment.CurrentManagedThreadId,
            TestContext.Current.CancellationToken,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        Assert.NotEqual(0, writerThread);
        Assert.NotEqual(writerThread, continuationThread);
    }

    [Fact]
    public async Task Write_transactions_hold_the_write_lock_from_the_start()
    {
        using StorageWriter writer = _scratch.Writer();
        using SqliteConnection probe = _scratch.Connections.OpenWriteConnection();
        Assert.Equal(raw.SQLITE_OK, raw.sqlite3_exec(probe.Handle, "PRAGMA busy_timeout = 0"));

        // 工作中還沒有執行任何敘述；只有 BEGIN IMMEDIATE 會在這時就持有寫入鎖定
        int result = await writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, _ => raw.sqlite3_exec(probe.Handle, "BEGIN IMMEDIATE"), TestContext.Current.CancellationToken);

        Assert.Equal(raw.SQLITE_BUSY, result);
    }

    [Fact]
    public async Task Work_that_fails_midway_is_rolled_back_and_the_caller_gets_its_exception()
    {
        var published = new List<ChangeSet>();
        using StorageWriter writer = _scratch.Writer();
        using IDisposable subscription = writer.Subscribe(published.Add);

        Task failed = writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, transaction =>
        {
            TestSchema.Insert(transaction, "first");
            transaction.Changes.AccountChanged(new AccountId(1));
            TestSchema.Insert(transaction, "second");
            throw new InvalidOperationException("boom");
        }, TestContext.Current.CancellationToken);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() => failed);
        Assert.Equal("boom", exception.Message);
        Assert.Empty(await ReadValuesAsync());
        Assert.Empty(published);

        await writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, transaction => TestSchema.Insert(transaction, "after"), TestContext.Current.CancellationToken);
        Assert.Equal(["after"], await ReadValuesAsync());
    }

    [Fact]
    public async Task Participant_that_throws_rolls_back_the_whole_transaction()
    {
        var participant = new ThrowingParticipant();
        var published = new List<ChangeSet>();
        using StorageWriter writer = _scratch.Writer(participants: participant);
        using IDisposable subscription = writer.Subscribe(published.Add);

        participant.Fail = true;
        Task failed = writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, transaction =>
        {
            TestSchema.Insert(transaction, "rejected");
            transaction.Changes.AccountChanged(new AccountId(1));
        }, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(() => failed);
        Assert.Empty(await ReadValuesAsync());
        Assert.Empty(published);

        participant.Fail = false;
        await writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, transaction => TestSchema.Insert(transaction, "accepted"), TestContext.Current.CancellationToken);
        Assert.Equal(["accepted"], await ReadValuesAsync());
    }

    [Fact]
    public async Task Request_cancelled_while_queued_completes_as_cancelled_and_never_runs()
    {
        using StorageWriter writer = _scratch.Writer();
        var gate = new Gate();
        bool ran = false;
        Task held = await gate.HoldAsync(writer);
        using var cancellation = new CancellationTokenSource();

        Task queued = writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, _ => ran = true, cancellation.Token);
        await cancellation.CancelAsync();

        // 寫入者仍被擋住時就已經以取消完成，不必等到輪到它
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
        Assert.True(queued.IsCanceled);
        gate.Open();
        await held;
        await writer.ExecuteAsync(WritePriority.Background, ChangeOrigin.Maintenance, _ => { }, TestContext.Current.CancellationToken);
        Assert.False(ran);
    }

    [Fact]
    public async Task Request_with_an_already_cancelled_token_never_runs()
    {
        using StorageWriter writer = _scratch.Writer();
        bool ran = false;

        Task request = writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, _ => ran = true, new CancellationToken(canceled: true));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        await writer.ExecuteAsync(WritePriority.Background, ChangeOrigin.Maintenance, _ => { }, TestContext.Current.CancellationToken);
        Assert.False(ran);
    }

    [Fact]
    public async Task Cancellation_after_the_request_started_does_not_interrupt_it()
    {
        using StorageWriter writer = _scratch.Writer();
        using var cancellation = new CancellationTokenSource();
        var gate = new Gate();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<string> request = writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, transaction =>
        {
            started.SetResult();
            gate.Wait();
            TestSchema.Insert(transaction, "finished");
            return "done";
        }, cancellation.Token);
        await started.Task.WaitAsync(StorageScratch.Timeout, TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        gate.Open();

        Assert.Equal("done", await request);
        Assert.Equal(["finished"], await ReadValuesAsync());
    }

    [Fact]
    public async Task Change_sets_are_numbered_from_one_in_commit_order_with_their_origin()
    {
        using StorageWriter writer = _scratch.Writer();
        var gate = new Gate();
        var executed = new List<long>();
        var published = new List<ChangeSet>();
        using IDisposable subscription = writer.Subscribe(published.Add);
        Task held = await gate.HoldAsync(writer);

        // 不同的優先級讓提交順序不同於排入的順序；序號必須跟著提交順序
        Task[] requests = [.. Enumerable.Range(1, 12).Select(index => writer.ExecuteAsync(
            (WritePriority)(index % 3),
            (ChangeOrigin)(index % 3),
            transaction =>
            {
                executed.Add(index);
                transaction.Changes.AccountChanged(new AccountId(index));
            },
            TestContext.Current.CancellationToken))];
        gate.Open();
        await held;
        await Task.WhenAll(requests);

        Assert.Equal([.. Enumerable.Range(1, 12).Select(index => (long)index)], published.Select(set => set.Sequence));
        Assert.Equal(executed, published.Select(set => set.Accounts.Single().Value));
        Assert.All(published, set => Assert.Equal((ChangeOrigin)(set.Accounts.Single().Value % 3), set.Origin));
    }

    [Fact]
    public async Task Handlers_run_on_the_writer_thread_before_the_request_completes()
    {
        using StorageWriter writer = _scratch.Writer();
        var gate = new Gate();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int writerThread = 0;
        int handlerThread = 0;
        using IDisposable subscription = writer.Subscribe(_ =>
        {
            handlerThread = Environment.CurrentManagedThreadId;
            entered.SetResult();
            gate.Wait();
        });

        Task request = writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, transaction =>
        {
            writerThread = Environment.CurrentManagedThreadId;
            transaction.Changes.AccountChanged(new AccountId(1));
        }, TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(StorageScratch.Timeout, TestContext.Current.CancellationToken);

        // 處理常式停在閘門上：請求必須還沒完成
        Assert.False(request.IsCompleted);
        gate.Open();
        await request;
        Assert.Equal(writerThread, handlerThread);
    }

    [Fact]
    public async Task Handler_exception_is_logged_and_affects_neither_other_handlers_nor_the_request()
    {
        var logger = new RecordingLogger<StorageWriter>();
        using StorageWriter writer = _scratch.Writer(logger: logger);
        var received = new List<long>();
        using IDisposable failing = writer.Subscribe(_ => throw new InvalidOperationException("handler failed"));
        using IDisposable healthy = writer.Subscribe(set => received.Add(set.Sequence));

        await writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, transaction =>
        {
            TestSchema.Insert(transaction, "kept");
            transaction.Changes.AccountChanged(new AccountId(1));
        }, TestContext.Current.CancellationToken);
        await writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, transaction => transaction.Changes.AccountChanged(new AccountId(2)), TestContext.Current.CancellationToken);

        Assert.Equal([1L, 2L], received);
        Assert.Equal(["kept"], await ReadValuesAsync());
        LogEntry[] failures = [.. logger.Entries.Where(entry => entry.EventName == "HandlerFailed")];
        Assert.Equal(2, failures.Length);
        Assert.All(failures, entry => Assert.Equal("handler failed", entry.Exception?.Message));
    }

    [Fact]
    public async Task Handler_can_unsubscribe_itself_while_it_is_running()
    {
        using StorageWriter writer = _scratch.Writer();
        var received = new List<long>();
        var others = new List<long>();
        IDisposable? self = null;
        self = writer.Subscribe(set =>
        {
            received.Add(set.Sequence);
            self!.Dispose();
        });
        using IDisposable other = writer.Subscribe(set => others.Add(set.Sequence));

        await PublishAsync(writer, 1);
        await PublishAsync(writer, 2);

        Assert.Equal([1L], received);
        Assert.Equal([1L, 2L], others);
    }

    [Fact]
    public async Task Unsubscribing_from_another_thread_while_the_handler_runs_is_safe()
    {
        using StorageWriter writer = _scratch.Writer();
        var gate = new Gate();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var received = new List<long>();
        IDisposable subscription = writer.Subscribe(set =>
        {
            received.Add(set.Sequence);
            entered.TrySetResult();
            gate.Wait();
        });

        Task first = PublishAsync(writer, 1);
        await entered.Task.WaitAsync(StorageScratch.Timeout, TestContext.Current.CancellationToken);
        subscription.Dispose();
        gate.Open();
        await first;
        await PublishAsync(writer, 2);

        Assert.Equal([1L], received);
    }

    [Fact]
    public async Task Writer_reopens_its_connection_when_a_rollback_fails_and_keeps_serving_requests()
    {
        var logger = new RecordingLogger<StorageWriter>();
        using StorageWriter writer = _scratch.Writer(logger: logger);

        // 工作關閉了連線：交易無法再回復，寫入者必須換一條新的連線
        Task broken = writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, transaction =>
        {
            TestSchema.Insert(transaction, "lost");
            transaction.Connection.Close();
            throw new InvalidOperationException("broke the connection");
        }, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(() => broken);
        await writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, transaction => TestSchema.Insert(transaction, "after"), TestContext.Current.CancellationToken);
        Assert.Equal(["after"], await ReadValuesAsync());
        Assert.Contains(logger.Entries, entry => entry.EventName == "RollbackFailed");
    }

    [Fact]
    public async Task Dispose_runs_queued_requests_then_closes_the_connection_and_rejects_new_ones()
    {
        StorageWriter writer = _scratch.Writer();
        var gate = new Gate();
        Task held = await gate.HoldAsync(writer);
        Task[] queued = [.. Enumerable.Range(0, 5).Select(index => writer.ExecuteAsync(
            WritePriority.Background,
            ChangeOrigin.Maintenance,
            transaction => TestSchema.Insert(transaction, "queued-" + index),
            TestContext.Current.CancellationToken))];

        Task disposing = Task.Run(writer.Dispose, TestContext.Current.CancellationToken);

        // 釋放開始之後的新請求一律失敗；在那之前排入的仍會執行。以「新請求被拒絕」確認釋放已經開始
        var accepted = new List<Task>();
        while (true)
        {
            Task attempt = writer.ExecuteAsync(WritePriority.Background, ChangeOrigin.Maintenance, transaction => TestSchema.Insert(transaction, "late"), TestContext.Current.CancellationToken);
            if (attempt.IsFaulted)
            {
                await Assert.ThrowsAsync<ObjectDisposedException>(() => attempt);
                break;
            }

            accepted.Add(attempt);
            await Task.Yield();
        }

        gate.Open();
        await held;
        await disposing.WaitAsync(StorageScratch.Timeout, TestContext.Current.CancellationToken);
        await Task.WhenAll(queued);
        await Task.WhenAll(accepted);

        // 寫入連線已關閉：沒有任何連線時，資料庫檔案可以被改名
        string moved = _scratch.DatabasePath + ".moved";
        File.Move(_scratch.DatabasePath, moved);
        File.Move(moved, _scratch.DatabasePath);
        using var reader = _scratch.Reader();
        List<string> values = await reader.ReadAsync(TestSchema.Values, TestContext.Current.CancellationToken);
        Assert.Equal([.. Enumerable.Range(0, 5).Select(index => "queued-" + index), .. Enumerable.Repeat("late", accepted.Count)], values);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, _ => { }, TestContext.Current.CancellationToken));
    }

    private static Task PublishAsync(StorageWriter writer, int account) =>
        writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, transaction => transaction.Changes.AccountChanged(new AccountId(account)), TestContext.Current.CancellationToken);

    private async Task<List<string>> ReadValuesAsync()
    {
        using StorageReader reader = _scratch.Reader();
        return await reader.ReadAsync(TestSchema.Values, TestContext.Current.CancellationToken);
    }

    private sealed class ThrowingParticipant : ITransactionParticipant
    {
        public bool Fail { get; set; }

        public void BeforeCommit(IWriteTransaction transaction)
        {
            if (Fail)
            {
                throw new InvalidOperationException("participant rejected the transaction");
            }
        }
    }
}
