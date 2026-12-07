using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.LocalArchive;
using MailDesk.Infrastructure.Storage.Mail;
using AccountFacts = MailDesk.Core.Operations.AccountFacts;

namespace MailDesk.Infrastructure.Storage.Operations;

/// <summary>
/// 介面執行郵件操作的入口：在一個互動優先級的寫入交易中讀取作用對象投影後的事實、套用動作策略，
/// 再把批次、操作與目標寫入日誌並讓目標郵件重算。
/// </summary>
/// <remarks>
/// 事實的讀取與寫入在同一個交易中，所以策略看到的就是寫入當時的狀態；意圖與它在本機造成的效果
/// 因此一定一起提交。送往伺服器不在這裡，由各帳號的同步執行者之後進行。
/// </remarks>
public sealed class MailOperations : IMailOperations
{
    private const string ThreadSql = "SELECT id, account_id FROM thread WHERE id IN (SELECT value FROM json_each(@ids))";

    private const string MessageSql =
        "SELECT id, thread_id, received_at, is_draft FROM message"
        + " WHERE thread_id IN (SELECT value FROM json_each(@ids)) AND orphaned_at IS NULL"
        + " ORDER BY received_at, id";

    private const string AccountSql = "SELECT id, uses_labels, enabled FROM account WHERE id IN (SELECT value FROM json_each(@ids))";

    private const string CollectionSql =
        "SELECT account_id, id, role, kind FROM folder WHERE account_id IN (SELECT value FROM json_each(@ids)) AND kind <> 'view'";

    private readonly IStorageWriter _writer;
    private readonly OperationLog _log;
    private readonly IMailActionPlanner _planner;
    private readonly MailStore? _store;

    /// <param name="writer">寫入者；每次動作是一個互動優先級、來源為本機操作的寫入請求。</param>
    /// <param name="log">操作日誌。</param>
    /// <param name="planner">動作策略。</param>
    /// <param name="store">
    /// 郵件儲存：本機封存的討論串以它直接改變本機副本（必須是寫入者登錄的交易參與者）。
    /// 沒有時本機封存的討論串一律以帳號不能操作略過。
    /// </param>
    public MailOperations(IStorageWriter writer, OperationLog log, IMailActionPlanner planner, MailStore? store = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(planner);
        _writer = writer;
        _log = log;
        _planner = planner;
        _store = store;
    }

    /// <inheritdoc />
    public async ValueTask<OperationOutcome> PerformAsync(
        MailAction action,
        MailboxView view,
        IReadOnlyList<ThreadId> threads,
        OperationSource source,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(threads);
        return await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction => Perform(transaction, action, view, threads, source),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 在呼叫端的寫入交易中執行一個動作：與 <see cref="PerformAsync"/> 相同的事實讀取、策略與日誌寫入，
    /// 讓系統的處理（例如寄出之後標上已回覆）可以和它自己的狀態轉換一起提交或一起回復。
    /// </summary>
    /// <param name="transaction">寫入交易；它的來源決定變更集的來源（介面的動作是本機操作）。</param>
    /// <param name="action">動作。</param>
    /// <param name="view">目前的檢視。</param>
    /// <param name="threads">作用對象，依清單順序；已不存在的討論串略過。</param>
    /// <param name="source">批次的來源。</param>
    /// <param name="ruleName">來源是規則時，規則的名稱（活動明細以它說明）；其他來源不指定。</param>
    /// <exception cref="ArgumentException">來源是規則而沒有名稱，或其他來源指定了名稱。</exception>
    public OperationOutcome Perform(
        IWriteTransaction transaction,
        MailAction action,
        MailboxView view,
        IReadOnlyList<ThreadId> threads,
        OperationSource source,
        string? ruleName = null)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(threads);

        // 本機封存的討論串以帳號的種類分流：只改本機資料並立即完成，不經過伺服器的策略，也不產生等待送出的操作
        HashSet<ThreadId> archived = LocalArchiveOperations.ThreadsIn(transaction, threads);
        return archived.Count == 0
            ? PerformOnServers(transaction, action, view, threads, source, ruleName)
            : PerformWithArchive(transaction, action, view, threads, archived, source, ruleName);
    }

