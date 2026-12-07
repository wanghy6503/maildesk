using MailDesk.Core.LocalArchive;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using AccountFacts = MailDesk.Core.Operations.AccountFacts;

namespace MailDesk.Infrastructure.LocalArchive;

/// <summary>一個動作在本機封存的結果。</summary>
/// <param name="Plan">策略的結果：改變、沒有需要變更與略過的討論串。</param>
/// <param name="Resolved">實際執行的動作；動作被略過時為 <see langword="null"/>。</param>
/// <param name="Deleted">有郵件被永久刪除（不能復原）。</param>
/// <param name="Released">刪除之後不再被任何郵件參照的內容雜湊；交易提交後由呼叫端交給內容檔案區刪除。</param>
public sealed record LocalArchiveOutcome(ArchivePlan Plan, MailActionKind? Resolved, bool Deleted, IReadOnlyList<string> Released);

/// <summary>
/// 本機封存的郵件操作：在呼叫端的寫入交易中讀取本機封存討論串的事實、套用本機封存的策略，直接改變本機副本，
/// 並把已讀、星號與搬移記為已完成的操作（復原以它還原）。不產生任何等待送出的操作，所以同步執行者不會送出任何命令。
/// 永久刪除不記錄、不能復原。
/// </summary>
public static class LocalArchiveOperations
{
    private const string ThreadSql =
        "SELECT t.id FROM thread t JOIN account a ON a.id = t.account_id"
        + " WHERE t.id IN (SELECT value FROM json_each(@ids)) AND a.kind = 'local_archive'";

    private const string MessageSql =
        "SELECT m.thread_id, m.id, m.received_at, p.folder_id, p.flags FROM message m"
        + " JOIN placement p ON p.message_id = m.id AND p.uid IS NULL"
        + " WHERE m.thread_id IN (SELECT value FROM json_each(@ids))"
        + " ORDER BY m.received_at, m.id";

