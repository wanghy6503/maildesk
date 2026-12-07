using MailDesk.Core.Compose;
using MailDesk.Core.Mail;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Sending;

/// <summary>
/// 寄送的持久化狀態機：建立（凍結交易的寄送部分）、每一種狀態轉換、提交前檢查、重試與退避、當機復原，
/// 以及寄送排程的轉換。每個方法都在呼叫端提供的寫入交易中執行，先以 <see cref="SubmissionRules"/> 決定轉換，
/// 再以「目前狀態」為條件寫入；同一個交易中的草稿參與者呼叫與排程的寫入因此和寄送一起成功或一起回復。
/// </summary>
/// <remarks>
/// 方法不等待網路，可以和其他儲存的寫入組成同一個交易。改變寄送的交易結束後，<see cref="SubmissionChangeNotifier"/>
/// 引發一次通知。同一個交易寫入的時間都取自建構時給的時間來源。日誌只記錄識別碼、狀態與原因，不記錄位址與主旨。
/// </remarks>
public sealed partial class SubmissionStore
{
    private const string RowColumns =
        """
        id, account_id, identity_id, draft_id, content_hash, size, envelope, header_message_id, identity_version, outgoing_version,
        state, attention_reason, is_delayed, attempts, next_attempt_at, copy_policy
        """;

    private readonly IDraftSubmissionParticipant _drafts;
    private readonly SubmissionChangeNotifier _notifier;
    private readonly TimeProvider _time;
    private readonly ILogger<SubmissionStore> _logger;

    /// <param name="drafts">草稿在凍結、返回草稿與提交成功時的轉換，在同一個交易中呼叫。</param>
    /// <param name="notifier">改變寄送的交易結束後引發通知。</param>
    /// <param name="timeProvider">建立、接受、重試與排程時間的來源。</param>
    /// <param name="logger">日誌。</param>
    public SubmissionStore(IDraftSubmissionParticipant drafts, SubmissionChangeNotifier notifier, TimeProvider timeProvider, ILogger<SubmissionStore> logger)
    {
        ArgumentNullException.ThrowIfNull(drafts);
        ArgumentNullException.ThrowIfNull(notifier);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _drafts = drafts;
        _notifier = notifier;
        _time = timeProvider;
        _logger = logger;
    }

