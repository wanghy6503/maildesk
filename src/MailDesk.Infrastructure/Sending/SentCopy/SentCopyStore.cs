using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Sending.SentCopy;

/// <summary>一筆已接受而寄件副本還沒結束的寄送：寄件副本的步驟需要的一切。</summary>
/// <param name="Submission">寄送。</param>
/// <param name="MessageId">快照的 Message-ID（不含角括號）。</param>
/// <param name="Content">快照在內容檔案區的位址；附加的就是它。</param>
/// <param name="State">寄件副本目前的狀態：等待、核對中、附加中或結果不明。</param>
/// <param name="Failures">已經計入的明確失敗次數。</param>
/// <param name="NextAttemptAt">等待時下一次可以開始的時間；沒有時為 <see langword="null"/>（立即）。</param>
public sealed record PendingSentCopy(SubmissionId Submission, string MessageId, ContentHash Content, SentCopyState State, int Failures, DateTimeOffset? NextAttemptAt);

/// <summary>結果待確認、使用者要求了核對的寄送。</summary>
/// <param name="Submission">寄送。</param>
/// <param name="MessageId">快照的 Message-ID（不含角括號）。</param>
public sealed record ReconcileRequest(SubmissionId Submission, string MessageId);

/// <summary>自己附加的寄件副本，還在晚到的重複副本的期限內，而且已確認狀態中同一個資料夾有另一份 Message-ID 相同的郵件。</summary>
/// <param name="Submission">寄送。</param>
/// <param name="MessageId">快照的 Message-ID（不含角括號）。</param>
/// <param name="Copy">自己附加的那一份。</param>
public sealed record AppendedSentCopy(SubmissionId Submission, string MessageId, FoundSentCopy Copy);

/// <summary>
/// 寄件副本的持久化狀態機：每個寄件副本的步驟一個以「目前的寄件副本狀態」為條件的轉換，以及待寄匣的重試副本與核對的要求。
/// 每個寫入方法都在呼叫端的寫入交易中執行，先以 <see cref="SentCopyRules"/> 決定新狀態再寫入，並在交易結束後通知寄送的改變。
/// </summary>
/// <remarks>
/// 這裡只寫寄件副本的欄位與核對的進度，不改變提交的狀態（核對找到時的已接受由 <see cref="SubmissionStore.CompleteWithFoundCopy"/> 寫入），
/// 所以任何寄件副本的路徑都不會讓寄送再次提交。日誌只記錄寄送識別碼、狀態與錯誤的類別、原因，不記錄位址與主旨。
/// </remarks>
public sealed partial class SentCopyStore
{
    private const string WorkSql =
        $"""
        SELECT id, header_message_id, content_hash, copy_state, copy_attempts, copy_next_attempt_at FROM submission
        WHERE account_id = @account AND state = '{SubmissionSql.Accepted}' AND copy_state IN ('pending', 'checking', 'appending', 'unknown')
        ORDER BY id
        """;

    private const string ReconcileSql =
        $"""
        SELECT id, header_message_id FROM submission
        WHERE account_id = @account AND state = '{SubmissionSql.Unknown}' AND reconcile_state = '{SubmissionSql.ReconcileRequested}'
        ORDER BY id
        """;

    // 自己附加的副本：附加成功時才有期限。已確認狀態中同一個資料夾、同一個世代有另一份 Message-ID 相同的郵件時才是候選
    private const string DuplicateSql =
        $"""
        SELECT s.id, s.header_message_id, s.copy_folder_id, s.copy_uid_validity, s.copy_uid FROM submission s
        WHERE s.account_id = @account AND s.copy_state = '{SubmissionSql.CopyDone}' AND s.copy_dedupe_until > @now
          AND s.copy_uid IS NOT NULL AND s.copy_folder_id IS NOT NULL
          AND EXISTS (
              SELECT 1 FROM placement p JOIN message m ON m.id = p.message_id
              WHERE p.folder_id = s.copy_folder_id AND p.uid_validity = s.copy_uid_validity AND p.uid <> s.copy_uid
                AND m.account_id = s.account_id AND m.header_message_id = s.header_message_id)
        ORDER BY s.id
        """;

    private readonly SubmissionChangeNotifier _notifier;
    private readonly TimeProvider _time;
    private readonly ILogger<SentCopyStore> _logger;

