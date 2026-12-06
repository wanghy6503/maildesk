using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Reminders;

/// <summary>
/// 提醒的交易參與者：同步寫入了新郵件的交易中，(1) 有效的提醒收到別人在自己那封郵件之後的郵件時，在同一個交易中自動取消
/// （改為已回覆、取消期限排程）；(2) 寄出的郵件同步下來、而有等它的撰寫時提醒時，記下要由提醒的服務建立提醒。
/// 兩者都和郵件在同一個交易中判斷，所以當機或交易回復都不會漏掉或多出。
/// </summary>
/// <remarks>
/// <para>
/// 回覆只看新到達的郵件（<see cref="MailWriteLog.Arrived"/>：同步的新郵件步驟在初次同步已完成的資料夾寫入的郵件，回補與搜尋補抓不算），
/// 其中可見、不是草稿、寄件者不是帳號本身或它的任何寄件身分、而且在提醒的討論串中晚於自己那封郵件
/// （或以 In-Reply-To、References 回覆自己那封郵件）的才算。其他途徑寫入的回覆在提醒觸發前再檢查一次。
/// </para>
/// <para>必須登錄在郵件儲存之後：草稿、可見與孤兒的狀態讀取的是郵件儲存在提交前重算的結果。</para>
/// </remarks>
public sealed class ReminderMailWatcher : ITransactionParticipant
{
    // 新到達的郵件與同一帳號的有效提醒的配對：在提醒的討論串中，或回覆了自己那封郵件
    private const string ArrivalsSql =
        """
        SELECT r.id, r.thread_id, r.account_id, r.header_message_id, r.created_at, m.addresses
        FROM message m JOIN reminder r ON r.account_id = m.account_id AND r.state IN ('pending', 'fired')
        WHERE m.id IN (SELECT value FROM json_each(@ids)) AND m.is_draft = 0 AND m.is_visible = 1 AND m.orphaned_at IS NULL
          AND (m.header_message_id IS NULL OR m.header_message_id <> r.header_message_id)
          AND (m.thread_id = r.thread_id OR m.in_reply_to = r.header_message_id
               OR EXISTS (SELECT 1 FROM json_each(m.reference_ids) WHERE value = r.header_message_id))
        ORDER BY r.id
        """;

    // 這個交易建立的郵件中，有已生效而等著寄件副本的撰寫時提醒的
    private const string SentCopiesSql =
        """
        SELECT 1 FROM message m JOIN reminder_request q ON q.account_id = m.account_id AND q.header_message_id = m.header_message_id
        WHERE m.id IN (SELECT value FROM json_each(@ids)) AND q.accepted_at IS NOT NULL
        LIMIT 1
        """;

    /// <summary>
    /// 一個交易自動取消了提醒，或寫入了撰寫時提醒等著的寄件副本。在那個交易之中、寫入者的執行緒上引發；交易這時還沒有提交（也可能回復），
    /// 訂閱者只能排入寫入者上的請求（它們一定在這個交易結束之後才執行）並立即返回。
    /// </summary>
    public event EventHandler<ReminderMailEventArgs>? Recorded;

    public void BeforeCommit(IWriteTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        MailWriteLog log = transaction.State<MailWriteLog>();
        if (log.Created.Count == 0)
        {
            return;
        }

        List<long> replied = log.Arrived.Count > 0 ? CancelReplied(transaction, log) : [];
        bool sentCopies = transaction.Int64OrNull(SentCopiesSql, ("@ids", MailSql.JsonArray(log.Created.Select(m => m.Value)))) is not null;
        if (replied.Count > 0 || sentCopies)
        {
            Recorded?.Invoke(this, new ReminderMailEventArgs(replied));
        }
    }

    /// <summary>新到達而且是別人寄的回覆：提醒改為已回覆、清除排序並取消期限排程。</summary>
    /// <returns>自動取消了提醒的討論串。</returns>
    private static List<long> CancelReplied(IWriteTransaction transaction, MailWriteLog log)
    {
        List<Arrival> arrivals = transaction.Query(
            ArrivalsSql,
            r => new Arrival(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetString(3), r.GetInt64(4), r.GetString(5)),
            ("@ids", MailSql.JsonArray(log.Arrived.Select(m => m.Value))));
        if (arrivals.Count == 0)
        {
            return [];
        }

        Dictionary<long, HashSet<string>> own = ReminderRows.OwnAddresses(transaction, arrivals.Select(a => a.Account));
        var threads = new List<long>();
        foreach (IGrouping<long, Arrival> reminder in arrivals.GroupBy(a => a.Reminder))
        {
            Arrival first = reminder.First();
            IReadOnlySet<string> self = own.GetValueOrDefault(first.Account) ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 討論串中別人的郵件也要晚於自己那封郵件（以 In-Reply-To、References 回覆的不必再比較）：交給共用的判斷
            bool reply = reminder.Any(a => ReminderRows.IsFromSomeoneElse(a.Addresses, self))
                && ReminderRows.HasReply(transaction, first.Account, first.Thread, first.MessageId, first.CreatedAt);
            if (!reply)
            {
                continue;
            }

            int changed = transaction.Execute(
                $"UPDATE reminder SET state = '{ReminderRows.Replied}', sort_at = NULL WHERE id = @id AND state IN ('pending', 'fired')",
                ("@id", first.Reminder));
            if (changed == 0)
            {
                continue;
            }

            // 取消期限排程不需要排程服務重新評估（它的計時器到期時只會找不到這個排程）；這個參與者不能依賴寫入者，所以直接寫入
            transaction.Execute(
                "UPDATE schedule SET state = 'cancelled' WHERE kind = @kind AND owner_id = @id AND state = 'pending'",
                ("@kind", ReminderRows.ScheduleKind),
                ("@id", first.Reminder));
            ReminderRows.Touch(transaction, first.Thread, first.Account, counts: true);
            threads.Add(first.Thread);
        }

        return threads;
    }

    private sealed record Arrival(long Reminder, long Thread, long Account, string MessageId, long CreatedAt, string Addresses);
}

/// <summary>提醒的交易參與者在一個交易中記下的事。</summary>
/// <param name="replied">自動取消了提醒的討論串的識別碼。</param>
public sealed class ReminderMailEventArgs(IReadOnlyList<long> replied) : EventArgs
{
    public IReadOnlyList<long> Replied { get; } = replied;
}
