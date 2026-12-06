using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Ai.Triage;

/// <summary>
/// 智慧整理的交易參與者：在新到達的郵件寫入的同一個交易中把它記為等待處理，並在等待處理的郵件的內文寫入時記下有工作。
/// 這裡只寫一列、不呼叫任何 AI：處理在同步的交易之外由 <see cref="SmartTriageWorker"/> 以背景優先級進行，同步不等待 AI。
/// </summary>
/// <remarks>
/// <para>
/// 新到達的判斷與規則相同：<see cref="MailWriteLog.Arrived"/>（同步的新郵件步驟在初次同步已完成的資料夾寫入、這個交易建立的郵件；
/// 回補、核對、搜尋補抓與已存在的郵件都不是），其中在收件匣的（使用標籤的帳號帶有收件匣標籤）、不是草稿、
/// 寄件者不是帳號本身的位址或它的任何寄件身分，而且<b>帳號啟用了智慧整理</b>的郵件。未啟用的帳號不記錄，也就不會有任何外傳。
/// </para>
/// <para>必須登錄在郵件儲存之後：草稿旗標與孤兒狀態讀取的是郵件儲存在提交前重算的結果。</para>
/// </remarks>
public sealed class SmartTriageArrivalRecorder : ITransactionParticipant
{
    private const string CandidatesSql =
        """
        SELECT m.id, m.account_id, m.addresses FROM message m
        WHERE m.id IN (SELECT value FROM json_each(@ids)) AND m.account_id IN (SELECT value FROM json_each(@accounts))
          AND m.is_draft = 0 AND m.orphaned_at IS NULL
          AND (EXISTS (SELECT 1 FROM placement p JOIN folder f ON f.id = p.folder_id WHERE p.message_id = m.id AND f.role = 'inbox')
               OR EXISTS (SELECT 1 FROM message_label l JOIN folder f ON f.id = l.label_id WHERE l.message_id = m.id AND f.role = 'inbox'))
        ORDER BY m.id
        """;

    private const string OwnAddressesSql =
        """
        SELECT a.id, a.address FROM account a WHERE a.id IN (SELECT value FROM json_each(@accounts))
        UNION
        SELECT i.account_id, i.address FROM identity i WHERE i.account_id IN (SELECT value FROM json_each(@accounts))
        """;

    private readonly SmartTriageSettingsService _settings;
    private readonly TimeProvider _time;
    private int _work;

    /// <param name="settings">逐帳號的啟用。</param>
    /// <param name="timeProvider">記為等待處理的時間（內文等待期限的起點）。</param>
    public SmartTriageArrivalRecorder(SmartTriageSettingsService settings, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _settings = settings;
        _time = timeProvider;
    }

    public void BeforeCommit(IWriteTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        MailWriteLog log = transaction.State<MailWriteLog>();
        bool work = log.Arrived.Count > 0 && _settings.AnyEnabled && Record(transaction, log.Arrived) > 0;
        if (!work && log.BodyWritten.Count > 0)
        {
            work = transaction.Int64OrNull(
                "SELECT 1 FROM ai_triage WHERE message_id IN (SELECT value FROM json_each(@ids)) AND state = 'pending' LIMIT 1",
                ("@ids", MailSql.JsonArray(log.BodyWritten.Select(m => m.Value)))) is not null;
        }

        if (work)
        {
            Volatile.Write(ref _work, 1);
        }
    }

    /// <summary>
    /// 取出「之前的交易記下了工作」的標記。標記在提交前設定，交易回復時仍然留著：背景的處理因此可能多看一次，但不會漏掉已提交的郵件。
    /// </summary>
    internal bool TakeWork() => Interlocked.Exchange(ref _work, 0) == 1;

    private int Record(IWriteTransaction transaction, IReadOnlySet<MessageId> arrived)
    {
        List<(long Id, long Account, string Addresses)> candidates = transaction.Query(
            CandidatesSql,
            r => (r.GetInt64(0), r.GetInt64(1), r.GetString(2)),
            ("@ids", MailSql.JsonArray(arrived.Select(m => m.Value))),
            ("@accounts", MailSql.JsonArray(_settings.EnabledAccounts)));
        if (candidates.Count == 0)
        {
            return 0;
        }

        ILookup<long, string> own = transaction.Query(
                OwnAddressesSql,
                r => (Account: r.GetInt64(0), Address: r.GetString(1)),
                ("@accounts", MailSql.JsonArray(candidates.Select(c => c.Account).Distinct())))
            .ToLookup(row => row.Account, row => row.Address.Trim());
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
                INSERT INTO ai_triage (message_id, account_id, state, arrived_at) VALUES (@id, @account, 'pending', @now)
                ON CONFLICT (message_id) DO NOTHING
                """,
                ("@id", id),
                ("@account", account),
                ("@now", now));
        }

        return recorded;
    }
}
