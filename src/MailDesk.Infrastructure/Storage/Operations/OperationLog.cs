using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Storage.Operations;

/// <summary>
/// 操作日誌的寫入端：建立批次與操作，以及執行者、復原與需要處理所用的每一種狀態轉換。
/// 每個方法都在呼叫端提供的寫入交易中執行，並把受影響的郵件記進交易的待重算集合，
/// 所以意圖、它的效果與投影一定在同一個交易中寫入。
/// </summary>
/// <remarks>
/// 這個類別必須和郵件儲存在同一個容器中使用：重算由郵件儲存作為交易參與者在提交前執行。
/// 同一個交易中寫入的時間戳記都相同，取自建構時給的時間來源。
/// </remarks>
public sealed class OperationLog
{
    private readonly TimeProvider _time;

    /// <param name="timeProvider">建立、結束與下次嘗試時間的來源。</param>
    public OperationLog(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _time = timeProvider;
    }

#pragma warning disable CA1822 // 這個類別由相依注入提供，公開的轉換一律是實例方法，即使其中幾個不需要時間來源

    /// <summary>建立一個批次。批次本身沒有效果，要有操作才會出現在活動明細與需要處理中。</summary>
    /// <param name="transaction">寫入交易。</param>
    /// <param name="action">產生批次的動作名稱，供介面說明；不得為空。</param>
    /// <param name="threadCount">動作處理的討論串數。</param>
    /// <param name="source">來源。</param>
    /// <param name="ruleName">來源是規則時，規則的名稱（活動明細以它說明）；其他來源不得指定。</param>
    /// <returns>批次的識別碼。</returns>
    /// <exception cref="ArgumentException">來源是規則而沒有名稱，或其他來源指定了名稱。</exception>
    public long CreateBatch(IWriteTransaction transaction, string action, int threadCount, OperationSource source, string? ruleName = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(action);
        ArgumentOutOfRangeException.ThrowIfNegative(threadCount);
        if ((source == OperationSource.Rule) == string.IsNullOrEmpty(ruleName))
        {
            throw new ArgumentException("Exactly the batches written by a rule name the rule.", nameof(ruleName));
        }

        return transaction.Int64(
            "INSERT INTO operation_batch (action, thread_count, source, created_at, rule_name) VALUES (@action, @count, @source, @now, @rule) RETURNING id",
            ("@action", action),
            ("@count", (long)threadCount),
            ("@source", OperationSql.Name(source)),
            ("@now", OperationWrites.Now(transaction, _time)),
            ("@rule", ruleName));
    }

    /// <summary>
    /// 把計畫中的一個操作寫入日誌，狀態是等待中，並讓它的目標郵件重算。
    /// </summary>
    /// <param name="transaction">寫入交易。</param>
    /// <param name="batch">所屬批次。</param>
    /// <param name="operation">計畫中的操作；它的世代為空時目標是待定副本。</param>
    /// <param name="dependsOn">
    /// 產生目標那份待定副本的搬移操作；<paramref name="operation"/> 的目標是已確認的副本時必須是 <see langword="null"/>，
    /// 是待定副本時必須給值。
    /// </param>
    /// <returns>操作的識別碼。</returns>
    /// <exception cref="ArgumentException">相依的操作與目標的來源不符。</exception>
    /// <exception cref="InvalidOperationException">
    /// 批次不存在，或目標的郵件、資料夾、目的地、標籤、相依的操作不屬於這個操作的帳號。
    /// </exception>
    public long Append(IWriteTransaction transaction, long batch, PlannedOperation operation, long? dependsOn = null)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (dependsOn.HasValue != (operation.Epoch is null))
        {
            throw new ArgumentException("An operation names the move that produced its targets exactly when its targets are pending copies.", nameof(dependsOn));
        }

        long account = operation.Account.Value;
        SetFlagIntent? flag = operation.Intent as SetFlagIntent;
        SetLabelIntent? label = operation.Intent as SetLabelIntent;
        MoveIntent? move = operation.Intent as MoveIntent;
        Verify(transaction, account, operation.Folder, label?.Label, move?.Destination);
        VerifyMessages(transaction, account, operation.Targets.Select(t => t.Message.Value));
        if (dependsOn is { } producer
            && transaction.Int64OrNull(
                $"SELECT 1 FROM operation WHERE id = @id AND account_id = @account AND kind = '{OperationSql.Move}'",
                ("@id", producer),
                ("@account", account)) is null)
        {
            throw new InvalidOperationException("An operation can only depend on a move of its own account.");
        }

        long id = transaction.Int64(
            """
            INSERT INTO operation (account_id, batch_id, kind, folder_id, uid_validity, flag, value, label_id, destination_id, through_uid, depends_on, created_at)
            VALUES (@account, @batch, @kind, @folder, @epoch, @flag, @value, @label, @destination, @through, @dependsOn, @now)
            RETURNING id
            """,
            ("@account", account),
            ("@batch", batch),
            ("@kind", OperationSql.Name(Kind(operation.Intent))),
            ("@folder", operation.Folder.Value),
            ("@epoch", (long?)operation.Epoch),
            ("@flag", flag is null ? null : OperationSql.Name(flag.Flag)),
            ("@value", flag?.Value ?? label?.Value),
            ("@label", label?.Label.Value),
            ("@destination", move?.Destination.Value),
            ("@through", operation.Intent is EmptyFolderIntent empty ? (long?)empty.ThroughUid : null),
            ("@dependsOn", dependsOn),
            ("@now", OperationWrites.Now(transaction, _time)));