    /// <param name="notifier">改變寄送的交易結束後引發通知（待寄匣重新讀取）。</param>
    /// <param name="timeProvider">重試、期限與核對時間的來源。</param>
    /// <param name="logger">日誌。</param>
    public SentCopyStore(SubmissionChangeNotifier notifier, TimeProvider timeProvider, ILogger<SentCopyStore> logger)
    {
        ArgumentNullException.ThrowIfNull(notifier);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _notifier = notifier;
        _time = timeProvider;
        _logger = logger;
    }

    /// <summary>帳號中寄件副本還沒結束的已接受寄送（等待、核對中、附加中、結果不明），依建立的順序。</summary>
    public static IReadOnlyList<PendingSentCopy> ReadWork(SqliteConnection connection, SqliteTransaction transaction, AccountId account) =>
        SubmissionSql.Query(
            connection,
            transaction,
            WorkSql,
            r => new PendingSentCopy(
                new SubmissionId(r.GetInt64(0)),
                r.GetString(1),
                ContentHash.Parse(r.GetString(2)),
                SubmissionSql.ParseCopyState(r.GetString(3)),
                checked((int)r.GetInt64(4)),
                r.Int64OrNull(5) is { } next ? DateTimeOffset.FromUnixTimeMilliseconds(next) : null),
            ("@account", account.Value));

    /// <summary>帳號中結果待確認、使用者要求了核對而還沒有結果的寄送，依建立的順序。</summary>
    public static IReadOnlyList<ReconcileRequest> ReadReconcileRequests(SqliteConnection connection, SqliteTransaction transaction, AccountId account) =>
        SubmissionSql.Query(
            connection,
            transaction,
            ReconcileSql,
            r => new ReconcileRequest(new SubmissionId(r.GetInt64(0)), r.GetString(1)),
            ("@account", account.Value));

    /// <summary>
    /// 帳號中自己附加、還在期限內，而且已確認狀態中同一個資料夾有另一份 Message-ID 相同的郵件的寄件副本（晚到的重複副本的候選）。
    /// </summary>
    public static IReadOnlyList<AppendedSentCopy> ReadDuplicateCandidates(SqliteConnection connection, SqliteTransaction transaction, AccountId account, DateTimeOffset now) =>
        SubmissionSql.Query(
            connection,
            transaction,
            DuplicateSql,
            r => new AppendedSentCopy(
                new SubmissionId(r.GetInt64(0)),
                r.GetString(1),
                new FoundSentCopy(new FolderId(r.GetInt64(2)), checked((uint)r.GetInt64(3)), checked((uint)r.GetInt64(4)))),
            ("@account", account.Value),
            ("@now", now.ToUnixTimeMilliseconds()));

    /// <summary>等待（或核對中當機）的寄件副本開始核對。</summary>
    /// <returns>已轉換時為真；寄件副本的狀態已經改變時為假，什麼都不寫。</returns>
    public bool BeginCheck(IWriteTransaction transaction, SubmissionId submission, SentCopyState expected) =>
        Transition(transaction, submission, expected, SentCopyEvent.CheckStarted, "copy_next_attempt_at = NULL") is not null;

    /// <summary>
    /// 核對在寄件備份中找到 Message-ID 完全相同的郵件：寄件副本完成，記下找到的那一份（它不是自己附加的，所以沒有重複副本的期限）。
    /// </summary>
    public bool RecordFound(IWriteTransaction transaction, SubmissionId submission, SentCopyState expected, FoundSentCopy copy)
    {
        ArgumentNullException.ThrowIfNull(copy);
        return Transition(
            transaction,
            submission,
            expected,
            SentCopyEvent.Found,
            "copy_folder_id = @folder, copy_uid_validity = @epoch, copy_uid = @uid, copy_dedupe_until = NULL, copy_error_category = NULL, copy_error_reason = NULL",
            ("@folder", copy.Folder.Value),
            ("@epoch", (long)copy.UidValidity),
            ("@uid", (long)copy.Uid)) is not null;
    }

    /// <summary>核對沒有找到：附加快照之前先寫入附加中，之後當機或失去回覆一律先核對、不直接再附加。</summary>
    public bool BeginAppend(IWriteTransaction transaction, SubmissionId submission, SentCopyState expected) =>
        Transition(transaction, submission, expected, SentCopyEvent.AppendStarted, "copy_next_attempt_at = NULL") is not null;

