using MailDesk.Core.Mailbox;
using MailDesk.Core.Settings;
using MailDesk.Core.Snooze;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Snooze;

/// <summary>
/// 稍後處理的交易參與者：同步寫入了別人寄到稍後處理中的討論串的新郵件時，在同一個交易中把那個討論串記為等待提早喚回。
/// 喚回本身（標為未讀要讓目標郵件在提交前重算）不在這個交易中，由 <see cref="SnoozeService"/> 在之後的交易中執行；
/// 記號與郵件在同一個交易中寫入，所以當機或交易回復都不會漏掉或多出喚回。
/// </summary>
/// <remarks>
/// <para>
/// 新郵件是 <see cref="MailWriteLog.Arrived"/>：同步的新郵件步驟在初次同步已完成的資料夾寫入、這個交易建立的郵件
/// （回補、搜尋補抓與繫結自己的搬移都不算）。其中只算可見（不是只在垃圾桶或垃圾郵件）、不是草稿、
/// 寄件者不是帳號本身的位址或它的任何寄件身分的郵件。
/// </para>
/// <para>
/// 「收到新回覆時提早喚回」的設定保存在設定的 <see cref="SnoozePreferences.SectionName"/> 區段；關閉時不記錄。
/// 必須登錄在郵件儲存之後：草稿、可見與孤兒的狀態讀取的是郵件儲存在提交前重算的結果。
/// </para>
/// </remarks>
public sealed class SnoozeReplyRecorder : ITransactionParticipant
{
    private const string CandidatesSql =
        """
        SELECT m.thread_id, m.account_id, m.addresses FROM message m JOIN snooze s ON s.thread_id = m.thread_id
        WHERE m.id IN (SELECT value FROM json_each(@ids)) AND s.state = 'snoozed' AND s.reply_pending = 0
          AND m.is_draft = 0 AND m.is_visible = 1 AND m.orphaned_at IS NULL
        ORDER BY m.id
        """;

    private const string OwnAddressesSql =
        """
        SELECT a.id, a.address FROM account a WHERE a.id IN (SELECT value FROM json_each(@accounts))
        UNION
        SELECT i.account_id, i.address FROM identity i WHERE i.account_id IN (SELECT value FROM json_each(@accounts))
        """;

    private readonly ISettingsStore? _settings;
    private readonly Lock _gate = new();
    private volatile bool _wakesOnReply;

    /// <param name="settings">「收到新回覆時提早喚回」的設定；沒有時一律開啟、改變不保存。</param>
    public SnoozeReplyRecorder(ISettingsStore? settings)
    {
        _settings = settings;
        _wakesOnReply = (settings?.Read(SnoozePreferences.SectionName, SnoozePreferences.Default) ?? SnoozePreferences.Default).WakeOnReply;
    }

    /// <summary>
    /// 一個交易記下了等待提早喚回的討論串。在那個交易之中、寫入者的執行緒上引發；交易這時還沒有提交（也可能回復），
    /// 訂閱者只能排入寫入者上的請求（它們一定在這個交易結束之後才執行）並立即返回。
    /// </summary>
    public event EventHandler? RepliesRecorded;

    /// <summary>收到別人的新郵件時提早喚回。</summary>
    public bool WakesOnReply => _wakesOnReply;

    /// <summary>改變設定並保存；保存失敗時擲出例外，設定維持原狀。</summary>
    public void SetWakesOnReply(bool value)
    {
        lock (_gate)
        {
            _settings?.Write(SnoozePreferences.SectionName, SnoozePreferences.Default with { WakeOnReply = value });
            _wakesOnReply = value;
        }
    }

    /// <summary>新到達的郵件屬於稍後處理中的討論串、而且是別人寄的時，記下那個討論串等待提早喚回。</summary>
    public void BeforeCommit(IWriteTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        MailWriteLog log = transaction.State<MailWriteLog>();
        if (log.Arrived.Count == 0 || !_wakesOnReply)
        {
            return;
        }

        List<(long Thread, long Account, string Addresses)> candidates = transaction.Query(
            CandidatesSql,
            r => (r.GetInt64(0), r.GetInt64(1), r.GetString(2)),
            ("@ids", MailSql.JsonArray(log.Arrived.Select(m => m.Value))));
        if (candidates.Count == 0)
        {
            return;
        }

        ILookup<long, string> own = transaction.Query(
                OwnAddressesSql,
                r => (Account: r.GetInt64(0), Address: r.GetString(1)),
                ("@accounts", MailSql.JsonArray(candidates.Select(c => c.Account).Distinct())))
            .ToLookup(row => row.Account, row => row.Address.Trim());
        var threads = new HashSet<long>();
        foreach ((long thread, long account, string addresses) in candidates)
        {
            HashSet<string> self = new(own[account], StringComparer.OrdinalIgnoreCase);
            IReadOnlyList<EmailAddress> from = MailJson.All(addresses).From;
            if (from.Count > 0 && from.All(sender => !self.Contains(sender.Address.Trim())))
            {
                threads.Add(thread);
            }
        }

        if (threads.Count == 0)
        {
            return;
        }

        int recorded = transaction.Execute(
            "UPDATE snooze SET reply_pending = 1 WHERE thread_id IN (SELECT value FROM json_each(@ids)) AND state = 'snoozed'",
            ("@ids", MailSql.JsonArray(threads)));
        if (recorded > 0)
        {
            RepliesRecorded?.Invoke(this, EventArgs.Empty);
        }
    }
}
