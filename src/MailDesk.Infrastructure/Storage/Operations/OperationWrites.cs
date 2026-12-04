using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Storage.Operations;

/// <summary>
/// 操作日誌的共用寫入步驟。郵件儲存的寫入路徑（世代重設、刪除集合）與操作日誌都用它們，
/// 所以每一步都只需要寫入交易，不需要郵件儲存的實例。
/// </summary>
/// <remarks>
/// 每一步都把受影響的郵件記進交易的待重算集合，郵件儲存作為交易參與者在提交前重算它們的旗標、
/// 討論串的彙總、成員關係與計數，並發布變更集。
/// </remarks>
internal static class OperationWrites
{
    /// <summary>這個交易的現在時間（Unix 毫秒），第一次取用時決定，同一個交易寫入的時間戳記都相同。</summary>
    public static long Now(IWriteTransaction transaction, TimeProvider time)
    {
        MailTransactionState state = transaction.State<MailTransactionState>();
        state.Now ??= time.GetUtcNow().ToUnixTimeMilliseconds();
        return state.Now.Value;
    }

    /// <summary>
    /// 記下這些郵件被動到：提交前重算它們與它們的討論串，並把它們與它們的討論串記入變更集。
    /// </summary>
    /// <remarks>
    /// 討論串一定記入變更集：清單列的待同步與需要處理在讀取時由操作的狀態計算，不是討論串的欄位，
    /// 所以只改變操作狀態（例如放棄一個失敗的批次）時，重算看不出任何差別，清單仍然要重新讀取。
    /// 記入的「之前」是討論串現在所屬的集合：成員關係列只由重算寫入，所以它就是交易開始時的狀態；
    /// 重算真的改變了成員關係時，變更集保留第一次記錄的「之前」與最後一次的「之後」。
    /// </remarks>
    public static void Touch(IWriteTransaction transaction, IEnumerable<long> messages)
    {
        string ids = MailSql.JsonArray(messages.Distinct());
        if (ids == "[]")
        {
            return;
        }

        MailTransactionState state = transaction.State<MailTransactionState>();
        var threads = new Dictionary<long, long>();
        foreach ((long id, long account, long thread) in transaction.Query(
            "SELECT id, account_id, thread_id FROM message WHERE id IN (SELECT value FROM json_each(@ids))",
            r => (r.GetInt64(0), r.GetInt64(1), r.GetInt64(2)),
            ("@ids", ids)))
        {
            state.Messages.Add(id);
            state.Threads.Add(thread);
            threads[thread] = account;
            transaction.Changes.MessageChanged(new MessageId(id), new ThreadId(thread), new AccountId(account));
        }

        if (threads.Count == 0)
        {
            return;
        }

        Dictionary<long, HashSet<FolderId>> collections = threads.Keys.ToDictionary(thread => thread, _ => new HashSet<FolderId>());
        foreach ((long thread, long folder) in transaction.Query(
            "SELECT thread_id, folder_id FROM thread_folder WHERE thread_id IN (SELECT value FROM json_each(@ids))",
            r => (r.GetInt64(0), r.GetInt64(1)),
            ("@ids", MailSql.JsonArray(threads.Keys))))
        {
            collections[thread].Add(new FolderId(folder));
        }

        foreach ((long thread, long account) in threads)
        {
            transaction.Changes.ThreadChanged(new ThreadId(thread), new AccountId(account), collections[thread], collections[thread]);
        }
    }

    /// <summary>記下這些操作的目標郵件被動到。</summary>
    public static void TouchTargets(IWriteTransaction transaction, string operations) =>
        Touch(
            transaction,
            transaction.Query(
                "SELECT DISTINCT message_id FROM operation_target WHERE operation_id IN (SELECT value FROM json_each(@ids))",
                r => r.GetInt64(0),
                ("@ids", operations)));

    /// <summary>這些操作，加上直接或間接相依於它們的所有操作。</summary>
    public static List<long> WithDependents(IWriteTransaction transaction, string operations) =>
        transaction.Query(
            """
            WITH RECURSIVE chain(id) AS (
                SELECT value FROM json_each(@ids)
                UNION
                SELECT o.id FROM operation o JOIN chain c ON o.depends_on = c.id
            )
            SELECT id FROM chain
            """,
            r => r.GetInt64(0),
            ("@ids", operations));

