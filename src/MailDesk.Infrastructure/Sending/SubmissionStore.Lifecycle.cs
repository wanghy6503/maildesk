using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Sending;

public sealed partial class SubmissionStore
{
    /// <summary>
    /// 列出帳號現在可以開始提交的寄送的條件（寄送在 <c>s</c>、帳號在 <c>a</c>）：待送出、下次嘗試的時間已到、帳號啟用中、
    /// 寄件沒有暫停，而且帳號沒有提交中的寄送。開始提交另外逐項判斷：帳號停用在那裡不是「現在不能開始」，
    /// 而是提交前檢查的需要處理。
    /// </summary>
    internal const string StartableCondition =
        $"""
        s.state = '{SubmissionSql.Queued}' AND (s.next_attempt_at IS NULL OR s.next_attempt_at <= @now)
        AND a.enabled = 1 AND a.sending_paused = 0
        AND NOT EXISTS (SELECT 1 FROM submission busy WHERE busy.account_id = s.account_id AND busy.state = '{SubmissionSql.Submitting}')
        """;

    /// <summary>
    /// 開始提交。在同一個交易中確認寄送現在可以開始（待送出、下次嘗試的時間已到、寄件沒有暫停、帳號沒有其他提交中的寄送），
    /// 再做提交前檢查：身分仍存在而且屬於這個帳號、帳號啟用中、身分與帳號寄件設定的版本等於凍結時的版本。
    /// 通過時改為提交中並傳回提交需要的一切；不通過時改為需要處理並傳回原因，不改用其他身分。
    /// </summary>
    /// <remarks>提交中的狀態在這個交易提交後才成立，所以寄送工作者必須等它完成之後才建立連線。</remarks>
    public SubmissionStart Begin(IWriteTransaction transaction, SubmissionId submission)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        if (Read(transaction, submission) is not { } row)
        {
            return new SubmissionNotStartable(null);
        }

        long now = Now();
        List<(bool Enabled, bool Paused, long OutgoingVersion)> accounts = transaction.Query(
            "SELECT enabled, sending_paused, outgoing_version FROM account WHERE id = @account",
            r => (r.Boolean(0), r.Boolean(1), r.GetInt64(2)),
            ("@account", row.Account));
        (bool enabled, bool paused, long outgoingVersion) = accounts[0];
        bool busy = transaction.Int64OrNull(
            $"SELECT 1 FROM submission WHERE account_id = @account AND state = '{SubmissionSql.Submitting}' AND id <> @id",
            ("@account", row.Account),
            ("@id", row.Id)) is not null;
        if (row.State != SubmissionState.Queued || row.NextAttemptAt > now || paused || busy)
        {
            LogNotStartable(row.Id, row.State);
            return new SubmissionNotStartable(row.State);
        }

        if (Preflight(transaction, row, enabled, outgoingVersion) is { } failure)
        {
            SubmissionTransition blocked = SubmissionRules.Decide(Facts(row), SubmissionEvent.PreflightFailed, failure);
            UpdateWhere(
                transaction,
                row,
                $"state = '{SubmissionSql.Attention}', attention_reason = @reason, next_attempt_at = NULL",
                ("@reason", SubmissionSql.Name(failure)));
            _notifier.NotifyAfter(transaction);
            LogTransition(row, SubmissionEvent.PreflightFailed, blocked);
            return new SubmissionBlocked(failure);
        }

