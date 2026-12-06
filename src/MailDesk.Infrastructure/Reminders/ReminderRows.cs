using MailDesk.Core.Mailbox;
using MailDesk.Core.Reminders;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Reminders;

/// <summary>提醒在資料庫中的名稱、讀取，以及寫入交易中共用的步驟（回覆的判斷、建立、改變的通知）。</summary>
internal static class ReminderRows
{
    /// <summary>期限排程的種類；擁有者的識別碼是提醒的識別碼。</summary>
    public const string ScheduleKind = "reminder";

    public const string Pending = "pending";
    public const string Fired = "fired";
    public const string Replied = "replied";

    /// <summary>有效的提醒（等待中或已觸發）的條件，欄位以 <c>r</c> 為別名。</summary>
    public const string ActiveSql = "r.state IN ('pending', 'fired')";

    public const string Columns = "r.id, r.thread_id, r.account_id, r.header_message_id, r.due_at, r.state, r.fired_at, r.seen, r.sort_at";

    // 帳號本身的位址與它的所有寄件身分：寄件者是其中之一的郵件是自己寄的
    private const string OwnAddressesSql =
        """
        SELECT a.id, a.address FROM account a WHERE a.id IN (SELECT value FROM json_each(@accounts))
        UNION
        SELECT i.account_id, i.address FROM identity i WHERE i.account_id IN (SELECT value FROM json_each(@accounts))
        """;

    // 一個提醒之後的回覆的候選：同一帳號中可見、不是草稿的郵件，在提醒的討論串中而且收信時間晚於起點，
    // 或以 In-Reply-To、References 回覆自己那封郵件（寄件副本還沒同步下來、或伺服器把回覆歸到別的討論串時）。
    // 起點是自己那封郵件在這台電腦的收信時間，還沒同步下來時是提醒建立的時間。寄件者是不是別人由呼叫端判斷
    private const string ReplyCandidatesSql =
        """
        SELECT m.addresses FROM message m
        WHERE m.account_id = @account AND m.is_draft = 0 AND m.is_visible = 1 AND m.orphaned_at IS NULL
          AND (m.header_message_id IS NULL OR m.header_message_id <> @mid)
          AND ((m.thread_id = @thread AND m.received_at > coalesce(
                    (SELECT max(o.received_at) FROM message o WHERE o.account_id = @account AND o.header_message_id = @mid AND o.is_draft = 0),
                    @created))
               OR m.in_reply_to = @mid
               OR EXISTS (SELECT 1 FROM json_each(m.reference_ids) WHERE value = @mid))
        """;

    public static string Name(ReminderState state) => state switch
    {
        ReminderState.Pending => Pending,
        ReminderState.Fired => Fired,
        ReminderState.Replied => Replied,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
    };

    public static ReminderState State(string state) => state switch
    {
        Pending => ReminderState.Pending,
        Fired => ReminderState.Fired,
        Replied => ReminderState.Replied,
        _ => throw new InvalidOperationException($"Unknown reminder state '{state}'."),
    };

    /// <summary>以 <see cref="Columns"/> 的順序讀出一列。</summary>
    public static ThreadReminder Map(SqliteDataReader reader) => new(
        new ReminderId(reader.GetInt64(0)),
        new ThreadId(reader.GetInt64(1)),
        new AccountId(reader.GetInt64(2)),
        reader.GetString(3),
        Time(reader.GetInt64(4)),
        State(reader.GetString(5)),
        reader.IsDBNull(6) ? null : Time(reader.GetInt64(6)),
        reader.GetInt64(7) != 0,
        reader.IsDBNull(8) ? null : Time(reader.GetInt64(8)));

    public static DateTimeOffset Time(long milliseconds) => DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);

    /// <summary>各帳號自己的位址（帳號本身與所有寄件身分），不分大小寫。</summary>
    public static Dictionary<long, HashSet<string>> OwnAddresses(IWriteTransaction transaction, IEnumerable<long> accounts)
    {
        var own = new Dictionary<long, HashSet<string>>();
        foreach ((long account, string address) in transaction.Query(
            OwnAddressesSql,
            r => (r.GetInt64(0), r.GetString(1)),
            ("@accounts", MailSql.JsonArray(accounts.Distinct()))))
        {
            if (!own.TryGetValue(account, out HashSet<string>? set))
            {
                own[account] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }

            set.Add(address.Trim());
        }

        return own;
    }

    /// <summary>郵件（以位址的 JSON 表示）是別人寄的：有寄件者，而且每個寄件者都不是自己的位址。</summary>
    public static bool IsFromSomeoneElse(string addresses, IReadOnlySet<string> own)
    {
        IReadOnlyList<EmailAddress> from = MailJson.All(addresses).From;
        return from.Count > 0 && from.All(sender => !own.Contains(sender.Address.Trim()));
    }

    /// <summary>討論串已經有別人在自己那封郵件之後的郵件（見 <see cref="ReplyCandidatesSql"/> 的說明）。</summary>
    public static bool HasReply(IWriteTransaction transaction, long account, long thread, string messageId, long createdAt)
    {
        List<string> candidates = transaction.Query(
            ReplyCandidatesSql,
            r => r.GetString(0),
            ("@account", account),
            ("@thread", thread),
            ("@mid", messageId),
            ("@created", createdAt));
        if (candidates.Count == 0)
        {
            return false;
        }

        HashSet<string> own = OwnAddresses(transaction, [account]).GetValueOrDefault(account) ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return candidates.Any(addresses => IsFromSomeoneElse(addresses, own));
    }

    /// <summary>
    /// 提醒改變了：讓清單與資料夾窗格重新查詢。討論串前後所屬的集合不變（成員關係不因提醒改變），所以以目前的集合同時作為之前與之後；
    /// <paramref name="counts"/> 時這些集合的計數也可能改變（「提醒」的數量）。
    /// </summary>
    public static void Touch(IWriteTransaction transaction, long thread, long account, bool counts)
    {
        HashSet<FolderId> collections =
        [
            .. transaction.Query(
                "SELECT folder_id FROM thread_folder WHERE thread_id = @thread",
                r => new FolderId(r.GetInt64(0)),
                ("@thread", thread)),
        ];
        var accountId = new AccountId(account);
        transaction.Changes.ThreadChanged(new ThreadId(thread), accountId, collections, collections);
        if (counts)
        {
            foreach (FolderId collection in collections)
            {
                transaction.Changes.FolderChanged(collection, accountId, FolderChangeKind.Counts);
            }
        }
    }
}