    /// <summary>
    /// 建立一筆寄送（凍結交易的寄送部分）：記下身分與帳號寄件設定目前的版本、依帳號的供應者決定寄件副本政策
    /// （Gmail 是伺服器保存，其他是核對後附加）、建立寄送，有倒數或延後寄送時建立一個等待中的寄送排程並為排程中，
    /// 否則直接是待送出；草稿同時改為已提交。任何一步失敗時整個交易回復。
    /// </summary>
    /// <returns>新寄送的識別碼。</returns>
    /// <exception cref="ArgumentException">內容大小、信封、Message-ID 或排程的時間不合法。</exception>
    /// <exception cref="ArgumentOutOfRangeException">延後寄送的時間不晚於現在。</exception>
    /// <exception cref="InvalidOperationException">
    /// 帳號不存在、身分不存在或不屬於這個帳號；草稿參與者擲出的（草稿不存在或不是編輯中）也原樣交給呼叫端。
    /// </exception>
    public SubmissionId Create(IWriteTransaction transaction, NewSubmission request)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.Size, nameof(request));
        ArgumentNullException.ThrowIfNull(request.Envelope, nameof(request));
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Envelope.From, nameof(request));
        if (request.Envelope.Recipients.Count == 0 || request.Envelope.Recipients.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("A submission is sent to at least one recipient.", nameof(request));
        }

        string messageId = MessageIdentity.NormalizeMessageId(request.MessageId);
        ArgumentException.ThrowIfNullOrEmpty(messageId, nameof(request));
        ArgumentOutOfRangeException.ThrowIfLessThan(request.Countdown, TimeSpan.Zero, nameof(request));
        if (request.SendAt.HasValue && request.Countdown > TimeSpan.Zero)
        {
            throw new ArgumentException("A delayed send has no countdown.", nameof(request));
        }

        long now = Now();
        if (request.SendAt is { } sendAt && sendAt.ToUnixTimeMilliseconds() <= now)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "The time of a delayed send must be in the future.");
        }

        long account = request.Account.Value;
        List<(string Provider, long OutgoingVersion)> accounts = transaction.Query(
            "SELECT provider, outgoing_version FROM account WHERE id = @account",
            r => (r.GetString(0), r.GetInt64(1)),
            ("@account", account));
        (string Provider, long OutgoingVersion) accountFacts = accounts.Count > 0
            ? accounts[0]
            : throw new InvalidOperationException("The account of the submission does not exist.");

        long identityVersion = transaction.Int64OrNull(
            "SELECT version FROM identity WHERE id = @identity AND account_id = @account",
            ("@identity", request.Identity.Value),
            ("@account", account))
            ?? throw new InvalidOperationException("The identity does not exist or belongs to another account.");

        // 伺服器自動保存寄出的郵件時不核對、不附加，所以不會有重複的寄件副本
        SentCopyPolicy policy = accountFacts.Provider == MailSql.Name(AccountProvider.Gmail) ? SentCopyPolicy.ServerSaves : SentCopyPolicy.CheckThenAppend;
        long? dueAt = request.SendAt?.ToUnixTimeMilliseconds()
            ?? (request.Countdown > TimeSpan.Zero ? now + (long)request.Countdown.TotalMilliseconds : null);
        SubmissionState state = dueAt is null ? SubmissionState.Queued : SubmissionState.Scheduled;

        // 先由草稿參與者確認草稿是編輯中並改為已提交：同一份草稿不會被凍結兩次
        _drafts.MarkSubmitted(transaction, request.Draft);
        long id = transaction.Int64(
            """
            INSERT INTO submission (account_id, identity_id, draft_id, content_hash, size, envelope, header_message_id,
                                    identity_version, outgoing_version, send_action, source_message_id, reply_kind,
                                    subject, recipients, is_delayed, state, copy_policy, created_at)
            VALUES (@account, @identity, @draft, @content, @size, @envelope, @messageId,
                    @identityVersion, @outgoingVersion, @action, @source, @replyKind,
                    @subject, @recipients, @delayed, @state, @policy, @now)
            RETURNING id
            """,
            ("@account", account),
            ("@identity", request.Identity.Value),
            ("@draft", request.Draft.Value),
            ("@content", request.Content.Value),
            ("@size", request.Size),
            ("@envelope", SubmissionSql.Envelope(request.Envelope)),
            ("@messageId", messageId),
            ("@identityVersion", identityVersion),
            ("@outgoingVersion", accountFacts.OutgoingVersion),
            ("@action", SubmissionSql.Name(request.Action)),
            ("@source", request.SourceMessage?.Value),
            ("@replyKind", request.ReplyKind is { } kind ? SubmissionSql.Name(kind) : null),
            ("@subject", request.Subject),
            ("@recipients", SubmissionSql.Recipients(request.Recipients)),
            ("@delayed", request.SendAt.HasValue),
            ("@state", SubmissionSql.Name(state)),
            ("@policy", SubmissionSql.Name(policy)),
            ("@now", now));
        if (dueAt is { } due)
        {
            InsertSchedule(transaction, id, due, now);
        }

        _notifier.NotifyAfter(transaction);
        LogCreated(id, account, state);
        return new SubmissionId(id);
    }

    /// <summary>立即寄送：排程中（同一個交易取消它的排程）或排程已錯過與還原的需要處理改為待送出。</summary>
    public SubmissionCommandResult SendNow(IWriteTransaction transaction, SubmissionId submission) =>
        Command(transaction, submission, SubmissionEvent.SendNow, (row, transition) =>
        {
            if (row.State == SubmissionState.Scheduled)
            {
                CancelSchedules(transaction, row.Id);
            }

            ToQueued(transaction, row);
            return Completed(transition);
        });

    /// <summary>
    /// 返回草稿：刪除寄送（它的寄送排程隨之刪除），草稿回到編輯中並重新建立本機草稿郵件。結果帶有草稿。
    /// </summary>
    /// <exception cref="InvalidOperationException">寄送已沒有它的草稿；草稿參與者擲出的也原樣交給呼叫端。</exception>
    public SubmissionCommandResult ReturnToDraft(IWriteTransaction transaction, SubmissionId submission) =>
        Command(transaction, submission, SubmissionEvent.ReturnToDraft, (row, transition) => Delete(transaction, row, transition));

    /// <summary>
    /// 捨棄需要處理的寄送：刪除寄送，草稿回到編輯中；呼叫端接著以草稿的捨棄刪除結果中的草稿。
    /// </summary>
    /// <exception cref="InvalidOperationException">寄送已沒有它的草稿；草稿參與者擲出的也原樣交給呼叫端。</exception>
    public SubmissionCommandResult Discard(IWriteTransaction transaction, SubmissionId submission) =>
        Command(transaction, submission, SubmissionEvent.Discard, (row, transition) => Delete(transaction, row, transition));

    /// <summary>
    /// 變更延後寄送的時間：取消等待中的寄送排程，以新的時間建立一個。還原的需要處理以同樣的方式重新選擇寄送時間：
    /// 改為排程中的延後寄送、嘗試次數歸零。
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sendAt"/> 不晚於現在。</exception>
    public SubmissionCommandResult Reschedule(IWriteTransaction transaction, SubmissionId submission, DateTimeOffset sendAt)
    {
        long now = Now();
        long due = sendAt.ToUnixTimeMilliseconds();
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(due, now, nameof(sendAt));
        return Command(transaction, submission, SubmissionEvent.Reschedule, (row, transition) =>
        {
            if (row.State == SubmissionState.NeedsAttention)
            {
                UpdateWhere(
                    transaction,
                    row,
                    $"state = '{SubmissionSql.Scheduled}', attention_reason = NULL, is_delayed = 1, attempts = 0, next_attempt_at = NULL");
            }

            CancelSchedules(transaction, row.Id);
            InsertSchedule(transaction, row.Id, due, now);
            return Completed(transition);
        });
    }

    /// <summary>
    /// 重試需要處理的寄送：回到待送出、嘗試次數歸零。原因是帳號已停用或寄件設定已改變時，凍結的身分與寄件設定版本
    /// 更新為目前的版本（身分已不存在時保留原本的版本，下一次提交前檢查以寄件者已被刪除擋下）。
    /// </summary>
    public SubmissionCommandResult Retry(IWriteTransaction transaction, SubmissionId submission) =>
        Command(transaction, submission, SubmissionEvent.Retry, (row, transition) =>
        {
            if (row.AttentionReason is SubmissionAttentionReason.AccountDisabled or SubmissionAttentionReason.OutgoingSettingsChanged)
            {
                transaction.Execute(
                    """
                    UPDATE submission
                    SET identity_version = coalesce(
                            (SELECT i.version FROM identity i WHERE i.id = submission.identity_id AND i.account_id = submission.account_id),
                            identity_version),
                        outgoing_version = (SELECT a.outgoing_version FROM account a WHERE a.id = submission.account_id)
                    WHERE id = @id
                    """,
                    ("@id", row.Id));
            }

            ToQueued(transaction, row);
            return Completed(transition);
        });

    /// <summary>使用者確認結果待確認的郵件已經寄出：改為已接受（寄件副本依政策開始、記下送出後的處理、刪除草稿）。</summary>
    public SubmissionCommandResult ConfirmSent(IWriteTransaction transaction, SubmissionId submission) =>
        Command(transaction, submission, SubmissionEvent.ConfirmSent, (row, transition) =>
        {
            Accept(transaction, row, serverResponse: null, found: null);
            return Completed(transition);
        });

    /// <summary>重新寄送結果待確認的郵件：以同一份快照與 Message-ID 回到待送出、嘗試次數歸零。</summary>
    public SubmissionCommandResult Resend(IWriteTransaction transaction, SubmissionId submission) =>
        Command(transaction, submission, SubmissionEvent.Resend, (row, transition) =>
        {
            ToQueued(transaction, row);
            return Completed(transition);
        });

    /// <summary>
    /// 核對在寄件備份中找到 Message-ID 完全相同的郵件：結果待確認改為已接受，找到的那一份就是寄件副本（寄件副本直接完成）。
    /// </summary>
    /// <exception cref="InvalidOperationException">找到的資料夾不屬於寄送的帳號。</exception>
    public SubmissionCommandResult CompleteWithFoundCopy(IWriteTransaction transaction, SubmissionId submission, FoundSentCopy copy)
    {
        ArgumentNullException.ThrowIfNull(copy);
        return Command(transaction, submission, SubmissionEvent.ReconciliationFound, (row, transition) =>
        {
            if (transaction.Int64OrNull(
                    "SELECT 1 FROM folder WHERE id = @folder AND account_id = @account",
                    ("@folder", copy.Folder.Value),
                    ("@account", row.Account)) is null)
            {
                throw new InvalidOperationException("The sent copy must be in a folder of the submission's account.");
            }

            Accept(transaction, row, serverResponse: null, found: copy);
            return Completed(transition);
        });
    }

    /// <summary>
    /// 開啟或關閉帳號的寄件暫停。暫停時待送出的寄送不開始提交，排程到期照常改為待送出。
    /// </summary>
    /// <returns>帳號存在時為真。</returns>
    public bool SetSendingPaused(IWriteTransaction transaction, AccountId account, bool paused)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        if (transaction.Execute("UPDATE account SET sending_paused = @paused WHERE id = @account", ("@paused", paused), ("@account", account.Value)) == 0)
        {
            return false;
        }

        // 只影響寄送，以寄送的通知告知待寄匣與寄送工作者；不當成帳號的變更，清單與資料夾窗格不必重新讀取
        _notifier.NotifyAfter(transaction);
        LogPaused(account.Value, paused);
        return true;
    }

    private static SubmissionCommandResult Completed(SubmissionTransition transition, DraftId? draft = null) =>
        new(SubmissionCommandStatus.Completed, transition.Next, draft);

    private static SubmissionFacts Facts(SubmissionRow row) => new(row.State, row.AttentionReason, row.IsDelayed, row.Attempts);

    /// <summary>以目前狀態為條件寫入；同一個交易剛讀到的狀態一定成立，不成立就是程式的錯誤。</summary>
    private static void UpdateWhere(IWriteTransaction transaction, SubmissionRow row, string assignments, params (string Name, object? Value)[] parameters)
    {
        // 指派的內容是這個類別中的常數，值一律以參數傳遞
        string sql = $"UPDATE submission SET {assignments} WHERE id = @id AND state = @current";
        if (transaction.Execute(sql, [.. parameters, ("@id", row.Id), ("@current", SubmissionSql.Name(row.State))]) != 1)
        {
            throw new InvalidOperationException("The submission changed state within the transaction.");
        }
    }

    private static void InsertSchedule(IWriteTransaction transaction, long submission, long dueAt, long now) =>
        transaction.Execute(
            $"INSERT INTO schedule (kind, owner_id, due_at, state, created_at) VALUES (@kind, @owner, @due, '{SubmissionSql.SchedulePending}', @now)",
            ("@kind", SendScheduleHandler.ScheduleKind),
            ("@owner", submission),
            ("@due", dueAt),
            ("@now", now));

    private static void CancelSchedules(IWriteTransaction transaction, long submission) =>
        transaction.Execute(
            $"UPDATE schedule SET state = '{SubmissionSql.ScheduleCancelled}' WHERE kind = @kind AND owner_id = @owner AND state = '{SubmissionSql.SchedulePending}'",
            ("@kind", SendScheduleHandler.ScheduleKind),
            ("@owner", submission));

    private static SubmissionRow? Read(IWriteTransaction transaction, SubmissionId submission) =>
        transaction.Query($"SELECT {RowColumns} FROM submission WHERE id = @id", SubmissionRow.Map, ("@id", submission.Value)).FirstOrDefault();

    private long Now() => _time.GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>讀出寄送、決定轉換；允許時執行寫入並登記通知，不允許時回報目前的狀態。</summary>
    private SubmissionCommandResult Command(
        IWriteTransaction transaction,
        SubmissionId submission,
        SubmissionEvent submissionEvent,
        Func<SubmissionRow, SubmissionTransition, SubmissionCommandResult> apply)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        if (Read(transaction, submission) is not { } row)
        {
            LogNotFound(submission.Value, submissionEvent);
            return new SubmissionCommandResult(SubmissionCommandStatus.NotFound, null);
        }

        SubmissionTransition transition = SubmissionRules.Decide(Facts(row), submissionEvent);
        if (!transition.IsAllowed)
        {
            LogNotAllowed(row.Id, submissionEvent, row.State);
            return new SubmissionCommandResult(SubmissionCommandStatus.NotAllowed, row.State);
        }

        SubmissionCommandResult result = apply(row, transition);
        _notifier.NotifyAfter(transaction);
        LogTransition(row, submissionEvent, transition);
        return result;
    }

    /// <summary>回到待送出：清除需要處理的原因與結果待確認時的核對、嘗試次數歸零、立即可以開始。</summary>
    private static void ToQueued(IWriteTransaction transaction, SubmissionRow row) =>
        UpdateWhere(
            transaction,
            row,
            $"state = '{SubmissionSql.Queued}', attention_reason = NULL, attempts = 0, next_attempt_at = NULL, reconcile_state = NULL, reconciled_at = NULL");

    private SubmissionCommandResult Delete(IWriteTransaction transaction, SubmissionRow row, SubmissionTransition transition)
    {
        DraftId draft = row.Draft is { } id ? new DraftId(id) : throw new InvalidOperationException("The submission no longer has its draft.");

        // 寄送排程由資料庫的觸發程序隨寄送刪除
        if (transaction.Execute("DELETE FROM submission WHERE id = @id AND state = @current", ("@id", row.Id), ("@current", SubmissionSql.Name(row.State))) != 1)
        {
            throw new InvalidOperationException("The submission changed state within the transaction.");
        }

        _drafts.ReturnToEditing(transaction, draft);
        return Completed(transition, draft);
    }

    /// <summary>
    /// 改為已接受：記下接受的時間與伺服器的回應、清除最後的錯誤、核對的進度與草稿的參照，寄件副本依政策改為不需要或等待
    /// （等待的寄件副本在一段時間後才核對）；核對找到時寄件副本直接完成並記下找到的那一份。
    /// 有來源郵件而且要標記或封存時記下送出後的處理尚未完成。最後刪除草稿（有伺服器副本時成為待刪除的墓碑）。
    /// </summary>
    private void Accept(IWriteTransaction transaction, SubmissionRow row, string? serverResponse, FoundSentCopy? found)
    {
        long now = Now();
        SentCopyState copyState = found is null ? SubmissionRules.CopyStateWhenAccepted(row.CopyPolicy) : SentCopyState.Done;
        long? copyNext = copyState == SentCopyState.Pending ? now + (long)SubmissionRules.SentCopyCheckDelay.TotalMilliseconds : null;
        UpdateWhere(
            transaction,
            row,
            $"""
            state = '{SubmissionSql.Accepted}', attention_reason = NULL, next_attempt_at = NULL, accepted_at = @now,
            server_response = @response, error_category = NULL, error_reason = NULL, error_code = NULL, rejected_recipients = NULL,
            reconcile_state = NULL, reconciled_at = NULL, draft_id = NULL, copy_state = @copyState, copy_next_attempt_at = @copyNext,
            copy_folder_id = @folder, copy_uid_validity = @epoch, copy_uid = @uid,
            post_send_pending = (source_message_id IS NOT NULL AND (reply_kind IS NOT NULL OR send_action = 'send_and_archive'))
            """,
            ("@now", now),
            ("@response", serverResponse),
            ("@copyState", SubmissionSql.Name(copyState)),
            ("@copyNext", copyNext),
            ("@folder", found?.Folder.Value),
            ("@epoch", (long?)found?.UidValidity),
            ("@uid", (long?)found?.Uid));
        if (row.Draft is { } draft)
        {
            _drafts.CompleteSent(transaction, new DraftId(draft));
        }
    }

    private void LogTransition(SubmissionRow row, SubmissionEvent submissionEvent, SubmissionTransition transition)
    {
        if (transition.Next is not { } next)
        {
            LogDeleted(row.Id, row.Account, submissionEvent, row.State);
        }
        else if (transition.AttentionReason is { } reason)
        {
            LogNeedsAttention(row.Id, row.Account, submissionEvent, row.State, reason);
        }
        else
        {
            LogTransitioned(row.Id, row.Account, submissionEvent, row.State, next);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Submission {Submission} of account {Account} was frozen as {State}")]
    private partial void LogCreated(long submission, long account, SubmissionState state);

    [LoggerMessage(Level = LogLevel.Information, Message = "Submission {Submission} of account {Account}: {Event} moved it from {From} to {To}")]
    private partial void LogTransitioned(long submission, long account, SubmissionEvent @event, SubmissionState from, SubmissionState to);

    [LoggerMessage(Level = LogLevel.Information, Message = "Submission {Submission} of account {Account}: {Event} moved it from {From} to needing attention ({Reason})")]
    private partial void LogNeedsAttention(long submission, long account, SubmissionEvent @event, SubmissionState from, SubmissionAttentionReason reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Submission {Submission} of account {Account}: {Event} deleted it in state {From}")]
    private partial void LogDeleted(long submission, long account, SubmissionEvent @event, SubmissionState from);

    [LoggerMessage(Level = LogLevel.Information, Message = "Submission {Submission}: {Event} is not allowed in state {State}")]
    private partial void LogNotAllowed(long submission, SubmissionEvent @event, SubmissionState state);

    [LoggerMessage(Level = LogLevel.Information, Message = "Submission {Submission}: {Event} found no such submission")]
    private partial void LogNotFound(long submission, SubmissionEvent @event);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sending of account {Account} paused: {Paused}")]
    private partial void LogPaused(long account, bool paused);

    /// <summary>決定轉換與提交所需的一列寄送。</summary>
    private sealed record SubmissionRow(
        long Id,
        long Account,
        long? Identity,
        long? Draft,
        string ContentHash,
        long Size,
        string Envelope,
        string MessageId,
        long IdentityVersion,
        long OutgoingVersion,
        SubmissionState State,
        SubmissionAttentionReason? AttentionReason,
        bool IsDelayed,
        int Attempts,
        long? NextAttemptAt,
        SentCopyPolicy CopyPolicy)
    {
        public static SubmissionRow Map(SqliteDataReader r) => new(
            r.GetInt64(0),
            r.GetInt64(1),
            r.Int64OrNull(2),
            r.Int64OrNull(3),
            r.GetString(4),
            r.GetInt64(5),
            r.GetString(6),
            r.GetString(7),
            r.GetInt64(8),
            r.GetInt64(9),
            SubmissionSql.ParseState(r.GetString(10)),
            r.StringOrNull(11) is { } reason ? SubmissionSql.ParseAttentionReason(reason) : null,
            r.Boolean(12),
            checked((int)r.GetInt64(13)),
            r.Int64OrNull(14),
            SubmissionSql.ParseCopyPolicy(r.GetString(15)));
    }
}