        SubmissionTransition started = SubmissionRules.Decide(Facts(row), SubmissionEvent.StartSubmission);
        UpdateWhere(transaction, row, $"state = '{SubmissionSql.Submitting}', next_attempt_at = NULL");
        _notifier.NotifyAfter(transaction);
        LogTransition(row, SubmissionEvent.StartSubmission, started);
        return new SubmissionStarted(new SubmissionTicket(
            new SubmissionId(row.Id),
            new AccountId(row.Account),
            new IdentityId(row.Identity!.Value),
            ContentHash.Parse(row.ContentHash),
            row.Size,
            SubmissionSql.Envelope(row.Envelope),
            row.MessageId,
            row.Attempts + 1));
    }

    /// <summary>
    /// 寫入提交的結果。只有提交中的寄送接受結果：已接受（記下伺服器回應、寄件副本依政策開始、記下送出後的處理、刪除草稿）；
    /// 確定沒有寄出而可以重試（次數加一，依 1、5、15、60 分鐘排定下一次，第 5 次改為需要處理；系統沒有網路時不計次數）；
    /// 確定沒有寄出而不能重試（需要處理，記下原因、代碼、被拒的收件者與伺服器回應）；驗證被拒（回到待送出、不計次數）；
    /// 結果不明（結果待確認，不自動重送）。
    /// </summary>
    /// <returns>完成時帶新的狀態；寄送不是提交中時是不允許並帶目前的狀態；不存在時是不存在。</returns>
    /// <exception cref="ArgumentException">永久失敗的原因不是伺服器拒絕的原因。</exception>
    public SubmissionCommandResult RecordResult(IWriteTransaction transaction, SubmissionId submission, SubmissionResult result)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(result);
        (SubmissionEvent submissionEvent, SubmissionAttentionReason? reason) = result switch
        {
            SubmissionAccepted => (SubmissionEvent.Accepted, (SubmissionAttentionReason?)null),
            SubmissionRetryableFailure { NetworkUnavailable: true } => (SubmissionEvent.NetworkUnavailable, null),
            SubmissionRetryableFailure => (SubmissionEvent.RetryableFailure, null),
            SubmissionPermanentFailure permanent => (SubmissionEvent.PermanentFailure, permanent.Reason),
            SubmissionAuthenticationFailure => (SubmissionEvent.AuthenticationFailure, null),
            SubmissionOutcomeUnknown => (SubmissionEvent.OutcomeUnknown, null),
            _ => throw new ArgumentException("The submission result is not a known kind.", nameof(result)),
        };

        if (Read(transaction, submission) is not { } row)
        {
            LogNotFound(submission.Value, submissionEvent);
            return new SubmissionCommandResult(SubmissionCommandStatus.NotFound, null);
        }

        SubmissionTransition transition = SubmissionRules.Decide(Facts(row), submissionEvent, reason);
        if (!transition.IsAllowed)
        {
            LogResultNotAccepted(row.Id, submissionEvent, row.State);
            return new SubmissionCommandResult(SubmissionCommandStatus.NotAllowed, row.State);
        }

        switch (result)
        {
            case SubmissionAccepted accepted:
                Accept(transaction, row, accepted.ServerResponse, found: null);
                break;
            case SubmissionRetryableFailure { NetworkUnavailable: true } offline:
                Fail(transaction, row, transition, row.Attempts, nextAttemptAt: null, offline.Error, [], serverResponse: null);
                break;
            case SubmissionRetryableFailure retryable:
                int attempts = row.Attempts + 1;
                long? next = transition.Next == SubmissionState.Queued ? Now() + (long)SubmissionRules.RetryDelay(attempts).TotalMilliseconds : null;
                Fail(transaction, row, transition, attempts, next, retryable.Error, [], serverResponse: null);
                break;
            case SubmissionPermanentFailure permanent:
                Fail(transaction, row, transition, row.Attempts, nextAttemptAt: null, permanent.Error, permanent.RejectedRecipients, permanent.ServerResponse);
                break;
            case SubmissionAuthenticationFailure authentication:
                Fail(transaction, row, transition, row.Attempts, nextAttemptAt: null, authentication.Error, [], serverResponse: null);
                break;
            case SubmissionOutcomeUnknown unknown:
                Fail(transaction, row, transition, row.Attempts, nextAttemptAt: null, unknown.Error, [], serverResponse: null);
                break;
        }

        _notifier.NotifyAfter(transaction);
        LogTransition(row, submissionEvent, transition);
        return Completed(transition);
    }

    /// <summary>
    /// 啟動時的復原：所有提交中的寄送改為結果待確認（記下應用程式在提交中結束），不自動重送。
    /// 必須在寄送工作者開始之前呼叫。
    /// </summary>
    /// <returns>改為結果待確認的寄送數。</returns>
    public int RecoverInterrupted(IWriteTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        SubmissionState target = SubmissionRules.Decide(new SubmissionFacts(SubmissionState.Submitting), SubmissionEvent.Interrupted).Next!.Value;
        List<long> recovered = transaction.Query(
            $"""
            UPDATE submission
            SET state = @target, error_category = NULL, error_reason = @reason, error_code = NULL, rejected_recipients = NULL, server_response = NULL
            WHERE state = '{SubmissionSql.Submitting}'
            RETURNING id
            """,
            r => r.GetInt64(0),
            ("@target", SubmissionSql.Name(target)),
            ("@reason", SubmissionError.Interrupted.Reason));
        if (recovered.Count > 0)
        {
            _notifier.NotifyAfter(transaction);
            LogRecovered(recovered.Count, recovered);
        }

        return recovered.Count;
    }

    /// <summary>
    /// 寄送排程到期：排程中改為待送出。寄送已不存在或不是排程中（例如已經立即寄送或返回草稿）時不做任何事，也不擲出例外，
    /// 所以排程服務的交易照常提交。
    /// </summary>
    /// <returns>寄送改為待送出時為真。</returns>
    public bool ScheduleDue(IWriteTransaction transaction, SubmissionId submission) =>
        ScheduleEvent(transaction, submission, SubmissionEvent.ScheduleDue, $"state = '{SubmissionSql.Queued}', next_attempt_at = NULL");

    /// <summary>
    /// 寄送排程已錯過：排程中改為需要處理（排程已錯過），由使用者立即寄送或返回草稿，不自動補寄。
    /// 寄送已不存在或不是排程中時不做任何事。
    /// </summary>
    /// <returns>寄送改為需要處理時為真。</returns>
    public bool ScheduleMissed(IWriteTransaction transaction, SubmissionId submission) =>
        ScheduleEvent(
            transaction,
            submission,
            SubmissionEvent.ScheduleMissed,
            $"state = '{SubmissionSql.Attention}', attention_reason = '{SubmissionSql.Name(SubmissionAttentionReason.ScheduleMissed)}'");