    /// <summary>
    /// APPEND 成功：寄件副本完成，記下附加的那一份；<paramref name="dedupeUntil"/> 之前遇到伺服器晚到的、Message-ID 相同的副本時刪除它。
    /// </summary>
    /// <param name="transaction">寫入交易。</param>
    /// <param name="submission">寄送。</param>
    /// <param name="copy">附加的副本；伺服器沒有回報、也找不到時為 <see langword="null"/>（寄件副本仍然完成，只是沒有記下 UID）。</param>
    /// <param name="dedupeUntil">重複副本的期限；不能只刪除這一份（伺服器沒有 UIDPLUS）或不確定哪一份是自己的時為 <see langword="null"/>。</param>
    public bool RecordAppended(IWriteTransaction transaction, SubmissionId submission, FoundSentCopy? copy, DateTimeOffset? dedupeUntil) =>
        Transition(
            transaction,
            submission,
            SentCopyState.Appending,
            SentCopyEvent.Appended,
            "copy_folder_id = @folder, copy_uid_validity = @epoch, copy_uid = @uid, copy_dedupe_until = @until, copy_error_category = NULL, copy_error_reason = NULL",
            ("@folder", copy?.Folder.Value),
            ("@epoch", (long?)copy?.UidValidity),
            ("@uid", (long?)copy?.Uid),
            ("@until", copy is null ? null : dedupeUntil?.ToUnixTimeMilliseconds())) is not null;

    /// <summary>附加中的寄件副本沒有得到結果（失去回覆或當機）：改為結果不明，下一次先核對。</summary>
    public bool RecordAppendOutcomeUnknown(IWriteTransaction transaction, SubmissionId submission) =>
        Transition(transaction, submission, SentCopyState.Appending, SentCopyEvent.AppendOutcomeUnknown, "copy_next_attempt_at = NULL") is not null;

    /// <summary>
    /// 伺服器以帳號層級的原因拒絕 APPEND（確定沒有附加）：回到等待、不計入次數，帳號恢復之後立即再試。
    /// </summary>
    public bool AbandonAppend(IWriteTransaction transaction, SubmissionId submission) =>
        Transition(transaction, submission, SentCopyState.Appending, SentCopyEvent.AppendAbandoned, "copy_next_attempt_at = NULL") is not null;

    /// <summary>
    /// 明確失敗（資料夾不存在、沒有權限、空間不足等）：次數加一，依 1、5、15 分鐘排定下一次；重試三次仍失敗時寄件副本失敗。
    /// </summary>
    /// <returns>新的狀態（等待或失敗）；寄件副本的狀態已經改變時為 <see langword="null"/>。</returns>
    public SentCopyState? RecordFailure(IWriteTransaction transaction, SubmissionId submission, SentCopyState expected, int failures, SubmissionError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        int counted = failures + 1;
        long? next = SentCopyRules.RetryDelay(counted) is { } delay ? Now() + (long)delay.TotalMilliseconds : null;
        return Transition(
            transaction,
            submission,
            expected,
            SentCopyEvent.ExplicitFailure,
            "copy_attempts = @attempts, copy_next_attempt_at = @next, copy_error_category = @category, copy_error_reason = @reason",
            ("@attempts", (long)counted),
            ("@next", next),
            ("@category", error.Category),
            ("@reason", error.Reason));
    }

    /// <summary>沒有寄件備份資料夾，或快照的內容已不在：寄件副本失敗，只能由使用者重試副本。</summary>
    public bool RecordCannotSave(IWriteTransaction transaction, SubmissionId submission, SentCopyState expected, SubmissionError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return Transition(
            transaction,
            submission,
            expected,
            SentCopyEvent.CannotSave,
            "copy_next_attempt_at = NULL, copy_error_category = @category, copy_error_reason = @reason",
            ("@category", error.Category),
            ("@reason", error.Reason)) is not null;
    }