        foreach (OperationTarget target in operation.Targets)
        {
            transaction.Execute(
                "INSERT INTO operation_target (operation_id, message_id, uid, previous, previous_labels) VALUES (@operation, @message, @uid, @previous, @labels)",
                ("@operation", id),
                ("@message", target.Message.Value),
                ("@uid", target.Copy is ConfirmedCopy copy ? (long)copy.Uid : null),
                ("@previous", target.Previous),
                ("@labels", target.PreviousLabels is null ? null : OperationRows.Json(target.PreviousLabels)));
        }

        OperationWrites.Touch(transaction, operation.Targets.Select(t => t.Message.Value));
        return id;
    }

    /// <summary>
    /// 記錄一個本機封存的操作。本機封存沒有伺服器，效果在呼叫之前已經套用在本機副本上，所以操作直接以完成的狀態寫入：
    /// 沒有世代，目標沒有 UID、結果是已套用。執行者、投影、活動明細與需要處理只看未結束與失敗的操作，不會處理它；
    /// 復原以它記下的原本的值與來源資料夾還原本機副本。完成的操作照常在保留期限之後被背景維護刪除。
    /// </summary>
    /// <param name="transaction">寫入交易。</param>
    /// <param name="batch">所屬批次。</param>
    /// <param name="account">本機封存帳號。</param>
    /// <param name="folder">目標本機副本原本所在的資料夾。</param>
    /// <param name="intent">設定已讀或星號，或搬移到同一個本機封存的另一個資料夾。</param>
    /// <param name="targets">目標郵件；設定旗標時帶有原本的值，搬移時沒有。</param>
    /// <returns>操作的識別碼。</returns>
    /// <exception cref="ArgumentException">意圖不是設定已讀、星號或搬移，沒有目標，或原本的值與意圖不符。</exception>
    /// <exception cref="InvalidOperationException">帳號不是本機封存，或資料夾、目的地、目標的郵件不屬於它。</exception>
    public long RecordLocal(IWriteTransaction transaction, long batch, AccountId account, FolderId folder, OperationIntent intent, IReadOnlyList<(MessageId Message, bool? Previous)> targets)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(targets);
        SetFlagIntent? flag = intent as SetFlagIntent;
        MoveIntent? move = intent as MoveIntent;
        if ((flag is null && move is null) || flag?.Flag is MailFlagKind.Answered or MailFlagKind.Forwarded)
        {
            throw new ArgumentException("A local archive operation sets the read or starred flag, or moves a copy.", nameof(intent));
        }

        if (targets.Count == 0 || targets.Any(target => target.Previous.HasValue != (flag is not null)))
        {
            throw new ArgumentException("A local archive operation has targets, and setting a flag records each previous value.", nameof(targets));
        }

        if (transaction.Int64OrNull("SELECT 1 FROM account WHERE id = @id AND kind = 'local_archive'", ("@id", account.Value)) is null)
        {
            throw new InvalidOperationException("Only operations of the local archive are recorded as already completed.");
        }

        Verify(transaction, account.Value, folder, move?.Destination);
        VerifyMessages(transaction, account.Value, targets.Select(t => t.Message.Value));
        long now = OperationWrites.Now(transaction, _time);
        long id = transaction.Int64(
            $"""
            INSERT INTO operation (account_id, batch_id, kind, state, folder_id, flag, value, destination_id, created_at, finished_at)
            VALUES (@account, @batch, @kind, '{OperationSql.Done}', @folder, @flag, @value, @destination, @now, @now)
            RETURNING id
            """,
            ("@account", account.Value),
            ("@batch", batch),
            ("@kind", OperationSql.Name(flag is null ? OperationKind.Move : OperationKind.SetFlag)),
            ("@folder", folder.Value),
            ("@flag", flag is null ? null : OperationSql.Name(flag.Flag)),
            ("@value", flag?.Value),
            ("@destination", move?.Destination.Value),
            ("@now", now));
        foreach ((MessageId message, bool? previous) in targets)
        {
            transaction.Execute(
                $"INSERT INTO operation_target (operation_id, message_id, previous, outcome) VALUES (@operation, @message, @previous, '{OperationSql.Applied}')",
                ("@operation", id),
                ("@message", message.Value),
                ("@previous", previous));
        }

        return id;
    }

    /// <summary>
    /// 帳號中現在可以執行的操作，依建立的順序：等待中而且到了重試的時間、相依的操作已完成、
    /// 目標郵件沒有建立得更早而尚未結束或失敗的操作。
    /// </summary>
    /// <remarks>執行其中一個之後其餘可能不再可以執行（例如它失敗了，擋住同一封郵件之後的操作），所以每執行一個就重新取得。</remarks>
    public IReadOnlyList<LoggedOperation> ReadRunnable(IWriteTransaction transaction, AccountId account) =>
        Load(
            transaction,
            transaction.Query(
                OperationRows.RunnableIdsSql,
                r => r.GetInt64(0),
                ("@account", account.Value),
                ("@now", _time.GetUtcNow().ToUnixTimeMilliseconds())));

    /// <summary>帳號中送出中的操作，依建立的順序；重新啟動或連線中斷之後要先核對它們的結果。</summary>
    public IReadOnlyList<LoggedOperation> ReadSending(IWriteTransaction transaction, AccountId account) =>
        Load(
            transaction,
            transaction.Query(
                $"SELECT id FROM operation WHERE account_id = @account AND state = '{OperationSql.Sending}' ORDER BY id",
                r => r.GetInt64(0),
                ("@account", account.Value)));

    /// <summary>讀出一個操作與它的目標；不存在時為 <see langword="null"/>。</summary>
    public LoggedOperation? Read(IWriteTransaction transaction, long operation) =>
        Load(transaction, [operation]).FirstOrDefault();

    /// <summary>
    /// 讀出一個批次的所有操作（含已經結束的）與它們的目標，依識別碼排序；批次已經沒有操作時是空的。
    /// </summary>
    /// <remarks>
    /// 復原在寫入交易中以它取得批次當時的狀態：操作的狀態在執行者手上會繼續改變，
    /// 所以取消與反向要依這裡讀到的狀態決定，不能用交易之外讀到的結果。
    /// </remarks>
    public IReadOnlyList<LoggedOperation> ReadBatch(IWriteTransaction transaction, long batch) =>
        Load(
            transaction,
            transaction.Query(
                "SELECT id FROM operation WHERE batch_id = @batch ORDER BY id",
                r => r.GetInt64(0),
                ("@batch", batch)));

    /// <summary>
    /// 送出非冪等的命令之前，把操作改為送出中並寫入核對需要的資料。投影不變，所以不重算。
    /// </summary>
    /// <param name="transaction">寫入交易。</param>
    /// <param name="operation">操作。</param>
    /// <param name="destinationUidNext">送出之前目的資料夾的 UIDNEXT；只有搬移有，而且一定要有。</param>
    /// <exception cref="InvalidOperationException">操作不是等待中，或核對資料與種類不符。</exception>
    public void BeginSending(IWriteTransaction transaction, long operation, long? destinationUidNext = null)
    {
        LoggedOperation row = Require(transaction, operation);
        if (row.State != OperationState.Pending)
        {
            throw new InvalidOperationException("Only a pending operation starts sending.");
        }

        if (destinationUidNext.HasValue != (row.Kind == OperationKind.Move))
        {
            throw new InvalidOperationException("A move records the destination's UIDNEXT before it is sent; other kinds record none.");
        }

        transaction.Execute(
            $"UPDATE operation SET state = '{OperationSql.Sending}', destination_uid_next = @next WHERE id = @id",
            ("@next", destinationUidNext),
            ("@id", operation));
    }

    /// <summary>沒有 MOVE 的伺服器上，記錄複製退回路徑完成到哪一步；重新開始時從下一步繼續。</summary>
    /// <exception cref="InvalidOperationException">操作不是送出中的搬移。</exception>
    public void RecordProgress(IWriteTransaction transaction, long operation, MoveProgress progress)
    {
        if (transaction.Execute(
                $"UPDATE operation SET progress = @progress WHERE id = @id AND kind = '{OperationSql.Move}' AND state = '{OperationSql.Sending}'",
                ("@progress", OperationSql.Name(progress)),
                ("@id", operation)) == 0)
        {
            throw new InvalidOperationException("Only a move that is being sent records its progress.");
        }
    }

    /// <summary>
    /// 完成設定旗標、設定標籤、永久刪除與清空資料夾：在同一個交易中寫入已確認狀態、記下每個目標的結果、
    /// 把操作改為完成，並讓目標郵件重算。
    /// </summary>
    /// <param name="transaction">寫入交易。</param>
    /// <param name="operation">操作。</param>
    /// <param name="outcomes">目標識別碼對應的結果；沒有列出的目標視為已套用。</param>
    /// <exception cref="InvalidOperationException">操作已經結束，或它是搬移（搬移以離開來源與繫結兩步完成）。</exception>
    public void Complete(IWriteTransaction transaction, long operation, IReadOnlyDictionary<long, TargetOutcome>? outcomes = null)
    {
        LoggedOperation row = Placed(transaction, operation);
        if (row.Kind == OperationKind.Move)
        {
            throw new InvalidOperationException("A move completes with MoveLeftSource and BindMove.");
        }

        long now = OperationWrites.Now(transaction, _time);
        Dictionary<long, TargetOutcome> resolved = Resolve(row, outcomes);
        long[] applied = [.. row.Targets.Where(t => resolved[t.Id] == TargetOutcome.Applied && t.Uid is not null).Select(t => t.Uid!.Value)];
        switch (row.Kind)
        {
            case OperationKind.SetFlag:
                long bit = OperationSql.Bit(row.Flag!.Value);
                transaction.Execute(
                    $"""
                    UPDATE placement SET flags = {(row.Value!.Value ? "flags | @bit" : "flags & ~@bit")}
                    WHERE folder_id = @folder AND uid_validity = @epoch AND uid IN (SELECT value FROM json_each(@uids))
                    """,
                    ("@bit", bit),
                    ("@folder", row.Folder!.Value.Value),
                    ("@epoch", row.Epoch!.Value),
                    ("@uids", MailSql.JsonArray(applied)));
                break;
            case OperationKind.SetLabel:
                string messages = MailSql.JsonArray(
                    row.Targets.Where(t => resolved[t.Id] == TargetOutcome.Applied).Select(t => t.Message.Value).Distinct());
                transaction.Execute(
                    row.Value!.Value
                        ? """
                          INSERT INTO message_label (message_id, label_id) SELECT value, @label FROM json_each(@messages) WHERE true
                          ON CONFLICT (message_id, label_id) DO NOTHING
                          """
                        : "DELETE FROM message_label WHERE label_id = @label AND message_id IN (SELECT value FROM json_each(@messages))",
                    ("@label", row.Label!.Value.Value),
                    ("@messages", messages));
                break;
            default:
                transaction.Execute(
                    "DELETE FROM placement WHERE folder_id = @folder AND uid_validity = @epoch AND uid IN (SELECT value FROM json_each(@uids))",
                    ("@folder", row.Folder!.Value.Value),
                    ("@epoch", row.Epoch!.Value),
                    ("@uids", MailSql.JsonArray(applied)));
                break;
        }

        WriteOutcomes(transaction, resolved);
        Finish(transaction, operation, OperationSql.Done, now);
        OperationWrites.Touch(transaction, row.Targets.Select(t => t.Message.Value));
    }

    /// <summary>
    /// 搬移在伺服器上完成：操作改為等待目的地，郵件以待定副本出現在目的資料夾。
    /// 目標的結果等到繫結時才確定，只有這一步就略過的目標（目標副本已不存在）現在記下。
    /// </summary>
    /// <remarks>
    /// 來源副本的已確認狀態留到繫結時才移除：投影要靠它算出待定副本，待定副本的旗標就是它被移走時的旗標。
    /// 這段期間來源的同步若先發現副本已不在，投影就回到郵件真正的所在，不會憑空多出一份。
    /// </remarks>
    /// <param name="transaction">寫入交易。</param>
    /// <param name="operation">搬移操作。</param>
    /// <param name="outcomes">只用來指出略過的目標；沒有列出的目標視為已在伺服器上搬移。</param>
    /// <exception cref="InvalidOperationException">操作不是未結束的搬移。</exception>
    public void MoveLeftSource(IWriteTransaction transaction, long operation, IReadOnlyDictionary<long, TargetOutcome>? outcomes = null)
    {
        LoggedOperation row = Placed(transaction, operation);
        if (row.Kind != OperationKind.Move)
        {
            throw new InvalidOperationException("Only a move leaves its source folder.");
        }

        OperationWrites.Now(transaction, _time);
        Dictionary<long, TargetOutcome> resolved = Resolve(row, outcomes);
        WriteOutcomes(transaction, resolved.Where(o => o.Value != TargetOutcome.Applied).ToDictionary());
        transaction.Execute(
            $"UPDATE operation SET state = '{OperationSql.AwaitingDestination}', next_attempt_at = NULL WHERE id = @id",
            ("@id", operation));
        OperationWrites.Touch(transaction, row.Targets.Select(t => t.Message.Value));
    }

    /// <summary>
    /// 繫結：同步在目的資料夾看到新的副本之後，移除來源副本的已確認狀態、記下每個目標繫結到的副本、
    /// 把操作改為完成，並把相依操作的世代與目標 UID 填上。目標與新副本依 <see cref="PairMoved"/> 配對；
    /// 沒有配對到副本的目標記為略過，相依操作中只指向沒有繫結的郵件的目標一併移除；相依操作因此沒有目標時取消。
    /// </summary>
    /// <param name="transaction">寫入交易。</param>
    /// <param name="operation">搬移操作。</param>
    /// <param name="arrived">每封目標郵件在目的資料夾的新副本（UID 不小於送出前記錄的 UIDNEXT）；都在同一個世代。</param>
    /// <returns>繫結到副本的目標數。</returns>
    /// <exception cref="ArgumentException">新副本不在同一個世代。</exception>
    /// <exception cref="InvalidOperationException">操作不是未結束的搬移。</exception>
    public int BindMove(IWriteTransaction transaction, long operation, IReadOnlyDictionary<MessageId, IReadOnlyList<BoundCopy>> arrived)
    {
        ArgumentNullException.ThrowIfNull(arrived);
        LoggedOperation row = Placed(transaction, operation);
        if (row.Kind != OperationKind.Move)
        {
            throw new InvalidOperationException("Only a move binds copies in a destination folder.");
        }

        if (arrived.Values.SelectMany(copies => copies).Select(c => c.Epoch).Distinct().Count() > 1)
        {
            throw new ArgumentException("Every bound copy is in the same epoch of the destination folder.", nameof(arrived));
        }

        Dictionary<long, BoundCopy> bound = PairMoved(row, arrived);
        long now = OperationWrites.Now(transaction, _time);
        transaction.Execute(
            "DELETE FROM placement WHERE folder_id = @folder AND uid_validity = @epoch AND uid IN (SELECT value FROM json_each(@uids))",
            ("@folder", row.Folder!.Value.Value),
            ("@epoch", row.Epoch!.Value),
            ("@uids", MailSql.JsonArray(row.Targets.Where(t => t.Outcome is null && t.Uid is not null).Select(t => t.Uid!.Value))));
        foreach (LoggedTarget target in row.Targets)
        {
            if (bound.TryGetValue(target.Id, out BoundCopy copy))
            {
                transaction.Execute(
                    $"UPDATE operation_target SET outcome = '{OperationSql.Applied}', result_uid_validity = @epoch, result_uid = @uid WHERE id = @id",
                    ("@epoch", copy.Epoch),
                    ("@uid", copy.Uid),
                    ("@id", target.Id));
            }
            else if (target.Outcome is null)
            {
                transaction.Execute($"UPDATE operation_target SET outcome = '{OperationSql.Skipped}' WHERE id = @id", ("@id", target.Id));
            }
        }

        Finish(transaction, operation, OperationSql.Done, now);
        BindDependents(
            transaction,
            operation,
            row.Targets.Where(t => bound.ContainsKey(t.Id)).ToLookup(t => t.Message, t => bound[t.Id]),
            now);
        OperationWrites.Touch(transaction, row.Targets.Select(t => t.Message.Value));
        return bound.Count;
    }

    /// <summary>
    /// 搬移的目標與目的地新副本的配對：同一封郵件的目標依來源 UID、新副本依目的地 UID 的順序一一配對，
    /// 多出來的目標沒有副本。伺服器依 UID 的順序搬移或複製一組郵件，目的地的 UID 也依同樣的順序配發；
    /// 同一個搬移的目標都來自同一個資料夾，所以即使順序不同，每個目標仍各自得到一份不同的副本，復原時都移回同一個地方。
    /// 只配對還沒有結果、有來源 UID 的目標。
    /// </summary>
    /// <param name="operation">搬移操作。</param>
    /// <param name="arrived">每封目標郵件在目的資料夾的新副本。</param>
    /// <returns>每個配對到副本的目標的識別碼與它的副本。</returns>
    internal static Dictionary<long, BoundCopy> PairMoved(LoggedOperation operation, IReadOnlyDictionary<MessageId, IReadOnlyList<BoundCopy>> arrived)
    {
        var bound = new Dictionary<long, BoundCopy>();
        foreach (IGrouping<MessageId, LoggedTarget> message in operation.Targets
            .Where(t => t.Outcome is null && t.Uid is not null)
            .GroupBy(t => t.Message))
        {
            if (!arrived.TryGetValue(message.Key, out IReadOnlyList<BoundCopy>? copies))
            {
                continue;
            }

            foreach ((LoggedTarget target, BoundCopy copy) in message.OrderBy(t => t.Uid).Zip(copies.OrderBy(c => c.Uid)))
            {
                bound[target.Id] = copy;
            }
        }

        return bound;
    }

    /// <summary>
    /// 記錄一次失敗的嘗試與下次可以嘗試的時間。狀態不變：送出中的操作仍然要先核對再重做。
    /// </summary>
    /// <param name="transaction">寫入交易。</param>
    /// <param name="operation">操作。</param>
    /// <param name="nextAttemptAt">下次可以嘗試的時間；帳號恢復連線後立即重試時為 <see langword="null"/>。</param>
    /// <param name="error">這次的錯誤。</param>
    public void RecordAttempt(IWriteTransaction transaction, long operation, DateTimeOffset? nextAttemptAt, OperationFailure error)
    {
        ArgumentNullException.ThrowIfNull(error);
        transaction.Execute(
            """
            UPDATE operation SET attempts = attempts + 1, next_attempt_at = @next,
                                 error_category = @category, error_reason = @reason, error_code = @code
            WHERE id = @id
            """,
            ("@next", nextAttemptAt?.ToUnixTimeMilliseconds()),
            ("@category", error.Category),
            ("@reason", error.Reason),
            ("@code", error.Code),
            ("@id", operation));
    }

    /// <summary>
    /// 只記錄這次的錯誤：不增加嘗試次數、不改下次嘗試的時間、狀態不變。用於不計入操作失敗的錯誤（網路、驗證、
    /// 暫時無法服務），讓活動明細看得到操作為什麼還沒送出，而重試次數不會被連線問題耗盡。
    /// </summary>
    /// <param name="transaction">寫入交易。</param>
    /// <param name="operation">操作。</param>
    /// <param name="error">這次的錯誤。</param>
    public void RecordError(IWriteTransaction transaction, long operation, OperationFailure error)
    {
        ArgumentNullException.ThrowIfNull(error);
        transaction.Execute(
            "UPDATE operation SET error_category = @category, error_reason = @reason, error_code = @code WHERE id = @id",
            ("@category", error.Category),
            ("@reason", error.Reason),
            ("@code", error.Code),
            ("@id", operation));
    }

    /// <summary>
    /// 把操作改為失敗（需要使用者處理），並取消相依於它的操作。還沒有結果的目標記為失敗。
    /// </summary>
    /// <returns>改為失敗的操作數：操作已經完成或取消時是 0。</returns>
    public int Fail(IWriteTransaction transaction, long operation, OperationFailure error) =>
        OperationWrites.Fail(transaction, [operation], error, OperationWrites.Now(transaction, _time));

    /// <summary>取消一個還沒結束（或失敗）的操作與相依於它的操作；復原等待中的操作與放棄都用它。</summary>
    /// <returns>取消的操作數。</returns>
    public int Cancel(IWriteTransaction transaction, long operation) =>
        OperationWrites.Cancel(transaction, [operation], OperationWrites.Now(transaction, _time));

    /// <summary>
    /// 重試一個批次中失敗的操作：回到等待中、重試次數歸零。世代與資料夾目前的世代不同時，
    /// 先在新的世代以郵件找到目標的副本，找不到的目標移除；沒有剩下任何目標的操作改為取消。
    /// 資料夾、目的地或標籤已經不存在的操作不能重試，維持失敗。
    /// </summary>
    /// <returns>回到等待中的操作識別碼。</returns>
    public IReadOnlyList<long> RetryBatch(IWriteTransaction transaction, long batch)
    {
        long now = OperationWrites.Now(transaction, _time);
        var retried = new List<long>();
        foreach (long id in transaction.Query(
            $"SELECT id FROM operation WHERE batch_id = @batch AND state = '{OperationSql.Failed}' ORDER BY id",
            r => r.GetInt64(0),
            ("@batch", batch)))
        {
            LoggedOperation row = Require(transaction, id);
            if (!CanRetry(row))
            {
                continue;
            }

            if (Remap(transaction, row) == 0 && row.Targets.Count > 0)
            {
                OperationWrites.Cancel(transaction, [id], now);
                continue;
            }

            transaction.Execute(
                $"""
                UPDATE operation
                SET state = '{OperationSql.Pending}', attempts = 0, next_attempt_at = NULL, finished_at = NULL,
                    error_category = NULL, error_reason = NULL, error_code = NULL, progress = NULL, destination_uid_next = NULL
                WHERE id = @id
                """,
                ("@id", id));
            transaction.Execute(
                "UPDATE operation_target SET outcome = NULL, result_uid_validity = NULL, result_uid = NULL WHERE operation_id = @id",
                ("@id", id));
            retried.Add(id);
        }

        OperationWrites.Touch(
            transaction,
            transaction.Query(
                "SELECT DISTINCT message_id FROM operation_target WHERE operation_id IN (SELECT value FROM json_each(@ids))",
                r => r.GetInt64(0),
                ("@ids", MailSql.JsonArray(retried))));
        return retried;
    }

    /// <summary>放棄一個批次：取消它失敗的操作與相依於它們的操作，介面回到已確認狀態。</summary>
    /// <returns>取消的操作數。</returns>
    public int AbandonBatch(IWriteTransaction transaction, long batch) =>
        OperationWrites.Cancel(
            transaction,
            transaction.Query(
                $"SELECT id FROM operation WHERE batch_id = @batch AND state = '{OperationSql.Failed}'",
                r => r.GetInt64(0),
                ("@batch", batch)),
            OperationWrites.Now(transaction, _time));

    /// <summary>
    /// 刪除結束超過 <paramref name="retention"/> 的完成與取消的操作，以及不再有任何操作的批次。
    /// 相依關係是串聯刪除，所以只刪除沒有未結束或失敗的操作相依於它的操作。失敗的操作保留到使用者重試或放棄。
    /// </summary>
    /// <returns>刪除的操作數。</returns>
    public int PurgeFinished(IWriteTransaction transaction, TimeSpan retention)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        DateTimeOffset finishedBefore = _time.GetUtcNow() - retention;
        int deleted = transaction.Execute(
            $"""
            DELETE FROM operation
            WHERE state IN ('{OperationSql.Done}', '{OperationSql.Cancelled}') AND finished_at < @cutoff
              AND NOT EXISTS (SELECT 1 FROM operation d WHERE d.depends_on = operation.id AND d.state IN {OperationSql.UnfinishedOrFailed})
            """,
            ("@cutoff", finishedBefore.ToUnixTimeMilliseconds()));
        transaction.Execute("DELETE FROM operation_batch WHERE NOT EXISTS (SELECT 1 FROM operation o WHERE o.batch_id = operation_batch.id)");
        return deleted;
    }

