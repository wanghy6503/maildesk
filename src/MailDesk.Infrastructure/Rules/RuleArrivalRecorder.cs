using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Rules;

/// <summary>
/// 規則的交易參與者：在新到達的郵件寫入的同一個交易中把它記為待評估，並在待評估郵件的內文寫入時提醒規則的執行。
/// 評估本身不在這個交易中：比對可能花上數十毫秒，動作要讓目標郵件在提交前重算，都不適合放進同步的寫入交易。
/// </summary>
/// <remarks>
/// <para>
/// 新到達的郵件是 <see cref="MailWriteLog.Arrived"/>：同步的新郵件步驟在初次同步已完成的資料夾寫入、這個交易建立的郵件。
/// 其中只記錄在收件匣的（使用資料夾的帳號有收件匣的副本，使用標籤的帳號帶有收件匣標籤）、不是草稿、
/// 寄件者不是帳號本身的位址或它的任何寄件身分，而且帳號有啟用的規則的郵件；同一封郵件只記一次。
/// 由備份還原的設定檔在暫停中不記錄，解除之後只記錄伺服器在解除之後才收到（INTERNALDATE 不早於解除的時間）的郵件。
/// </para>
/// <para>
/// 必須登錄在郵件儲存之後：草稿旗標與孤兒狀態讀取的是郵件儲存在提交前重算的結果。
/// </para>
/// </remarks>
public sealed class RuleArrivalRecorder : ITransactionParticipant
{
    // 還原的設定檔：暫停中不記錄；解除之後只有伺服器在解除的時間之後才收到的郵件算新到達。恢復後的第一次同步帶進來的、
    // 備份之後才到達的郵件，原來的設定檔可能已經以規則處理過
    private const string CandidatesSql =
        """
        SELECT m.id, m.account_id, m.addresses FROM message m
        WHERE m.id IN (SELECT value FROM json_each(@ids)) AND m.is_draft = 0 AND m.orphaned_at IS NULL
          AND EXISTS (SELECT 1 FROM mail_rule r WHERE r.account_id = m.account_id AND r.enabled = 1)
          AND (EXISTS (SELECT 1 FROM placement p JOIN folder f ON f.id = p.folder_id WHERE p.message_id = m.id AND f.role = 'inbox')
               OR EXISTS (SELECT 1 FROM message_label l JOIN folder f ON f.id = l.label_id WHERE l.message_id = m.id AND f.role = 'inbox'))
          AND NOT EXISTS (SELECT 1 FROM restore_hold h WHERE h.released_at IS NULL OR m.received_at < h.released_at)
        ORDER BY m.id
        """;

    private const string OwnAddressesSql =
        """
        SELECT a.id, a.address FROM account a WHERE a.id IN (SELECT value FROM json_each(@accounts))
        UNION
        SELECT i.account_id, i.address FROM identity i WHERE i.account_id IN (SELECT value FROM json_each(@accounts))
        """;

    private readonly TimeProvider _time;
    private int _work;

    /// <param name="timeProvider">記為待評估的時間（內文等待期限的起點）的來源。</param>
    public RuleArrivalRecorder(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _time = timeProvider;
    }

    /// <summary>記錄新到達的郵件；待評估郵件的內文寫入時記下有工作。</summary>
    public void BeforeCommit(IWriteTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        MailWriteLog log = transaction.State<MailWriteLog>();
        bool work = log.Arrived.Count > 0 && Record(transaction, log.Arrived) > 0;
        if (!work && log.BodyWritten.Count > 0)
        {
            work = transaction.Int64OrNull(
                "SELECT 1 FROM rule_evaluation WHERE message_id IN (SELECT value FROM json_each(@ids)) AND state = 'pending' LIMIT 1",
                ("@ids", MailSql.JsonArray(log.BodyWritten.Select(m => m.Value)))) is not null;
        }

        if (work)
        {
            Volatile.Write(ref _work, 1);
        }
    }

    /// <summary>
    /// 取出「之前的交易記下了要評估的郵件」的標記。標記在提交前設定，交易回復時仍然留著：
    /// 規則的執行因此可能多看一次，但不會漏掉已提交的郵件。
    /// </summary>
    internal bool TakeWork() => Interlocked.Exchange(ref _work, 0) == 1;

    private int Record(IWriteTransaction transaction, IReadOnlySet<MessageId> arrived)
    {
        List<(long Id, long Account, string Addresses)> candidates = transaction.Query(
            CandidatesSql,
            r => (r.GetInt64(0), r.GetInt64(1), r.GetString(2)),
            ("@ids", MailSql.JsonArray(arrived.Select(m => m.Value))));
        if (candidates.Count == 0)
        {
            return 0;
        }

        ILookup<long, string> own = transaction.Query(
                OwnAddressesSql,
                r => (Account: r.GetInt64(0), Address: r.GetString(1)),
                ("@accounts", MailSql.JsonArray(candidates.Select(c => c.Account).Distinct())))
            .ToLookup(row => row.Account, row => row.Address);
        long now = _time.GetUtcNow().ToUnixTimeMilliseconds();
        int recorded = 0;
        foreach ((long id, long account, string addresses) in candidates)
        {
            HashSet<string> self = new(own[account], StringComparer.OrdinalIgnoreCase);
            if (MailJson.All(addresses).From.Any(from => self.Contains(from.Address.Trim())))
            {
                continue;
            }

            recorded += transaction.Execute(
                """
                INSERT INTO rule_evaluation (message_id, account_id, state, arrived_at) VALUES (@id, @account, 'pending', @now)
                ON CONFLICT (message_id) DO NOTHING
                """,
                ("@id", id),
                ("@account", account),
                ("@now", now));
        }

        return recorded;
    }
}