    /// <summary>
    /// 自己附加的副本已經刪除（或已不在），寄件副本改為指向留下的那一份，重複副本的期限結束。
    /// 只在寄件副本仍是完成、仍指向 <paramref name="removed"/> 時寫入。
    /// </summary>
    public bool ReplaceDuplicate(IWriteTransaction transaction, SubmissionId submission, FoundSentCopy removed, FoundSentCopy remaining)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(removed);
        ArgumentNullException.ThrowIfNull(remaining);
        int changed = transaction.Execute(
            $"""
            UPDATE submission SET copy_folder_id = @folder, copy_uid_validity = @epoch, copy_uid = @uid, copy_dedupe_until = NULL
            WHERE id = @id AND copy_state = '{SubmissionSql.CopyDone}'
              AND copy_folder_id = @oldFolder AND copy_uid_validity = @oldEpoch AND copy_uid = @oldUid
            """,
            ("@id", submission.Value),
            ("@folder", remaining.Folder.Value),
            ("@epoch", (long)remaining.UidValidity),
            ("@uid", (long)remaining.Uid),
            ("@oldFolder", removed.Folder.Value),
            ("@oldEpoch", (long)removed.UidValidity),
            ("@oldUid", (long)removed.Uid));
        if (changed == 1)
        {
            _notifier.NotifyAfter(transaction);
            LogDuplicateReplaced(submission.Value);
        }