#pragma warning restore CA1822

    private static OperationKind Kind(OperationIntent intent) => intent switch
    {
        SetFlagIntent => OperationKind.SetFlag,
        SetLabelIntent => OperationKind.SetLabel,
        MoveIntent => OperationKind.Move,
        ExpungeIntent => OperationKind.Expunge,
        EmptyFolderIntent => OperationKind.EmptyFolder,
        _ => throw new ArgumentOutOfRangeException(nameof(intent), intent, null),
    };

    /// <summary>D18：操作的資料夾、目的地與標籤都屬於它的帳號。</summary>
    private static void Verify(IWriteTransaction transaction, long account, params FolderId?[] collections)
    {
        long[] ids = [.. collections.Where(c => c.HasValue).Select(c => c!.Value.Value).Distinct()];
        if (transaction.Int64(
                "SELECT count(*) FROM folder WHERE id IN (SELECT value FROM json_each(@ids)) AND account_id = @account",
                ("@ids", MailSql.JsonArray(ids)),
                ("@account", account)) != ids.Length)
        {
            throw new InvalidOperationException("The folder, destination and label of an operation belong to its account.");
        }
    }

    /// <summary>D18：目標的郵件都屬於操作的帳號。</summary>
    private static void VerifyMessages(IWriteTransaction transaction, long account, IEnumerable<long> messages)
    {
        long[] ids = [.. messages.Distinct()];
        if (transaction.Int64(
                "SELECT count(*) FROM message WHERE id IN (SELECT value FROM json_each(@ids)) AND account_id = @account",
                ("@ids", MailSql.JsonArray(ids)),
                ("@account", account)) != ids.Length)
        {
            throw new InvalidOperationException("Every target of an operation is a message of its account.");
        }
    }

    private static List<LoggedOperation> Load(IWriteTransaction transaction, List<long> ids)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        (string Name, object? Value) parameter = ("@ids", MailSql.JsonArray(ids));
        List<LoggedOperation> operations = transaction.Query(
            $"SELECT {OperationRows.OperationColumns} FROM operation o WHERE o.id IN (SELECT value FROM json_each(@ids)) ORDER BY o.id",
            OperationRows.ReadOperation,
            parameter);
        return OperationRows.Attach(
            operations,
            transaction.Query(
                $"SELECT {OperationRows.TargetColumns} FROM operation_target t WHERE t.operation_id IN (SELECT value FROM json_each(@ids)) ORDER BY t.id",
                OperationRows.ReadTarget,
                parameter));
    }

    private static LoggedOperation Require(IWriteTransaction transaction, long operation) =>
        Load(transaction, [operation]).FirstOrDefault() ?? throw new InvalidOperationException($"Operation {operation} does not exist.");

    /// <summary>
    /// 還沒結束、而且目標已經有資料夾與世代的操作；只有這樣的操作可以寫入結果。
    /// 失敗的操作要先重試回到等待中才能再執行。
    /// </summary>
    private static LoggedOperation Placed(IWriteTransaction transaction, long operation)
    {
        LoggedOperation row = Require(transaction, operation);
        if (row.State is OperationState.Done or OperationState.Failed or OperationState.Cancelled)
        {
            throw new InvalidOperationException($"Operation {operation} is {row.State} and does not run.");
        }

        bool placed = row is { Folder: not null, Epoch: not null }
            && (row.Kind != OperationKind.SetLabel || row.Label is not null)
            && (row.Kind != OperationKind.Move || row.Destination is not null);
        return placed
            ? row
            : throw new InvalidOperationException($"Operation {operation} runs only after its targets have a folder, an epoch and the collection it names.");
    }

    private static Dictionary<long, TargetOutcome> Resolve(LoggedOperation operation, IReadOnlyDictionary<long, TargetOutcome>? outcomes) =>
        operation.Targets.ToDictionary(t => t.Id, t => outcomes?.GetValueOrDefault(t.Id, TargetOutcome.Applied) ?? TargetOutcome.Applied);

    private static void WriteOutcomes(IWriteTransaction transaction, IReadOnlyDictionary<long, TargetOutcome> outcomes)
    {
        foreach (IGrouping<TargetOutcome, long> group in outcomes.GroupBy(o => o.Value, o => o.Key))
        {
            transaction.Execute(
                "UPDATE operation_target SET outcome = @outcome WHERE id IN (SELECT value FROM json_each(@ids))",
                ("@outcome", OperationSql.Name(group.Key)),
                ("@ids", MailSql.JsonArray(group)));
        }
    }

    private static void Finish(IWriteTransaction transaction, long operation, string state, long now) =>
        transaction.Execute(
            $"UPDATE operation SET state = '{state}', finished_at = @now, next_attempt_at = NULL WHERE id = @id",
            ("@now", now),
            ("@id", operation));

    /// <summary>
    /// 把相依操作的世代與目標 UID 填上。相依操作以一封郵件的待定副本為目標時，指的是這個搬移為這封郵件產生的每一份副本，
    /// 所以繫結到幾份就展開成幾個目標（原本的值相同）；沒有繫結到副本的目標移除，因此沒有目標的相依操作取消。
    /// </summary>
    private static void BindDependents(IWriteTransaction transaction, long operation, ILookup<MessageId, BoundCopy> bound, long now)
    {
        List<long> dependents = transaction.Query(
            "SELECT id FROM operation WHERE depends_on = @id AND uid_validity IS NULL",
            r => r.GetInt64(0),
            ("@id", operation));
        if (dependents.Count == 0)
        {
            return;
        }

        (string Name, object? Value) ids = ("@ids", MailSql.JsonArray(dependents));
        List<(long Id, long Message)> pending = transaction.Query(
            "SELECT id, message_id FROM operation_target WHERE operation_id IN (SELECT value FROM json_each(@ids)) AND uid IS NULL",
            r => (r.GetInt64(0), r.GetInt64(1)),
            ids);
        foreach ((long target, long message) in pending)
        {
            BoundCopy[] copies = [.. bound[new MessageId(message)]];
            if (copies.Length == 0)
            {
                continue;
            }

            transaction.Execute("UPDATE operation_target SET uid = @uid WHERE id = @id", ("@uid", copies[0].Uid), ("@id", target));
            foreach (BoundCopy copy in copies.Skip(1))
            {
                transaction.Execute(
                    """
                    INSERT INTO operation_target (operation_id, message_id, uid, previous, previous_labels)
                    SELECT operation_id, message_id, @uid, previous, previous_labels FROM operation_target WHERE id = @id
                    """,
                    ("@uid", copy.Uid),
                    ("@id", target));
            }
        }

        transaction.Execute(
            "DELETE FROM operation_target WHERE operation_id IN (SELECT value FROM json_each(@ids)) AND uid IS NULL",
            ids);
        if (bound.SelectMany(copies => copies).FirstOrDefault() is { Uid: > 0 } any)
        {
            transaction.Execute(
                "UPDATE operation SET uid_validity = @epoch WHERE id IN (SELECT value FROM json_each(@ids))",
                ("@epoch", any.Epoch),
                ids);
        }

        OperationWrites.Cancel(
            transaction,
            transaction.Query(
                """
                SELECT id FROM operation
                WHERE id IN (SELECT value FROM json_each(@ids))
                  AND NOT EXISTS (SELECT 1 FROM operation_target t WHERE t.operation_id = operation.id)
                """,
                r => r.GetInt64(0),
                ids),
            now);
    }

    /// <summary>
    /// 重試只在資料夾、目的地與標籤都還在，而且上次不是因為伺服器缺少必要的擴充而失敗時提供：
    /// 同一台伺服器再送一次仍然會以同樣的方式失敗。活動明細也以這個方法判斷重試是否可用，
    /// 兩邊因此不會給出不同的答案。
    /// </summary>
    internal static bool CanRetry(LoggedOperation operation) =>
        operation.Folder is not null
        && (operation.Kind != OperationKind.Move || operation.Destination is not null)
        && (operation.Kind != OperationKind.SetLabel || operation.Label is not null)
        && !string.Equals(operation.Error?.Reason, OperationReasons.NotSupported, StringComparison.Ordinal);

    /// <summary>
    /// 世代與資料夾目前的世代不同時，在新的世代以郵件重新尋找目標的副本。
    /// 傳回剩下的目標數；不需要重新尋找時傳回原本的目標數。
    /// </summary>
    private static int Remap(IWriteTransaction transaction, LoggedOperation operation)
    {
        long? current = transaction.Int64OrNull("SELECT uid_validity FROM folder_sync WHERE folder_id = @folder", ("@folder", operation.Folder!.Value.Value));
        if (operation.Epoch is not { } epoch || current is not { } now || now == epoch)
        {
            return operation.Targets.Count;
        }

        Dictionary<long, long> found = transaction.Query(
                "SELECT message_id, min(uid) FROM placement WHERE folder_id = @folder AND uid_validity = @epoch"
                + " AND message_id IN (SELECT value FROM json_each(@messages)) GROUP BY message_id",
                r => (Message: r.GetInt64(0), Uid: r.GetInt64(1)),
                ("@folder", operation.Folder!.Value.Value),
                ("@epoch", now),
                ("@messages", MailSql.JsonArray(operation.Targets.Select(t => t.Message.Value).Distinct())))
            .ToDictionary(r => r.Message, r => r.Uid);

        // 先全部清空再逐一指派，新舊 UID 互換時才不會在中途撞上同一份副本只能是一個目標的規則
        transaction.Execute("UPDATE operation_target SET uid = NULL WHERE operation_id = @id", ("@id", operation.Id));
        var used = new HashSet<long>();
        foreach (LoggedTarget target in operation.Targets)
        {
            if (found.TryGetValue(target.Message.Value, out long uid) && used.Add(uid))
            {
                transaction.Execute("UPDATE operation_target SET uid = @uid WHERE id = @id", ("@uid", uid), ("@id", target.Id));
            }
        }

        transaction.Execute("DELETE FROM operation_target WHERE operation_id = @id AND uid IS NULL", ("@id", operation.Id));
        transaction.Execute("UPDATE operation SET uid_validity = @epoch WHERE id = @id", ("@epoch", now), ("@id", operation.Id));
        return used.Count;
    }
}
