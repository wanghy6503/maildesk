using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Storage;

namespace MailDesk.Infrastructure.Sending.SentCopy;

/// <summary>
/// 待寄匣的核對與重試副本：每個命令是一個互動優先級、來源為本機操作的寫入交易，只記下要求。
/// 交易結束後寄送的通知喚醒帳號的寄件副本工作，由它在連線時尋找或附加。
/// </summary>
public sealed class SentCopyCommands : ISentCopyCommands
{
    private readonly IStorageWriter _writer;
    private readonly SentCopyStore _store;

    /// <param name="writer">寫入者。</param>
    /// <param name="store">寄件副本的狀態機。</param>
    public SentCopyCommands(IStorageWriter writer, SentCopyStore store)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(store);
        _writer = writer;
        _store = store;
    }

    /// <inheritdoc />
    public ValueTask<SubmissionCommandResult> ReconcileAsync(SubmissionId submission, CancellationToken cancellationToken) =>
        WriteAsync(transaction => _store.RequestReconcile(transaction, submission), cancellationToken);

    /// <inheritdoc />
    public ValueTask<SubmissionCommandResult> RetryCopyAsync(SubmissionId submission, CancellationToken cancellationToken) =>
        WriteAsync(transaction => _store.RetryCopy(transaction, submission), cancellationToken);

    private async ValueTask<SubmissionCommandResult> WriteAsync(Func<IWriteTransaction, SubmissionCommandResult> work, CancellationToken cancellationToken) =>
        await _writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, work, cancellationToken).ConfigureAwait(false);
}
