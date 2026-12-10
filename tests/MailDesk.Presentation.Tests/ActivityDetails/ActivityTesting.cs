using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sync;
using MailDesk.Presentation.ActivityDetails;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.ActivityDetails;

/// <summary>由測試決定內容的操作日誌：記下重試與放棄，內容改變時由測試引發通知。</summary>
internal sealed class FakeOperationActivity : IOperationActivity
{
    public List<ActivityBatch> Batches { get; } = [];

    public Dictionary<AccountId, int> Unfinished { get; } = [];

    public List<long> Retried { get; } = [];

    public List<long> Abandoned { get; } = [];

    /// <summary>讀取全部批次的次數。</summary>
    public int Reads { get; private set; }

    public event EventHandler? Changed;

    public ValueTask<IReadOnlyList<ActivityBatch>> GetBatchesAsync(CancellationToken cancellationToken)
    {
        Reads++;
        return ValueTask.FromResult<IReadOnlyList<ActivityBatch>>([.. Batches]);
    }

    public ValueTask<IReadOnlyList<ActivityBatch>> GetFailedBatchesAsync(ThreadId thread, CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<ActivityBatch>>(
            [.. Batches.Where(batch => batch.State == ActivityBatchState.Failed && batch.Threads.Contains(thread))]);

    public ValueTask<int> CountUnfinishedAsync(AccountId account, CancellationToken cancellationToken) =>
        ValueTask.FromResult(Unfinished.GetValueOrDefault(account));

    public ValueTask RetryAsync(long batch, CancellationToken cancellationToken)
    {
        Retried.Add(batch);
        return ValueTask.CompletedTask;
    }

    public ValueTask AbandonAsync(long batch, CancellationToken cancellationToken)
    {
        Abandoned.Add(batch);
        Batches.RemoveAll(row => row.Batch == batch);
        Raise();
        return ValueTask.CompletedTask;
    }

    /// <summary>換掉全部的批次並通知。</summary>
    public void Set(params ActivityBatch[] batches)
    {
        Batches.Clear();
        Batches.AddRange(batches);
        Raise();
    }

    public void Raise() => Changed?.Invoke(this, EventArgs.Empty);
}

internal static class Activities
{
    public static readonly DateTimeOffset Created = FixedTimeProvider.Thursday;

    public static ActivityBatch Pending(long batch, AccountId account, params long[] threads) =>
        new(batch, account, nameof(MailActionKind.Archive), threads.Length, Created, ActivityBatchState.Pending, null, false, Threads(threads));

    public static ActivityBatch Failed(
        long batch,
        AccountId account,
        string reason,
        bool canRetry,
        string action = nameof(MailActionKind.MoveToFolder),
        params long[] threads) =>
        new(
            batch,
            account,
            action,
            threads.Length,
            Created,
            ActivityBatchState.Failed,
            new ActivityError("Data", reason, null),
            canRetry,
            Threads(threads));

    public static IReadOnlyList<ThreadId> Threads(params long[] ids) => [.. ids.Select(id => new ThreadId(id))];
}

/// <summary>接好的活動明細：假的日誌與同步服務，真正的狀態列、需要處理與帳號狀態。</summary>
internal sealed class ActivityHarness : IDisposable
{
    public ActivityHarness(bool withLog = true)
    {
        Sync = Mail.Sync(SyncService, StatusBar);
        ViewModel = new ActivityViewModel(
            withLog ? Log : null,
            Directory,
            Sync,
            StatusBar,
            Attention,
            Time,
            new InlineSynchronizationContext(),
            Failures.Add)
        {
            ShowUnavailableReason = Reasons.Add,
            Threads = ThreadReader,
        };
    }

    public FakeOperationActivity Log { get; } = new();

    /// <summary>討論串的內容；沒有放進去的討論串視為已經不存在。</summary>
    public FakeThreadReader ThreadReader { get; } = new();

    public FakeDirectory Directory { get; } = new();

    public FakeMailSyncService SyncService { get; } = new();

    public StatusBarService StatusBar { get; } = new();

    public AttentionService Attention { get; } = new();

    public FixedTimeProvider Time { get; } = new(FixedTimeProvider.Thursday);

    public SyncStatusViewModel Sync { get; }

    public ActivityViewModel ViewModel { get; }

    public List<Exception> Failures { get; } = [];

    public List<string> Reasons { get; } = [];

    /// <summary>所有列，依顯示的順序。</summary>
    public IReadOnlyList<ActivityBatchViewModel> Rows => [.. ViewModel.Groups.SelectMany(group => group.Items)];

    public Task ActivateAsync() => ViewModel.ActivateAsync(TestContext.Current.CancellationToken);

    /// <summary>換掉日誌的內容並等重新讀取完成。</summary>
    public Task SetAsync(params ActivityBatch[] batches)
    {
        Log.Set(batches);
        return ViewModel.CurrentLoad;
    }

    public Task PublishAsync(AccountId account, AccountSyncState state)
    {
        SyncService.Publish(account, state);
        return ViewModel.CurrentLoad;
    }

    public void Dispose()
    {
        ViewModel.Dispose();
        Sync.Dispose();
    }
}
