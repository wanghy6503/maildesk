using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.Storage;

namespace MailDesk.Infrastructure.LocalArchive;

/// <summary>
/// 活動明細加上本機封存的上傳：操作日誌的批次之外，每個有還沒結束或失敗的上傳的要求是一列（動作名稱是上傳），
/// 狀態列的等待送出也計入還沒結束的上傳；重試與放棄依批次識別碼交給上傳或操作日誌。
/// </summary>
/// <remarks>
/// 上傳要求的批次識別碼是要求識別碼的負數，操作日誌的批次一律是正數，所以兩者不重疊。上傳的列沒有受影響的討論串
/// （來源在本機封存、目的帳號中還沒有這些郵件），「顯示郵件」因此不做任何事。閱讀區的行內通知只看操作日誌。
/// </remarks>
public sealed class ArchiveUploadActivity : IOperationActivity, IDisposable
{
    private readonly IOperationActivity _operations;
    private readonly IStorageReader _reader;
    private readonly IStorageWriter _writer;
    private readonly ArchiveUploadStore _store;
    private readonly ArchiveUploadWorkSource _source;

    /// <param name="operations">操作日誌的活動明細；釋放這個物件時一併釋放它。</param>
    /// <param name="reader">唯讀的資料庫讀取。</param>
    /// <param name="writer">寫入者；重試與放棄以互動優先級、本機操作的來源寫入。</param>
    /// <param name="store">上傳的狀態機。</param>
    /// <param name="source">上傳工作的來源：重試之後喚醒目的帳號的工作，上傳的改變以它通知。</param>
    public ArchiveUploadActivity(IOperationActivity operations, IStorageReader reader, IStorageWriter writer, ArchiveUploadStore store, ArchiveUploadWorkSource source)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(source);
        _operations = operations;
        _reader = reader;
        _writer = writer;
        _store = store;
        _source = source;
    }

    /// <inheritdoc />
    public event EventHandler? Changed
    {
        add
        {
            _operations.Changed += value;
            _source.Changed += value;
        }

        remove
        {
            _operations.Changed -= value;
            _source.Changed -= value;
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ActivityBatch>> GetBatchesAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<ActivityBatch> operations = await _operations.GetBatchesAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlyList<ActivityBatch> uploads = await _reader.ReadAsync(ArchiveUploadStore.ReadActivity, cancellationToken).ConfigureAwait(false);
        return uploads.Count == 0 ? operations : [.. operations, .. uploads];
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<ActivityBatch>> GetFailedBatchesAsync(ThreadId thread, CancellationToken cancellationToken) =>
        _operations.GetFailedBatchesAsync(thread, cancellationToken);

    /// <inheritdoc />
    public async ValueTask<int> CountUnfinishedAsync(AccountId account, CancellationToken cancellationToken)
    {
        int operations = await _operations.CountUnfinishedAsync(account, cancellationToken).ConfigureAwait(false);
        int uploads = await _reader.ReadAsync((connection, transaction) => ArchiveUploadStore.CountUnfinished(connection, transaction, account), cancellationToken).ConfigureAwait(false);
        return operations + uploads;
    }

    /// <inheritdoc />
    public async ValueTask RetryAsync(long batch, CancellationToken cancellationToken)
    {
        if (batch >= 0)
        {
            await _operations.RetryAsync(batch, cancellationToken).ConfigureAwait(false);
            return;
        }

        AccountId? account = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction => ArchiveUploadStore.Retry(transaction, -batch),
            cancellationToken).ConfigureAwait(false);
        if (account is { } destination)
        {
            _source.NotifyChanged();
            _source.Wake(destination);
        }
    }

    /// <inheritdoc />
    public async ValueTask AbandonAsync(long batch, CancellationToken cancellationToken)
    {
        if (batch >= 0)
        {
            await _operations.AbandonAsync(batch, cancellationToken).ConfigureAwait(false);
            return;
        }

        int cancelled = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction => _store.Cancel(transaction, -batch),
            cancellationToken).ConfigureAwait(false);
        if (cancelled > 0)
        {
            _source.NotifyChanged();
        }
    }

    public void Dispose() => (_operations as IDisposable)?.Dispose();
}