    /// <summary>有伺服器的帳號的討論串：策略、日誌與之後由同步執行者送出。</summary>
    private OperationOutcome PerformOnServers(
        IWriteTransaction transaction,
        MailAction action,
        MailboxView view,
        IReadOnlyList<ThreadId> threads,
        OperationSource source,
        string? ruleName,
        Func<long>? sharedBatch = null)
    {
        (List<ThreadFacts> facts, Dictionary<AccountId, AccountFacts> accounts) = ReadFacts(transaction, threads);
        if (facts.Count == 0)
        {
            return new OperationOutcome(null, [], [], [], CanUndo: false);
        }

        OperationPlan plan = _planner.Plan(action, view, facts, accounts);
        if (plan.Operations.Count == 0)
        {
            return new OperationOutcome(null, plan.Changed, plan.Unchanged, plan.Skipped, CanUndo: false);
        }

        MailActionKind? resolved = Resolved(action, view, plan.Changed, facts, accounts);
        long batch = sharedBatch?.Invoke() ?? _log.CreateBatch(transaction, (resolved ?? action.Kind).ToString(), plan.Changed.Count, source, ruleName);
        var written = new List<long>(plan.Operations.Count);
        foreach (PlannedOperation operation in plan.Operations)
        {
            long? dependsOn = operation.DependsOn switch
            {
                PendingCopy pending => pending.Operation,
                PlannedCopy planned => written[planned.Operation],
                _ => null,
            };
            written.Add(_log.Append(transaction, batch, operation, dependsOn));
        }

        bool reversible = source is OperationSource.User or OperationSource.Notification
            && !plan.Operations.Any(o => o.Intent is ExpungeIntent or EmptyFolderIntent);
        return new OperationOutcome(batch, plan.Changed, plan.Unchanged, plan.Skipped, reversible) { Action = resolved };
    }

    /// <summary>
    /// 作用對象中有本機封存的討論串：其餘的討論串照常經過策略與日誌，本機封存的討論串在同一個交易中直接改變本機副本並記為已完成的操作；
    /// 兩者共用一個批次，復原一起還原。永久刪除了本機封存的郵件時批次不能復原。
    /// 刪除後不再被參照的內容檔案留給內容檔案區啟動後的清理。
    /// </summary>
    private OperationOutcome PerformWithArchive(
        IWriteTransaction transaction,
        MailAction action,
        MailboxView view,
        IReadOnlyList<ThreadId> threads,
        HashSet<ThreadId> archived,
        OperationSource source,
        string? ruleName)
    {
        ThreadId[] local = [.. threads.Where(archived.Contains).Distinct()];
        ThreadId[] remote = [.. threads.Where(thread => !archived.Contains(thread))];
        long? batch = null;
        long Batch() => batch ??= _log.CreateBatch(transaction, action.Kind.ToString(), 0, source, ruleName);

        OperationOutcome onServers = remote.Length > 0
            ? PerformOnServers(transaction, action, view, remote, source, ruleName, Batch)
            : new OperationOutcome(null, [], [], [], CanUndo: false);
        if (_store is null)
        {
            return onServers with { Skipped = [.. onServers.Skipped, .. local.Select(thread => new SkippedThread(thread, SkipReason.AccountUnavailable))] };
        }

        LocalArchiveOutcome onArchive = LocalArchiveOperations.Apply(transaction, _store, _log, action, view, local, Batch);
        HashSet<ThreadId> changed = [.. onServers.Changed, .. onArchive.Plan.Changed];
        HashSet<ThreadId> unchanged = [.. onServers.Unchanged, .. onArchive.Plan.Unchanged];
        Dictionary<ThreadId, SkipReason> skipped = onServers.Skipped.Concat(onArchive.Plan.Skipped).ToDictionary(s => s.Thread, s => s.Reason);
        ThreadId[] ordered = [.. threads.Distinct()];

        MailActionKind?[] kinds =
        [
            .. onServers.Changed.Count > 0 ? [onServers.Action] : Array.Empty<MailActionKind?>(),
            .. onArchive.Plan.Changed.Count > 0 ? [onArchive.Resolved] : Array.Empty<MailActionKind?>(),
        ];
        MailActionKind? resolved = kinds.Length > 0 && kinds.All(kind => kind is not null && kind == kinds[0]) ? kinds[0] : null;
        if (batch is { } id)
        {
            // 批次在第一次需要時以請求的動作建立；兩邊都寫完之後才知道實際的動作與處理的討論串數
            transaction.Execute(
                "UPDATE operation_batch SET action = @action, thread_count = @count WHERE id = @id",
                ("@action", (resolved ?? action.Kind).ToString()),
                ("@count", (long)changed.Count),
                ("@id", id));
        }

        bool reversible = batch is not null
            && source is OperationSource.User or OperationSource.Notification
            && (onServers.Batch is null || onServers.CanUndo)
            && !onArchive.Deleted;
        return new OperationOutcome(
            batch,
            [.. ordered.Where(changed.Contains)],
            [.. ordered.Where(thread => unchanged.Contains(thread) && !changed.Contains(thread))],
            [.. ordered.Where(skipped.ContainsKey).Select(thread => new SkippedThread(thread, skipped[thread]))],
            reversible)
        {
            Action = resolved,
        };
    }