    /// <summary>
    /// 把這些操作改為失敗，並取消直接或間接相依於它們的操作（它們的目標是這些操作產生的待定副本，永遠不會出現）。
    /// 已經結束的操作不受影響。
    /// </summary>
    /// <returns>改為失敗的操作數。</returns>
    public static int Fail(IWriteTransaction transaction, IEnumerable<long> operations, OperationFailure error, long now)
    {
        ArgumentNullException.ThrowIfNull(error);
        string roots = Open(transaction, operations);
        if (roots == "[]")
        {
            return 0;
        }

        string chain = MailSql.JsonArray(WithDependents(transaction, roots));
        TouchTargets(transaction, chain);
        CancelIn(transaction, chain, except: roots, now);
        transaction.Execute(
            $"""
            UPDATE operation_target SET outcome = '{OperationSql.FailedOutcome}'
            WHERE outcome IS NULL AND operation_id IN (
                SELECT id FROM operation WHERE id IN (SELECT value FROM json_each(@ids)) AND state IN {OperationSql.UnfinishedOrFailed})
            """,
            ("@ids", roots));
        return transaction.Execute(
            $"""
            UPDATE operation
            SET state = '{OperationSql.Failed}', finished_at = @now, next_attempt_at = NULL,
                error_category = @category, error_reason = @reason, error_code = @code
            WHERE id IN (SELECT value FROM json_each(@ids)) AND state IN {OperationSql.UnfinishedOrFailed}
            """,
            ("@ids", roots),
            ("@now", now),
            ("@category", error.Category),
            ("@reason", error.Reason),
            ("@code", error.Code));
    }

    /// <summary>取消這些操作與相依於它們的操作。已經結束的操作（失敗的除外）不受影響。</summary>
    /// <returns>取消的操作數。</returns>
    public static int Cancel(IWriteTransaction transaction, IEnumerable<long> operations, long now)
    {
        string roots = Open(transaction, operations);
        if (roots == "[]")
        {
            return 0;
        }

        string chain = MailSql.JsonArray(WithDependents(transaction, roots));
        TouchTargets(transaction, chain);
        return CancelIn(transaction, chain, except: null, now);
    }

    /// <summary>這些操作中還沒結束的，以及失敗的；已經完成或取消的操作不再改變狀態，也不牽連相依於它們的操作。</summary>
    private static string Open(IWriteTransaction transaction, IEnumerable<long> operations)
    {
        string ids = MailSql.JsonArray(operations.Distinct());
        return ids == "[]"
            ? ids
            : MailSql.JsonArray(transaction.Query(
                $"SELECT id FROM operation WHERE id IN (SELECT value FROM json_each(@ids)) AND state IN {OperationSql.UnfinishedOrFailed}",
                r => r.GetInt64(0),
                ("@ids", ids)));
    }

    /// <summary>世代重設：同一資料夾舊世代的等待中與送出中操作改為失敗。</summary>
    /// <returns>改為失敗的操作數。</returns>
    public static int FailOutsideEpoch(IWriteTransaction transaction, long folder, long epoch, long now)
    {
        List<long> stale = transaction.Query(
            $"""
            SELECT id FROM operation
            WHERE folder_id = @folder AND uid_validity IS NOT NULL AND uid_validity <> @epoch
              AND state IN ('{OperationSql.Pending}', '{OperationSql.Sending}')
            """,
            r => r.GetInt64(0),
            ("@folder", folder),
            ("@epoch", epoch));
        if (stale.Count == 0)
        {
            return 0;
        }

        // 送出中的命令已經送出，結果不明，而且資料夾已經不是同一個世代，所以不能核對
        List<long> sending = transaction.Query(
            $"SELECT id FROM operation WHERE id IN (SELECT value FROM json_each(@ids)) AND state = '{OperationSql.Sending}'",
            r => r.GetInt64(0),
            ("@ids", MailSql.JsonArray(stale)));
        int failed = Fail(transaction, sending, OperationFailure.Of(MailErrorCategory.Data, OperationReasons.UnknownResultAfterFolderRecreated), now);
        return failed + Fail(transaction, stale.Except(sending), OperationFailure.Of(MailErrorCategory.Data, OperationReasons.FolderRecreated), now);
    }

    /// <summary>刪除集合：以它為資料夾、目的地或標籤的未結束操作改為失敗。刪除集合之前一定要先做這一步。</summary>
    /// <returns>改為失敗的操作數。</returns>
    public static int FailUsingCollection(IWriteTransaction transaction, long collection, long now) =>
        Fail(
            transaction,
            transaction.Query(
                $"""
                SELECT id FROM operation
                WHERE (folder_id = @id OR destination_id = @id OR label_id = @id) AND state IN {OperationSql.Unfinished}
                """,
                r => r.GetInt64(0),
                ("@id", collection)),
            OperationFailure.Of(MailErrorCategory.Data, nameof(MailErrorReason.FolderMissing)),
            now);

    /// <summary>取消一組操作中還沒結束的（以及失敗的），<paramref name="except"/> 中的除外。</summary>
    private static int CancelIn(IWriteTransaction transaction, string chain, string? except, long now) =>
        transaction.Execute(
            $"""
            UPDATE operation SET state = '{OperationSql.Cancelled}', finished_at = @now, next_attempt_at = NULL
            WHERE id IN (SELECT value FROM json_each(@ids)) AND state IN {OperationSql.UnfinishedOrFailed}
              AND (@except IS NULL OR id NOT IN (SELECT value FROM json_each(@except)))
            """,
            ("@ids", chain),
            ("@except", except),
            ("@now", now));
}