        return changed == 1;
    }

    /// <summary>不再找晚到的重複副本（例如伺服器不能只清除指定的郵件，或資料夾已被重建）：保留可能的重複，不刪除任何郵件。</summary>
    public bool EndDuplicateWindow(IWriteTransaction transaction, SubmissionId submission)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        bool ended = transaction.Execute(
            "UPDATE submission SET copy_dedupe_until = NULL WHERE id = @id AND copy_dedupe_until IS NOT NULL",
            ("@id", submission.Value)) == 1;
        if (ended)
        {
            LogDuplicateWindowEnded(submission.Value);
        }

        return ended;
    }

    /// <summary>
    /// 待寄匣的「核對」：結果待確認的寄送記下核對的要求（之前找不到的結果被取代），等帳號連線時由寄件副本的步驟尋找。
    /// </summary>
    /// <returns>記下時是完成並帶結果待確認；不是結果待確認時是不允許並帶目前的狀態；寄送不存在時是不存在。</returns>
    public SubmissionCommandResult RequestReconcile(IWriteTransaction transaction, SubmissionId submission)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        if (ReadState(transaction, submission) is not { } row)
        {
            return new SubmissionCommandResult(SubmissionCommandStatus.NotFound, null);
        }

        if (!SubmissionRules.Decide(new SubmissionFacts(row.State, row.AttentionReason), SubmissionEvent.ReconciliationFound).IsAllowed)
        {
            LogCommandNotAllowed(submission.Value, "reconcile", row.State, row.CopyState);
            return new SubmissionCommandResult(SubmissionCommandStatus.NotAllowed, row.State);
        }

        transaction.Execute(
            $"""
            UPDATE submission SET reconcile_state = '{SubmissionSql.ReconcileRequested}', reconciled_at = NULL
            WHERE id = @id AND state = '{SubmissionSql.Unknown}'
            """,
            ("@id", submission.Value));
        _notifier.NotifyAfter(transaction);
        LogReconcileRequested(submission.Value);
        return new SubmissionCommandResult(SubmissionCommandStatus.Completed, row.State);
    }

    /// <summary>核對在寄件備份中找不到郵件：寄送維持結果待確認，記下找不到與核對的時間。只在要求仍在時寫入。</summary>
    public bool RecordNotFound(IWriteTransaction transaction, SubmissionId submission)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        int changed = transaction.Execute(
            $"""
            UPDATE submission SET reconcile_state = '{SubmissionSql.ReconcileNotFound}', reconciled_at = @now
            WHERE id = @id AND state = '{SubmissionSql.Unknown}' AND reconcile_state = '{SubmissionSql.ReconcileRequested}'
            """,
            ("@id", submission.Value),
            ("@now", Now()));
        if (changed == 1)
        {
            _notifier.NotifyAfter(transaction);
            LogReconcileNotFound(submission.Value);
        }

        return changed == 1;
    }

    /// <summary>待寄匣的「重試副本」：失敗的寄件副本回到等待、次數歸零、立即可以開始。提交的狀態不變。</summary>
    /// <returns>完成時帶已接受；寄件副本不是失敗時是不允許並帶目前的提交狀態；寄送不存在時是不存在。</returns>
    public SubmissionCommandResult RetryCopy(IWriteTransaction transaction, SubmissionId submission)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        if (ReadState(transaction, submission) is not { } row)
        {
            return new SubmissionCommandResult(SubmissionCommandStatus.NotFound, null);
        }

        if (row.State != SubmissionState.Accepted
            || Transition(transaction, submission, row.CopyState, SentCopyEvent.RetryCopy, "copy_attempts = 0, copy_next_attempt_at = NULL, copy_error_category = NULL, copy_error_reason = NULL") is null)
        {
            LogCommandNotAllowed(submission.Value, "retry copy", row.State, row.CopyState);
            return new SubmissionCommandResult(SubmissionCommandStatus.NotAllowed, row.State);
        }

        return new SubmissionCommandResult(SubmissionCommandStatus.Completed, row.State);
    }

    private static (SubmissionState State, SubmissionAttentionReason? AttentionReason, SentCopyState CopyState)? ReadState(IWriteTransaction transaction, SubmissionId submission) =>
        transaction.Query(
            "SELECT state, attention_reason, copy_state FROM submission WHERE id = @id",
            r => ((SubmissionState State, SubmissionAttentionReason? AttentionReason, SentCopyState CopyState)?)(
                SubmissionSql.ParseState(r.GetString(0)),
                r.StringOrNull(1) is { } reason ? SubmissionSql.ParseAttentionReason(reason) : null,
                SubmissionSql.ParseCopyState(r.GetString(2))),
            ("@id", submission.Value)).FirstOrDefault();

    private long Now() => _time.GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>
    /// 決定並寫入一個寄件副本的轉換：以已接受、寄件副本是 <paramref name="expected"/> 為條件，同時寫入 <paramref name="assignments"/>。
    /// 事件在這個狀態下不允許、或寫入時狀態已經不同時不寫入任何東西。
    /// </summary>
    /// <returns>新的狀態；沒有寫入時為 <see langword="null"/>。</returns>
    private SentCopyState? Transition(
        IWriteTransaction transaction,
        SubmissionId submission,
        SentCopyState expected,
        SentCopyEvent copyEvent,
        string assignments,
        params (string Name, object? Value)[] parameters)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        int failures = copyEvent == SentCopyEvent.ExplicitFailure
            ? (int)(transaction.Int64OrNull("SELECT copy_attempts FROM submission WHERE id = @id", ("@id", submission.Value)) ?? 0)
            : 0;
        if (SentCopyRules.Decide(expected, copyEvent, failures) is not { } next)
        {
            return null;
        }

        // 指派的內容是這個類別中的常數，值一律以參數傳遞
        string sql =
            $"""
            UPDATE submission SET copy_state = @copyState, {assignments}
            WHERE id = @id AND state = '{SubmissionSql.Accepted}' AND copy_state = @expected
            """;
        if (transaction.Execute(sql, [.. parameters, ("@id", submission.Value), ("@copyState", SubmissionSql.Name(next)), ("@expected", SubmissionSql.Name(expected))]) != 1)
        {
            LogStale(submission.Value, copyEvent, expected);
            return null;
        }

        _notifier.NotifyAfter(transaction);
        LogTransitioned(submission.Value, copyEvent, expected, next);
        return next;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Sent copy of submission {Submission}: {Event} moved it from {From} to {To}")]
    private partial void LogTransitioned(long submission, SentCopyEvent @event, SentCopyState from, SentCopyState to);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Sent copy of submission {Submission}: {Event} was not written because the copy is no longer {Expected}")]
    private partial void LogStale(long submission, SentCopyEvent @event, SentCopyState expected);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sent copy of submission {Submission}: the late duplicate was resolved and the copy now points to the one that remains")]
    private partial void LogDuplicateReplaced(long submission);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sent copy of submission {Submission}: no longer looking for a late duplicate")]
    private partial void LogDuplicateWindowEnded(long submission);

    [LoggerMessage(Level = LogLevel.Information, Message = "Submission {Submission}: reconciliation requested")]
    private partial void LogReconcileRequested(long submission);

    [LoggerMessage(Level = LogLevel.Information, Message = "Submission {Submission}: reconciliation found no copy in the sent folder; its outcome stays unknown")]
    private partial void LogReconcileNotFound(long submission);

    [LoggerMessage(Level = LogLevel.Information, Message = "Submission {Submission}: {Command} is not allowed in state {State} with sent copy {CopyState}")]
    private partial void LogCommandNotAllowed(long submission, string command, SubmissionState state, SentCopyState copyState);
}
