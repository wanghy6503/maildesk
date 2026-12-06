using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Storage.Operations;

/// <summary>
/// 活動明細、需要處理與狀態列看到的操作日誌。讀取走唯讀連線；重試與放棄是互動優先級、
/// 來源為本機操作的寫入交易，同步執行者因此會被那次提交喚醒並接著送出。
/// </summary>
/// <remarks>
/// <see cref="Changed"/> 來自變更集的訂閱：操作的建立、狀態轉換與繫結都會讓目標郵件重算，
/// 所以任何動到郵件的提交都可能改變這裡讀到的內容。事件在寫入者的執行緒上引發，
/// 訂閱者自行轉到介面執行緒並合併。
/// </remarks>
public sealed partial class OperationActivity : IOperationActivity, IDisposable
{
    private readonly IStorageWriter _writer;
    private readonly IOperationReader _reader;
    private readonly OperationLog _log;
    private readonly ILogger<OperationActivity> _logger;
    private readonly IDisposable _subscription;

    /// <param name="writer">寫入者；重試與放棄各是一個互動優先級的寫入請求。</param>
    /// <param name="reader">操作日誌的唯讀讀取。</param>
    /// <param name="log">操作日誌的寫入端。</param>
    /// <param name="changes">變更集的訂閱；動到郵件的提交引發 <see cref="Changed"/>。</param>
    /// <param name="logger">記錄重試與放棄的結果，不含位址與主旨。</param>
    public OperationActivity(
        IStorageWriter writer,
        IOperationReader reader,
        OperationLog log,
        IChangeSetFeed changes,
        ILogger<OperationActivity> logger)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(logger);
        _writer = writer;
        _reader = reader;
        _log = log;
        _logger = logger;
        _subscription = changes.Subscribe(OnChanged);
    }

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ActivityBatch>> GetBatchesAsync(CancellationToken cancellationToken) =>
        Project(await _reader.GetOpenBatchesAsync(cancellationToken).ConfigureAwait(false));

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ActivityBatch>> GetFailedBatchesAsync(ThreadId thread, CancellationToken cancellationToken) =>
        Project(await _reader.GetFailedBatchesAsync(thread, cancellationToken).ConfigureAwait(false));

    /// <inheritdoc />
    public ValueTask<int> CountUnfinishedAsync(AccountId account, CancellationToken cancellationToken) =>
        _reader.CountUnfinishedAsync(account, cancellationToken);

    /// <inheritdoc />
    public async ValueTask RetryAsync(long batch, CancellationToken cancellationToken)
    {
        IReadOnlyList<long> retried = await _writer
            .ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, t => _log.RetryBatch(t, batch), cancellationToken)
            .ConfigureAwait(false);
        LogRetried(batch, retried.Count);
        Raise();
    }

    /// <inheritdoc />
    public async ValueTask AbandonAsync(long batch, CancellationToken cancellationToken)
    {
        int cancelled = await _writer
            .ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, t => _log.AbandonBatch(t, batch), cancellationToken)
            .ConfigureAwait(false);
        LogAbandoned(batch, cancelled);
        Raise();
    }

    public void Dispose() => _subscription.Dispose();

    /// <summary>
    /// 一列的狀態：這個帳號中有任何失敗的操作就是失敗，否則是等待中（讀到的操作都還沒結束）。
    /// </summary>
    private static ActivityBatchState StateOf(IReadOnlyList<LoggedOperation> operations) =>
        operations.Any(operation => operation.State == OperationState.Failed) ? ActivityBatchState.Failed : ActivityBatchState.Pending;

    /// <summary>
    /// 這個帳號中最後一次的錯誤：失敗的操作優先（那是使用者要處理的原因），同樣狀態時取最晚建立的那一個；
    /// 沒有任何操作記下錯誤時為 <see langword="null"/>。
    /// </summary>
    private static ActivityError? LastErrorOf(IReadOnlyList<LoggedOperation> operations)
    {
        LoggedOperation? latest = operations
            .Where(operation => operation.Error is not null)
            .OrderBy(operation => operation.State == OperationState.Failed ? 1 : 0)
            .ThenBy(operation => operation.Id)
            .LastOrDefault();
        return latest?.Error is { } error ? new ActivityError(error.Category, error.Reason, error.Code) : null;
    }

    /// <summary>
    /// 重試是否可用：這個帳號中至少有一個失敗的操作可以重試。有些可以、有些不行時仍然提供重試，
    /// 日誌只讓可以重試的回到等待中，不能重試的維持失敗並留在活動明細裡。
    /// </summary>
    private static bool CanRetryAny(IReadOnlyList<LoggedOperation> operations) =>
        operations.Any(operation => operation.State == OperationState.Failed && OperationLog.CanRetry(operation));

    private static IReadOnlyList<ActivityBatch> Project(IReadOnlyList<OpenAccountBatch> rows) =>
    [
        .. rows.Select(row => new ActivityBatch(
            row.Batch.Id,
            row.Account,
            row.Batch.Action,
            row.Batch.ThreadCount,
            row.Batch.CreatedAt,
            StateOf(row.Batch.Operations),
            LastErrorOf(row.Batch.Operations),
            CanRetryAny(row.Batch.Operations),
            row.Threads)
        {
            RuleName = row.Batch.RuleName,
        }),
    ];

    private void OnChanged(ChangeSet changes)
    {
        if (changes.Messages.Count > 0)
        {
            Raise();
        }
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);

    [LoggerMessage(Level = LogLevel.Information, Message = "Retried batch {Batch}: {Operations} operation(s) are pending again")]
    private partial void LogRetried(long batch, int operations);

    [LoggerMessage(Level = LogLevel.Information, Message = "Abandoned batch {Batch}: cancelled {Operations} operation(s)")]
    private partial void LogAbandoned(long batch, int operations);
}
