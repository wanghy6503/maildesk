using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Sending;

/// <summary>以郵件資料庫的唯讀連線實作的待寄匣讀取。</summary>
public sealed class StorageSubmissionReader : ISubmissionReader
{
    /// <summary>已接受而寄件副本已完成（或不需要）的寄送留在待寄匣完成組的時間。</summary>
    public static readonly TimeSpan FinishedRetention = TimeSpan.FromHours(24);

    /// <summary>
    /// 待寄匣的欄位。排程的時間：排程中取等待中的寄送排程，排程已錯過取最後錯過的那一個；其他時候沒有。
    /// 寄件副本已完成或不需要而且接受早於界線的寄送不在待寄匣中。
    /// </summary>
    private const string EntrySql =
        $"""
        SELECT s.id, s.account_id, s.draft_id, s.subject, s.recipients, s.state, s.attention_reason, s.is_delayed,
               CASE
                   WHEN s.state = '{SubmissionSql.Scheduled}' THEN
                       (SELECT c.due_at FROM schedule c
                        WHERE c.kind = '{SendScheduleHandler.ScheduleKind}' AND c.owner_id = s.id AND c.state = '{SubmissionSql.SchedulePending}'
                        ORDER BY c.id DESC LIMIT 1)
                   WHEN s.attention_reason = '{SubmissionSql.ScheduleMissedReason}' THEN
                       (SELECT c.due_at FROM schedule c
                        WHERE c.kind = '{SendScheduleHandler.ScheduleKind}' AND c.owner_id = s.id AND c.state = '{SubmissionSql.ScheduleMissed}'
                        ORDER BY c.id DESC LIMIT 1)
               END,
               s.attempts, s.next_attempt_at, s.error_category, s.error_reason, s.error_code, s.rejected_recipients, s.server_response,
               s.send_action, s.copy_policy, s.copy_state, s.copy_error_category, s.copy_error_reason, s.created_at, s.accepted_at, s.reconcile_state, s.reconciled_at
        FROM submission s
        WHERE NOT (s.state = '{SubmissionSql.Accepted}' AND s.copy_state IN ('{SubmissionSql.CopyNotNeeded}', '{SubmissionSql.CopyDone}')
                   AND s.accepted_at < @cutoff)
        """;

    private readonly IStorageReader _reader;
    private readonly SubmissionChangeNotifier _notifier;
    private readonly TimeProvider _time;

    /// <param name="reader">唯讀的資料庫讀取。</param>
    /// <param name="notifier">寄送改變的通知；<see cref="Changed"/> 轉接它。</param>
    /// <param name="timeProvider">完成組的時間界線。</param>
    public StorageSubmissionReader(IStorageReader reader, SubmissionChangeNotifier notifier, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(notifier);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _reader = reader;
        _notifier = notifier;
        _time = timeProvider;
    }

    /// <inheritdoc />
    public event EventHandler? Changed
    {
        add => _notifier.Changed += value;
        remove => _notifier.Changed -= value;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<OutboxEntry>> ListAsync(CancellationToken cancellationToken) =>
        await _reader.ReadAsync(
            IReadOnlyList<OutboxEntry> (connection, transaction) =>
                SubmissionSql.Query(connection, transaction, EntrySql + " ORDER BY s.id", Map, ("@cutoff", Cutoff())),
            cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask<OutboxEntry?> GetAsync(SubmissionId submission, CancellationToken cancellationToken) =>
        await _reader.ReadAsync(
            (connection, transaction) => SubmissionSql
                .Query(connection, transaction, EntrySql + " AND s.id = @id", Map, ("@cutoff", Cutoff()), ("@id", submission.Value))
                .FirstOrDefault(),
            cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask<bool> IsSendingPausedAsync(AccountId account, CancellationToken cancellationToken) =>
        await _reader.ReadAsync(
            (connection, transaction) => SubmissionSql
                .Query(connection, transaction, "SELECT sending_paused FROM account WHERE id = @account", r => r.Boolean(0), ("@account", account.Value))
                .FirstOrDefault(),
            cancellationToken).ConfigureAwait(false);

    private static OutboxEntry Map(SqliteDataReader r)
    {
        SubmissionState state = SubmissionSql.ParseState(r.GetString(5));
        SubmissionAttentionReason? reason = r.StringOrNull(6) is { } name ? SubmissionSql.ParseAttentionReason(name) : null;
        bool isDelayed = r.Boolean(7);
        int attempts = checked((int)r.GetInt64(9));
        SentCopyState copyState = SubmissionSql.ParseCopyState(r.GetString(18));
        return new OutboxEntry(
            new SubmissionId(r.GetInt64(0)),
            new AccountId(r.GetInt64(1)),
            r.Int64OrNull(2) is { } draft ? new DraftId(draft) : null,
            r.GetString(3),
            SubmissionSql.Recipients(r.GetString(4)),
            state,
            reason,
            r.Int64OrNull(8) is { } due ? new SubmissionSchedule(DateTimeOffset.FromUnixTimeMilliseconds(due), isDelayed) : null,
            attempts,
            r.Int64OrNull(10) is { } next ? DateTimeOffset.FromUnixTimeMilliseconds(next) : null,
            r.StringOrNull(12) is { } errorReason ? new SubmissionError(r.StringOrNull(11), errorReason, r.StringOrNull(13)) : null,
            SubmissionSql.Rejected(r.StringOrNull(14)),
            r.StringOrNull(15),
            SubmissionSql.ParseSendAction(r.GetString(16)),
            new SentCopyStatus(
                SubmissionSql.ParseCopyPolicy(r.GetString(17)),
                copyState,
                r.StringOrNull(20) is { } copyReason ? new SubmissionError(r.StringOrNull(19), copyReason, null) : null),
            DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(21)),
            r.Int64OrNull(22) is { } accepted ? DateTimeOffset.FromUnixTimeMilliseconds(accepted) : null,
            SubmissionRules.AllowedActions(new SubmissionFacts(state, reason, isDelayed, attempts), copyState))
        {
            Reconciliation = r.StringOrNull(23) switch
            {
                SubmissionSql.ReconcileRequested => new SubmissionReconciliation(ReconciliationState.Requested, null),
                SubmissionSql.ReconcileNotFound => new SubmissionReconciliation(ReconciliationState.NotFound, DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(24))),
                _ => null,
            },
        };
    }

    private long Cutoff() => (_time.GetUtcNow() - FinishedRetention).ToUnixTimeMilliseconds();
}