#pragma warning disable CA1822 // 這個類別由相依注入提供，公開的方法一律是實例方法，即使其中幾個不需要實例的資料

    /// <summary>帳號中已接受而送出後的處理還沒完成的寄送，依建立的順序。</summary>
    public IReadOnlyList<PostSendWork> ReadPostSendWork(IWriteTransaction transaction, AccountId account)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return transaction.Query(
            "SELECT id, account_id, source_message_id, reply_kind, send_action FROM submission WHERE account_id = @account AND post_send_pending = 1 ORDER BY id",
            r => new PostSendWork(
                new SubmissionId(r.GetInt64(0)),
                new AccountId(r.GetInt64(1)),
                r.Int64OrNull(2) is { } source ? new MessageId(source) : null,
                r.StringOrNull(3) is { } kind ? SubmissionSql.ParseReplyKind(kind) : null,
                SubmissionSql.ParseSendAction(r.GetString(4))),
            ("@account", account.Value));
    }

    /// <summary>標記送出後的處理已完成；應與處理本身的寫入在同一個交易中呼叫。</summary>
    /// <returns>寄送存在而且原本尚未完成時為真。</returns>
    public bool CompletePostSend(IWriteTransaction transaction, SubmissionId submission)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return transaction.Execute(
            "UPDATE submission SET post_send_pending = 0 WHERE id = @id AND post_send_pending = 1",
            ("@id", submission.Value)) == 1;
    }
