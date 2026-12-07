using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Storage.Mail;

/// <summary>
/// 郵件資料的寫入模型：帳號、資料夾與標籤、郵件、副本、標籤指派、MIME 部分與內容參照。
/// 每個方法都在呼叫端提供的寫入交易中執行，一個交易可以處理一整批郵件。
/// </summary>
/// <remarks>
/// <para>
/// 寫入方法只改變副本、標籤指派、MIME 部分等基本資料，並記下被動到的郵件與討論串；
/// 郵件的旗標、討論串的彙總、成員關係與集合的計數，由這個類別作為交易參與者在提交前一次重算，
/// 每個被動到的討論串在一個交易中只重算一次。所以它必須登錄為寫入者的交易參與者。
/// </para>
/// <para>
/// 成員關係只由 <see cref="MailRules.AddMemberships"/> 計算；討論串的成員關係列只由重算寫入，
/// 所以重算時讀到的成員關係就是交易開始時的狀態，變更集據此帶出討論串前後所屬的集合。
/// </para>
/// </remarks>
public sealed partial class MailStore : ITransactionParticipant
{
    private readonly TimeProvider _timeProvider;

    public MailStore(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _timeProvider = timeProvider;
    }

    /// <summary>重算這個交易中被動到的郵件與討論串。</summary>
    public void BeforeCommit(IWriteTransaction transaction) => Recompute(transaction, Begin(transaction));

    /// <summary>
    /// 取得這個交易的狀態。交易的現在時間在第一次經過這裡時決定，同一個交易寫入的時間戳記（孤兒時間、抓取時間）都相同。
    /// </summary>
    private MailTransactionState Begin(IWriteTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        MailTransactionState state = transaction.State<MailTransactionState>();
        state.Now ??= _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        return state;
    }

    private static long Now(MailTransactionState state) =>
        state.Now ?? throw new InvalidOperationException("The transaction state was not initialized.");

    private static AccountFacts Account(IWriteTransaction transaction, MailTransactionState state, long account)
    {
        if (!state.Accounts.TryGetValue(account, out AccountFacts? facts))
        {
            List<AccountFacts> rows = transaction.Query(
                $"SELECT address, uses_labels, kind = '{LocalArchiveKind}' FROM account WHERE id = @account",
                r => new AccountFacts(r.GetString(0), r.Boolean(1), r.Boolean(2)),
                ("@account", account));
            facts = rows.Count > 0 ? rows[0] : throw new InvalidOperationException($"Account {account} does not exist.");
            state.Accounts[account] = facts;
        }

        return facts;
    }

    private static MessageRow LoadMessage(IWriteTransaction transaction, MessageId message)
    {
        List<MessageRow> rows = transaction.Query(
            "SELECT id, account_id, thread_id FROM message WHERE id = @id",
            r => new MessageRow(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2)),
            ("@id", message.Value));
        return rows.Count > 0 ? rows[0] : throw new InvalidOperationException($"Message {message.Value} does not exist.");
    }

    private static CollectionRow LoadCollection(IWriteTransaction transaction, FolderId collection)
    {
        List<CollectionRow> rows = transaction.Query(
            "SELECT id, account_id, kind, role, role_source FROM folder WHERE id = @id",
            r => new CollectionRow(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4)),
            ("@id", collection.Value));
        return rows.Count > 0 ? rows[0] : throw new InvalidOperationException($"Collection {collection.Value} does not exist.");
    }

    /// <summary>
    /// 記下郵件被動到：旗標要重算，必要時討論串也要重算。<paramref name="changed"/> 表示郵件本身的資料
    /// （副本、標籤指派、內容）已經改變；只是可能影響旗標時不記錄，由重算在旗標真的改變時記錄。
    /// </summary>
    private static void Touch(IWriteTransaction transaction, MailTransactionState state, MessageRow message, bool thread, bool changed = true)
    {
        state.Messages.Add(message.Id);
        if (thread)
        {
            state.Threads.Add(message.Thread);
        }

        if (changed)
        {
            transaction.Changes.MessageChanged(new MessageId(message.Id), new ThreadId(message.Thread), new AccountId(message.Account));
        }
    }

    /// <summary>以一個查詢記下一批郵件被動到。</summary>
    private static void Touch(IWriteTransaction transaction, MailTransactionState state, IEnumerable<long> messages, bool threads, bool changed)
    {
        string ids = MailSql.JsonArray(messages.Distinct());
        if (ids == "[]")
        {
            return;
        }

        foreach (MessageRow row in transaction.Query(
            "SELECT id, account_id, thread_id FROM message WHERE id IN (SELECT value FROM json_each(@ids))",
            r => new MessageRow(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2)),
            ("@ids", ids)))
        {
            Touch(transaction, state, row, threads, changed);
        }
    }

    private readonly record struct MessageRow(long Id, long Account, long Thread);

    private readonly record struct CollectionRow(long Id, long Account, string Kind, string Role, string RoleSource);
}
