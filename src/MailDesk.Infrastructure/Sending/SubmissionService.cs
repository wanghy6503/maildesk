using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Storage;

namespace MailDesk.Infrastructure.Sending;

/// <summary>
/// 寄送的入口：待寄匣與寄送介面的命令（<see cref="ISubmissionCommands"/>），以及寄送工作者、寄件副本的核對與啟動流程
/// 使用的提交生命週期。每個寫入是一個互動優先級、來源為本機操作的交易，轉換的規則與寫入都在 <see cref="SubmissionStore"/>。
/// 所有方法都可以從任何執行緒呼叫。
/// </summary>
public sealed class SubmissionService : ISubmissionCommands
{
    private const string StartableSql =
        $"""
        SELECT s.id FROM submission s JOIN account a ON a.id = s.account_id
        WHERE s.account_id = @account AND {SubmissionStore.StartableCondition}
        ORDER BY s.id
        """;

    private const string NextAttemptSql =
        $"""
        SELECT min(s.next_attempt_at) FROM submission s JOIN account a ON a.id = s.account_id
        WHERE s.account_id = @account AND s.state = '{SubmissionSql.Queued}' AND s.next_attempt_at > @now
          AND a.enabled = 1 AND a.sending_paused = 0
        """;

    private readonly IStorageWriter _writer;
    private readonly IStorageReader _reader;
    private readonly SubmissionStore _store;
    private readonly TimeProvider _time;

    /// <param name="writer">寫入者。</param>
    /// <param name="reader">唯讀的資料庫讀取；列出可以開始提交的寄送。</param>
    /// <param name="store">寄送的狀態機。</param>
    /// <param name="timeProvider">判斷下次嘗試的時間是否已到。</param>
    public SubmissionService(IStorageWriter writer, IStorageReader reader, SubmissionStore store, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _writer = writer;
        _reader = reader;
        _store = store;
        _time = timeProvider;
    }

    /// <inheritdoc />
    public ValueTask<SubmissionCommandResult> SendNowAsync(SubmissionId submission, CancellationToken cancellationToken) =>
        WriteAsync(transaction => _store.SendNow(transaction, submission), cancellationToken);

    /// <inheritdoc />
    public ValueTask<SubmissionCommandResult> ReturnToDraftAsync(SubmissionId submission, CancellationToken cancellationToken) =>
        WriteAsync(transaction => _store.ReturnToDraft(transaction, submission), cancellationToken);

    /// <inheritdoc />
    public ValueTask<SubmissionCommandResult> RescheduleAsync(SubmissionId submission, DateTimeOffset sendAt, CancellationToken cancellationToken) =>
        WriteAsync(transaction => _store.Reschedule(transaction, submission, sendAt), cancellationToken);

    /// <inheritdoc />
    public ValueTask<SubmissionCommandResult> RetryAsync(SubmissionId submission, CancellationToken cancellationToken) =>
        WriteAsync(transaction => _store.Retry(transaction, submission), cancellationToken);

    /// <inheritdoc />
    public ValueTask<SubmissionCommandResult> DiscardAsync(SubmissionId submission, CancellationToken cancellationToken) =>
        WriteAsync(transaction => _store.Discard(transaction, submission), cancellationToken);

    /// <inheritdoc />
    public ValueTask<SubmissionCommandResult> ConfirmSentAsync(SubmissionId submission, CancellationToken cancellationToken) =>
        WriteAsync(transaction => _store.ConfirmSent(transaction, submission), cancellationToken);

    /// <inheritdoc />
    public ValueTask<SubmissionCommandResult> ResendAsync(SubmissionId submission, CancellationToken cancellationToken) =>
        WriteAsync(transaction => _store.Resend(transaction, submission), cancellationToken);

    /// <inheritdoc />
    public ValueTask<bool> SetSendingPausedAsync(AccountId account, bool paused, CancellationToken cancellationToken) =>
        WriteAsync(transaction => _store.SetSendingPaused(transaction, account, paused), cancellationToken);

    /// <summary>
    /// 帳號現在可以開始提交的寄送（待送出、下次嘗試的時間已到、帳號啟用中、寄件沒有暫停，帳號沒有提交中的寄送），
    /// 依建立的順序，以及還在等重試的寄送中最早的下次嘗試時間。寄送工作者一次只開始一筆，每筆都以 <see cref="BeginAsync"/> 再確認。
    /// 讀取走唯讀連線。帳號是否需要重新授權只存在於帳號的狀態，由寄送工作者自行判斷。
    /// </summary>
    public async ValueTask<StartableSubmissions> ReadStartableAsync(AccountId account, CancellationToken cancellationToken)
    {
        long now = _time.GetUtcNow().ToUnixTimeMilliseconds();
        return await _reader.ReadAsync(
            (connection, transaction) =>
            {
                List<SubmissionId> ready = SubmissionSql.Query(
                    connection,
                    transaction,
                    StartableSql,
                    r => new SubmissionId(r.GetInt64(0)),
                    ("@account", account.Value),
                    ("@now", now));
                long? next = SubmissionSql.Query(
                    connection,
                    transaction,
                    NextAttemptSql,
                    r => r.IsDBNull(0) ? (long?)null : r.GetInt64(0),
                    ("@account", account.Value),
                    ("@now", now)).FirstOrDefault();
                return new StartableSubmissions(ready, next is { } at ? DateTimeOffset.FromUnixTimeMilliseconds(at) : null);
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 開始提交：一個交易中確認可以開始並做提交前檢查，通過時改為提交中。傳回的工作完成時提交中的狀態已經寫入，
    /// 這之後才可以建立 SMTP 連線；之後一定要以 <see cref="RecordResultAsync"/> 寫入結果（應用程式中途結束時，
    /// 下次啟動的 <see cref="RecoverInterruptedAsync"/> 把它改為結果待確認）。
    /// </summary>
    public ValueTask<SubmissionStart> BeginAsync(SubmissionId submission, CancellationToken cancellationToken) =>
        WriteAsync(transaction => _store.Begin(transaction, submission), cancellationToken);

    /// <summary>
    /// 寫入提交的結果；不接受取消，結果一定寫入（寫入者已關閉時以例外結束，下次啟動時寄送是結果待確認）。
    /// </summary>
    /// <returns>完成時帶新的狀態；寄送不是提交中時是不允許並帶目前的狀態；不存在時是不存在。</returns>
    public ValueTask<SubmissionCommandResult> RecordResultAsync(SubmissionId submission, SubmissionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return WriteAsync(transaction => _store.RecordResult(transaction, submission, result), CancellationToken.None);
    }

    /// <summary>核對找到寄出的郵件：結果待確認改為已接受，找到的那一份就是寄件副本。</summary>
    public ValueTask<SubmissionCommandResult> CompleteWithFoundCopyAsync(SubmissionId submission, FoundSentCopy copy, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(copy);
        return WriteAsync(transaction => _store.CompleteWithFoundCopy(transaction, submission, copy), cancellationToken);
    }

    /// <summary>
    /// 啟動時呼叫一次、在寄送工作者開始之前：上一次執行結束時仍在提交中的寄送改為結果待確認，不自動重送。
    /// </summary>
    /// <returns>改為結果待確認的寄送數。</returns>
    public ValueTask<int> RecoverInterruptedAsync(CancellationToken cancellationToken) =>
        WriteAsync(_store.RecoverInterrupted, cancellationToken);

    private async ValueTask<T> WriteAsync<T>(Func<IWriteTransaction, T> work, CancellationToken cancellationToken) =>
        await _writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, work, cancellationToken).ConfigureAwait(false);
}