    /// <summary>
    /// 產生了操作的討論串所屬的帳號都把動作解析成同一個實際動作時是那個動作，否則為 <see langword="null"/>；
    /// 批次的說明與介面的回饋因此寫「封存」而不是「從這個檢視移除」。
    /// </summary>
    private static MailActionKind? Resolved(
        MailAction action,
        MailboxView view,
        IReadOnlyList<ThreadId> changed,
        List<ThreadFacts> facts,
        Dictionary<AccountId, AccountFacts> accounts)
    {
        HashSet<ThreadId> changedThreads = [.. changed];
        MailActionKind?[] kinds =
        [
            .. facts.Where(thread => changedThreads.Contains(thread.Id))
                .Select(thread => thread.Account)
                .Distinct()
                .Select(account => MailActionPlanner.ResolveKind(action, view, accounts[account])),
        ];
        return kinds.Length > 0 && kinds.All(kind => kind is not null && kind == kinds[0]) ? kinds[0] : null;
    }

    /// <summary>
    /// 讀出作用對象投影後的事實，依呼叫端給的順序；已不存在的討論串略過。
    /// 郵件只包含存在的（至少有一份有效副本），副本與標籤都是投影後的值。
    /// </summary>
    private static (List<ThreadFacts> Threads, Dictionary<AccountId, AccountFacts> Accounts) ReadFacts(IWriteTransaction transaction, IReadOnlyList<ThreadId> threads)
    {
        (string Name, object? Value) ids = ("@ids", MailSql.JsonArray(threads.Select(t => t.Value).Distinct()));
        Dictionary<long, long> accountOf = transaction.Query(ThreadSql, r => (Thread: r.GetInt64(0), Account: r.GetInt64(1)), ids)
            .ToDictionary(t => t.Thread, t => t.Account);
        if (accountOf.Count == 0)
        {
            return ([], []);
        }

        Dictionary<long, ProjectedMessage> projected = OperationProjectionReader.ForThreads(transaction, ids);
        var messages = new Dictionary<long, List<MessageFacts>>();
        foreach ((long id, long thread, long received, bool draft) in transaction.Query(
            MessageSql,
            r => (r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.Boolean(3)),
            ids))
        {
            ProjectedMessage state = projected.GetValueOrDefault(id) ?? ProjectedMessage.Empty;
            if (!messages.TryGetValue(thread, out List<MessageFacts>? list))
            {
                messages[thread] = list = [];
            }

            list.Add(new MessageFacts(
                new MessageId(id),
                DateTimeOffset.FromUnixTimeMilliseconds(received),
                draft,
                [.. state.Copies.Select(Copy)],
                [.. state.Labels.Select(label => new FolderId(label))]));
        }

        var facts = new List<ThreadFacts>();
        foreach (ThreadId thread in threads.Distinct())
        {
            if (accountOf.TryGetValue(thread.Value, out long account))
            {
                facts.Add(new ThreadFacts(thread, new AccountId(account), messages.GetValueOrDefault(thread.Value) ?? []));
            }
        }

        return (facts, ReadAccounts(transaction, facts.Select(f => f.Account.Value).Distinct()));
    }

    private static CopyFacts Copy(PlacementFacts copy) => new(
        copy.PendingFrom == 0 ? new ConfirmedCopy(new FolderId(copy.Folder), (uint)copy.Epoch, (uint)copy.Uid) : new PendingCopy(copy.PendingFrom),
        new FolderId(copy.Folder),
        (copy.Flags & (long)PlacementFlagSet.Seen) != 0,
        (copy.Flags & (long)PlacementFlagSet.Flagged) != 0)
    {
        Answered = (copy.Flags & (long)PlacementFlagSet.Answered) != 0,
        Forwarded = (copy.Flags & (long)PlacementFlagSet.Forwarded) != 0,
    };

    private static Dictionary<AccountId, AccountFacts> ReadAccounts(IWriteTransaction transaction, IEnumerable<long> accounts)
    {
        (string Name, object? Value) ids = ("@ids", MailSql.JsonArray(accounts));
        ILookup<long, CollectionFacts> collections = transaction.Query(
                CollectionSql,
                r => (Account: r.GetInt64(0), Collection: new CollectionFacts(new FolderId(r.GetInt64(1)), Role(r.GetString(2)), r.GetString(3) == MailSql.LabelKind)),
                ids)
            .ToLookup(c => c.Account, c => c.Collection);
        return transaction.Query(
                AccountSql,
                r => new AccountFacts(new AccountId(r.GetInt64(0)), r.Boolean(1), r.Boolean(2), [.. collections[r.GetInt64(0)]]),
                ids)
            .ToDictionary(a => a.Id);
    }

    /// <summary>
    /// 集合的角色。使用標籤的帳號的所有郵件資料夾是封存：它就是那個帳號「離開收件匣之後郵件所在的地方」。
    /// 檢視集合不在作用對象的事實中。
    /// </summary>
    private static FolderRole Role(string role) => role switch
    {
        MailSql.GeneralRole => FolderRole.General,
        "inbox" => FolderRole.Inbox,
        MailSql.DraftsRole => FolderRole.Drafts,
        "sent" => FolderRole.Sent,
        "archive" or MailSql.AllRole => FolderRole.Archive,
        MailSql.JunkRole => FolderRole.Junk,
        MailSql.TrashRole => FolderRole.Trash,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, null),
    };
}