    /// <summary>作用對象中屬於本機封存的討論串。</summary>
    public static HashSet<ThreadId> ThreadsIn(IWriteTransaction transaction, IReadOnlyList<ThreadId> threads)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(threads);
        return threads.Count == 0
            ? []
            : [.. transaction.Query(ThreadSql, r => new ThreadId(r.GetInt64(0)), ("@ids", MailSql.JsonArray(threads.Select(t => t.Value).Distinct())))];
    }

    /// <summary>
    /// 對本機封存的討論串執行一個動作。已讀、星號與搬移記在批次中（<paramref name="batch"/> 在第一次需要時才建立批次）；
    /// 永久刪除直接刪除郵件。
    /// </summary>
    /// <param name="transaction">寫入交易。</param>
    /// <param name="store">郵件儲存；改變本機副本並在提交前重算。</param>
    /// <param name="log">操作日誌：記錄已完成的本機操作。</param>
    /// <param name="action">動作。</param>
    /// <param name="view">目前的檢視。</param>
    /// <param name="threads">作用對象中本機封存的討論串，依清單順序。</param>
    /// <param name="batch">取得批次的識別碼；第一次呼叫時建立批次。</param>
    public static LocalArchiveOutcome Apply(
        IWriteTransaction transaction,
        MailStore store,
        OperationLog log,
        MailAction action,
        MailboxView view,
        IReadOnlyList<ThreadId> threads,
        Func<long> batch)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(threads);
        ArgumentNullException.ThrowIfNull(batch);
        AccountId? archive = MailStore.FindLocalArchive(transaction);
        if (archive is not { } account || threads.Count == 0)
        {
            return new LocalArchiveOutcome(new ArchivePlan([], [], [], []), null, Deleted: false, []);
        }

        AccountFacts facts = Facts(transaction, account);
        ArchivePlan plan = LocalArchiveActions.Plan(action, view, ReadThreads(transaction, threads), facts);
        MailActionKind? resolved = LocalArchiveActions.ResolveKind(action, view, facts);

        var flagged = new Dictionary<(FolderId Folder, MailFlagKind Flag, bool Value), List<(MessageId, bool?)>>();
        var moved = new Dictionary<(FolderId From, FolderId To), List<(MessageId, bool?)>>();
        var deleted = new List<MessageId>();
        foreach (ArchiveChange change in plan.Changes)
        {
            switch (change)
            {
                case ArchiveFlagChange flag:
                    PlacementFlagSet bit = flag.Flag == MailFlagKind.Seen ? PlacementFlagSet.Seen : PlacementFlagSet.Flagged;
                    if (store.SetArchiveFlag(transaction, flag.Message, bit, flag.Value) is { } previous && previous != flag.Value)
                    {
                        Add(flagged, (flag.Folder, flag.Flag, flag.Value), (flag.Message, previous));
                    }

                    break;
                case ArchiveMove move:
                    if (store.MoveArchiveCopy(transaction, move.Message, move.To) is { } from && from != move.To)
                    {
                        Add(moved, (from, move.To), (move.Message, null));
                    }

                    break;
                case ArchiveDeletion deletion:
                    deleted.Add(deletion.Message);
                    break;
            }
        }

        foreach (((FolderId folder, MailFlagKind flag, bool value), List<(MessageId, bool?)> targets) in flagged)
        {
            log.RecordLocal(transaction, batch(), account, folder, new SetFlagIntent(flag, value), targets);
        }

        foreach (((FolderId from, FolderId to), List<(MessageId, bool?)> targets) in moved)
        {
            log.RecordLocal(transaction, batch(), account, from, new MoveIntent(to), targets);
        }

        IReadOnlyList<string> released = deleted.Count > 0 ? store.DeleteArchiveMessages(transaction, deleted) : [];
        return new LocalArchiveOutcome(plan, resolved, deleted.Count > 0, released);
    }

    /// <summary>
    /// 復原一個批次中本機封存的操作，由後往前：已讀與星號設回原本的值，搬移的本機副本移回原本的資料夾。
    /// 郵件已被刪除、已不在搬移的目的地，或原本的資料夾已被刪除時那封郵件不還原。
    /// </summary>
    /// <param name="transaction">寫入交易。</param>
    /// <param name="store">郵件儲存。</param>
    /// <param name="operations">批次的操作（依識別碼排序）；有伺服器的帳號的操作不處理。</param>
    /// <returns>沒有還原的郵件數；同一封郵件只算一次。</returns>
    public static int Undo(IWriteTransaction transaction, MailStore store, IReadOnlyList<LoggedOperation> operations)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(operations);
        if (MailStore.FindLocalArchive(transaction) is not { } archive)
        {
            return 0;
        }

        var notRestored = new HashSet<MessageId>();
        foreach (LoggedOperation operation in operations.Reverse().Where(o => o.Account == archive && o.State == OperationState.Done))
        {
            foreach (LoggedTarget target in operation.Targets.Where(t => t.Outcome == TargetOutcome.Applied))
            {
                bool restored = operation.Kind switch
                {
                    OperationKind.SetFlag when operation.Flag is { } flag && target.Previous is { } previous =>
                        store.SetArchiveFlag(transaction, target.Message, flag == MailFlagKind.Seen ? PlacementFlagSet.Seen : PlacementFlagSet.Flagged, previous) is not null,
                    OperationKind.Move when operation.Folder is { } source && operation.Destination is { } destination =>
                        MoveBack(transaction, store, target.Message, source, destination),
                    _ => true,
                };
                if (!restored)
                {
                    notRestored.Add(target.Message);
                }
            }
        }

        return notRestored.Count;
    }

    /// <summary>本機副本還在搬移的目的地、原本的資料夾也還在時移回去。</summary>
    private static bool MoveBack(IWriteTransaction transaction, MailStore store, MessageId message, FolderId source, FolderId destination)
    {
        long? current = transaction.Int64OrNull("SELECT folder_id FROM placement WHERE message_id = @id AND uid IS NULL", ("@id", message.Value));
        if (current != destination.Value
            || transaction.Int64OrNull("SELECT 1 FROM folder WHERE id = @id", ("@id", source.Value)) is null)
        {
            return false;
        }

        return store.MoveArchiveCopy(transaction, message, source) is not null;
    }

    private static void Add<TKey>(Dictionary<TKey, List<(MessageId, bool?)>> groups, TKey key, (MessageId, bool?) target)
        where TKey : notnull
    {
        if (!groups.TryGetValue(key, out List<(MessageId, bool?)>? list))
        {
            groups[key] = list = [];
        }

        list.Add(target);
    }

    private static AccountFacts Facts(IWriteTransaction transaction, AccountId account) =>
        new(
            account,
            usesLabels: false,
            canOperate: true,
            [.. transaction.Query(
                "SELECT id FROM folder WHERE account_id = @account AND kind = 'folder'",
                r => new CollectionFacts(new FolderId(r.GetInt64(0)), FolderRole.General, IsLabel: false),
                ("@account", account.Value))])
        {
            IsLocalArchive = true,
        };

    private static List<ArchivedThreadFacts> ReadThreads(IWriteTransaction transaction, IReadOnlyList<ThreadId> threads)
    {
        ILookup<long, ArchivedMessageFacts> messages = transaction.Query(
                MessageSql,
                r => (Thread: r.GetInt64(0), Message: new ArchivedMessageFacts(
                    new MessageId(r.GetInt64(1)),
                    DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(2)),
                    new FolderId(r.GetInt64(3)),
                    (r.GetInt64(4) & (long)PlacementFlagSet.Seen) != 0,
                    (r.GetInt64(4) & (long)PlacementFlagSet.Flagged) != 0)),
                ("@ids", MailSql.JsonArray(threads.Select(t => t.Value).Distinct())))
            .ToLookup(row => row.Thread, row => row.Message);
        return [.. threads.Distinct().Select(thread => new ArchivedThreadFacts(thread, [.. messages[thread.Value]]))];
    }
}
