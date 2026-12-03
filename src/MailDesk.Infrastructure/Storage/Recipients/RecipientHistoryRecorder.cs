using System.Text.Json;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Storage.Recipients;

/// <summary>
/// 收件者歷史的交易參與者：在郵件建立的同一個交易中，依新郵件的位址更新帳號各自的往來紀錄。
/// </summary>
/// <remarks>
/// <para>
/// 只處理這個交易新建立的郵件（<see cref="MailWriteLog.Created"/>，識別鍵第一次出現），
/// 所以同一封郵件在另一個資料夾的副本、搬移、世代重設與重新同步都不會重複計算。
/// 必須登錄在郵件儲存之後：郵件儲存在提交前重算草稿旗標與可見性，這裡讀取的是重算後的結果。
/// </para>
/// <para>
/// 不計：草稿；交易結束時不可見的郵件（只有垃圾郵件或垃圾桶的副本，或還沒有副本）；
/// From、To、Cc 合計超過 <see cref="RecipientRules.MaxParticipants"/> 個位址的郵件。
/// From 是帳號本身的位址時，To、Cc、Bcc 的每個位址寄出次數加一；其他郵件 From、To、Cc 的每個位址收到次數加一。
/// 帳號本身的位址與 <see cref="RecipientRules.IsExcluded"/> 排除的位址不記錄；同一封郵件中重複的位址只計一次。
/// </para>
/// <para>
/// 最後往來時間是往來郵件中最新的收信時間，只增不減。顯示名稱取收信時間不早於既有紀錄的郵件中的名稱；
/// 名稱為空時不覆蓋。既有紀錄沒有名稱時，較舊郵件的名稱也會補上。所以由新到舊的回補與由舊到新的增量同步，
/// 結果都是「有名稱的郵件中最新的那封」的名稱；兩種順序交錯寫入時，補上的名稱可能不是最新的那一個。
/// </para>
/// </remarks>
public sealed class RecipientHistoryRecorder : ITransactionParticipant
{
    // 依收信時間由舊到新處理，同一個交易中較新的郵件後寫入，名稱以它為準
    private const string CreatedMessagesSql =
        """
        SELECT m.account_id, m.addresses, m.received_at, a.address FROM message m JOIN account a ON a.id = m.account_id
        WHERE m.id IN (SELECT value FROM json_each(@ids)) AND m.is_visible = 1 AND m.is_draft = 0
        ORDER BY m.received_at, m.id
        """;

    private const string UpsertSql =
        """
        INSERT INTO recipient (account_id, address, display_name, sent_count, received_count, last_seen_at)
        VALUES (@account, @address, @name, @sent, @received, @seenAt)
        ON CONFLICT (account_id, address) DO UPDATE SET
            display_name = CASE
                WHEN excluded.display_name IS NOT NULL
                     AND (recipient.display_name IS NULL OR excluded.last_seen_at >= recipient.last_seen_at)
                THEN excluded.display_name
                ELSE recipient.display_name
            END,
            sent_count = recipient.sent_count + excluded.sent_count,
            received_count = recipient.received_count + excluded.received_count,
            last_seen_at = max(recipient.last_seen_at, excluded.last_seen_at)
        """;

    /// <summary>更新這個交易新建立、而且要計算的郵件的往來紀錄。</summary>
    public void BeforeCommit(IWriteTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        MailWriteLog log = transaction.State<MailWriteLog>();
        if (log.Created.Count == 0)
        {
            return;
        }

        List<CreatedMessage> messages = transaction.Query(
            CreatedMessagesSql,
            r => new CreatedMessage(r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.GetString(3)),
            ("@ids", MailSql.JsonArray(log.Created.Select(m => m.Value))));
        foreach (CreatedMessage message in messages)
        {
            Record(transaction, message);
        }
    }

    private static void Record(IWriteTransaction transaction, CreatedMessage message)
    {
        Participants participants = Participants.Parse(message.Addresses);
        if (participants.From.Count + participants.To.Count + participants.Cc.Count > RecipientRules.MaxParticipants)
        {
            return;
        }

        string own = RecipientRules.Normalize(message.AccountAddress);
        bool sentByAccount = participants.From.Any(a => RecipientRules.Normalize(a.Address) == own);
        IEnumerable<EmailAddress> counted = sentByAccount
            ? participants.To.Concat(participants.Cc).Concat(participants.Bcc)
            : participants.From.Concat(participants.To).Concat(participants.Cc);

        // 依出現順序去重；同一個位址出現多次時取第一個非空的名稱
        var names = new Dictionary<string, string?>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (EmailAddress address in counted)
        {
            string normalized = RecipientRules.Normalize(address.Address);
            string? name = string.IsNullOrWhiteSpace(address.DisplayName) ? null : address.DisplayName.Trim();
            if (normalized == own || RecipientRules.IsExcluded(normalized, address.DisplayName))
            {
                continue;
            }

            if (names.TryGetValue(normalized, out string? existing))
            {
                names[normalized] = existing ?? name;
            }
            else
            {
                names[normalized] = name;
                order.Add(normalized);
            }
        }

        foreach (string address in order)
        {
            transaction.Execute(
                UpsertSql,
                ("@account", message.Account),
                ("@address", address),
                ("@name", names[address]),
                ("@sent", sentByAccount ? 1L : 0L),
                ("@received", sentByAccount ? 0L : 1L),
                ("@seenAt", message.ReceivedAt));
        }
    }

    private readonly record struct CreatedMessage(long Account, string Addresses, long ReceivedAt, string AccountAddress);

    /// <summary>郵件位址 JSON 中與收件者歷史有關的欄位；缺少或格式不符的項目視為空的。</summary>
    private sealed record Participants(List<EmailAddress> From, List<EmailAddress> To, List<EmailAddress> Cc, List<EmailAddress> Bcc)
    {
        public static Participants Parse(string json)
        {
            using var document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            return new Participants(List(root, "from"), List(root, "to"), List(root, "cc"), List(root, "bcc"));
        }

        private static List<EmailAddress> List(JsonElement root, string name)
        {
            var list = new List<EmailAddress>();
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out JsonElement array) || array.ValueKind != JsonValueKind.Array)
            {
                return list;
            }

            foreach (JsonElement item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                string? displayName = item.TryGetProperty("name", out JsonElement n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                string address = item.TryGetProperty("address", out JsonElement a) && a.ValueKind == JsonValueKind.String ? a.GetString()! : string.Empty;
                list.Add(new EmailAddress(displayName, address));
            }

            return list;
        }
    }
}