#pragma warning restore CA1822

    /// <summary>
    /// 刪除在 <paramref name="acceptedBefore"/> 之前接受、寄件副本已完成或不需要、送出後的處理也已完成的寄送；
    /// 快照的內容檔案因此不再被參照，由內容檔案區的清理回收。寄件副本失敗或還在進行的寄送保留。
    /// 背景維護以現在減去 <see cref="StorageSubmissionReader.FinishedRetention"/> 呼叫，與待寄匣的完成組一致。
    /// </summary>
    /// <returns>刪除的寄送數。</returns>
    public int PurgeFinished(IWriteTransaction transaction, DateTimeOffset acceptedBefore)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        int purged = transaction.Execute(
            $"""
            DELETE FROM submission
            WHERE state = '{SubmissionSql.Accepted}' AND accepted_at < @before AND post_send_pending = 0
              AND copy_state IN ('{SubmissionSql.CopyNotNeeded}', '{SubmissionSql.CopyDone}')
            """,
            ("@before", acceptedBefore.ToUnixTimeMilliseconds()));
        if (purged > 0)
        {
            _notifier.NotifyAfter(transaction);
            LogPurged(purged);
        }

        return purged;
    }

    /// <summary>
    /// 提交前檢查。身分不存在或不屬於這個帳號是寄件者已被刪除；帳號停用是帳號已停用；
    /// 身分或帳號寄件設定的版本與凍結時不同是寄件設定已改變。通過時為 <see langword="null"/>。
    /// </summary>
    private static SubmissionAttentionReason? Preflight(IWriteTransaction transaction, SubmissionRow row, bool enabled, long outgoingVersion)
    {
        long? identityVersion = row.Identity is { } identity
            ? transaction.Int64OrNull("SELECT version FROM identity WHERE id = @identity AND account_id = @account", ("@identity", identity), ("@account", row.Account))
            : null;
        if (identityVersion is null)
        {
            return SubmissionAttentionReason.SenderDeleted;
        }

        if (!enabled)
        {
            return SubmissionAttentionReason.AccountDisabled;
        }

        return identityVersion != row.IdentityVersion || outgoingVersion != row.OutgoingVersion
            ? SubmissionAttentionReason.OutgoingSettingsChanged
            : null;
    }

    /// <summary>寫入一次失敗的結果：轉換的新狀態與原因、嘗試次數、下次嘗試的時間與失敗的細節。</summary>
    private static void Fail(
        IWriteTransaction transaction,
        SubmissionRow row,
        SubmissionTransition transition,
        int attempts,
        long? nextAttemptAt,
        SubmissionError error,
        IReadOnlyList<RejectedRecipient> rejected,
        string? serverResponse)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(rejected);
        UpdateWhere(
            transaction,
            row,
            """
            state = @state, attention_reason = @reason, attempts = @attempts, next_attempt_at = @next,
            error_category = @category, error_reason = @errorReason, error_code = @code,
            rejected_recipients = @rejected, server_response = @response
            """,
            ("@state", SubmissionSql.Name(transition.Next!.Value)),
            ("@reason", transition.AttentionReason is { } reason ? SubmissionSql.Name(reason) : null),
            ("@attempts", (long)attempts),
            ("@next", nextAttemptAt),
            ("@category", error.Category),
            ("@errorReason", error.Reason),
            ("@code", error.Code),
            ("@rejected", SubmissionSql.Rejected(rejected)),
            ("@response", serverResponse));
    }

    private bool ScheduleEvent(IWriteTransaction transaction, SubmissionId submission, SubmissionEvent submissionEvent, string assignments)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        SubmissionRow? row = Read(transaction, submission);
        SubmissionTransition? transition = row is null ? null : SubmissionRules.Decide(Facts(row), submissionEvent);
        if (row is null || transition is not { IsAllowed: true } allowed)
        {
            LogScheduleIgnored(submission.Value, submissionEvent, row?.State);
            return false;
        }

        UpdateWhere(transaction, row, assignments);
        _notifier.NotifyAfter(transaction);
        LogTransition(row, submissionEvent, allowed);
        return true;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Submission {Submission} cannot start now (state {State}, not yet due, paused or the account is busy)")]
    private partial void LogNotStartable(long submission, SubmissionState state);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Submission {Submission}: the result {Event} arrived in state {State} and was not recorded")]
    private partial void LogResultNotAccepted(long submission, SubmissionEvent @event, SubmissionState state);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} submission(s) were submitting when the application ended; their outcome is unknown until the user decides ({Submissions})")]
    private partial void LogRecovered(int count, IReadOnlyList<long> submissions);

    [LoggerMessage(Level = LogLevel.Information, Message = "Submission {Submission}: the schedule event {Event} was ignored in state {State}")]
    private partial void LogScheduleIgnored(long submission, SubmissionEvent @event, SubmissionState? state);

    [LoggerMessage(Level = LogLevel.Information, Message = "Purged {Count} finished submission(s)")]
    private partial void LogPurged(int count);
}
