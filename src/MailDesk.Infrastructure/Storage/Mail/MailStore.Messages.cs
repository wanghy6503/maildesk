using MailDesk.Core.Mail;
using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Storage.Mail;

public sealed partial class MailStore
{
    /// <summary>
    /// 寫入一封郵件。同一帳號已有相同識別鍵的郵件時傳回它，不改變它的任何資料；
    /// 否則以收信時間產生識別碼、歸入討論串並寫入標頭與 MIME 結構。
    /// </summary>
    /// <remarks>
    /// 新的郵件還沒有副本，所以是孤兒；同一個交易中以 <see cref="UpsertPlacement"/> 寫入副本之後它才出現在清單中。
    /// 收信時間是這份副本的接收時間，沒有時使用 Date 標頭，兩者都沒有時使用寫入的時間。
    /// </remarks>
    public StoredMessage WriteMessage(IWriteTransaction transaction, AccountId account, IncomingMessage message)
    {
        MailTransactionState state = Begin(transaction);
        ArgumentNullException.ThrowIfNull(message);
        AccountFacts facts = Account(transaction, state, account.Value);
        MessageAddresses addresses = message.Addresses;

        string key = MessageIdentity.ComputeKey(
            facts.UsesLabels,
            message.ProviderMessageId,
            message.MessageIdHeader,
            message.Date,
            message.Subject,
            addresses.From.Select(a => a.Address),
            addresses.To.Select(a => a.Address),
            addresses.Cc.Select(a => a.Address));
        List<(long Id, long Thread)> existing = transaction.Query(
            "SELECT id, thread_id FROM message WHERE account_id = @account AND identity_key = @key",
            r => (r.GetInt64(0), r.GetInt64(1)),
            ("@account", account.Value),
            ("@key", key));
        if (existing.Count > 0)
        {
            return new StoredMessage(new MessageId(existing[0].Id), new ThreadId(existing[0].Thread), Created: false);
        }

        long now = Now(state);
        long receivedAt = (message.ReceivedAt ?? message.Date)?.ToUnixTimeMilliseconds() ?? now;
        long id = MessageIdLayout.Allocate(
            receivedAt,
            second => transaction.Int64OrNull(
                "SELECT max(id) FROM message WHERE id BETWEEN @first AND @last",
                ("@first", MessageIdLayout.FirstIdOf(second)),
                ("@last", MessageIdLayout.LastIdOf(second))));

        var sample = ReferenceSample.Create(message.MessageIdHeader, message.InReplyTo, message.References);
        long thread = AssignThread(transaction, account.Value, facts, message.ProviderThreadId, sample);

        string headerMessageId = MessageIdentity.NormalizeMessageId(message.MessageIdHeader);
        string inReplyTo = message.InReplyTo.Count > 0 ? MessageIdentity.NormalizeMessageId(message.InReplyTo[^1]) : string.Empty;
        transaction.Execute(
            """
            INSERT INTO message (id, account_id, thread_id, identity_key, header_message_id, in_reply_to, reference_ids,
                                 subject, addresses, sent_at, received_at, size, list_unsubscribe, list_unsubscribe_post, orphaned_at)
            VALUES (@id, @account, @thread, @key, @headerMessageId, @inReplyTo, @references,
                    @subject, @addresses, @sentAt, @receivedAt, @size, @listUnsubscribe, @listUnsubscribePost, @now)
            """,
            ("@id", id),
            ("@account", account.Value),
            ("@thread", thread),
            ("@key", key),
            ("@headerMessageId", headerMessageId.Length > 0 ? headerMessageId : null),
            ("@inReplyTo", inReplyTo.Length > 0 ? inReplyTo : null),
            ("@references", MailJson.Strings(message.References.Select(MessageIdentity.NormalizeMessageId).Where(v => v.Length > 0))),
            ("@subject", message.Subject ?? string.Empty),
            ("@addresses", MailJson.Addresses(addresses)),
            ("@sentAt", message.Date?.ToUnixTimeMilliseconds()),
            ("@receivedAt", receivedAt),
            ("@size", message.Size),
            ("@listUnsubscribe", message.ListUnsubscribe),
            ("@listUnsubscribePost", message.ListUnsubscribePost),
            ("@now", now));

        foreach (MessagePart part in message.Parts)
        {
            transaction.Execute(
                """
                INSERT INTO message_part (message_id, section, content_type, charset, role, file_name, content_id, size, transfer_encoding)
                VALUES (@id, @section, @contentType, @charset, @role, @fileName, @contentId, @size, @transferEncoding)
                """,
                ("@id", id),
                ("@section", part.Section),
                ("@contentType", part.ContentType),
                ("@charset", part.Charset),
                ("@role", MailSql.Name(part.Role)),
                ("@fileName", part.FileName),
                ("@contentId", part.ContentId),
                ("@size", part.Size),
                ("@transferEncoding", part.TransferEncoding));
        }

        Touch(transaction, state, new MessageRow(id, account.Value, thread), thread: true);
        transaction.State<MailWriteLog>().MessageCreated(id);
        return new StoredMessage(new MessageId(id), new ThreadId(thread), Created: true);
    }

    /// <summary>
    /// 決定新郵件所屬的討論串。使用標籤的帳號有提供者的討論串識別時以它決定；其他情形依參照取樣的順序
    /// 找第一個已登記的值，都沒有時建立新的討論串。之後把取樣中還沒有登記的值都指向這個討論串，
    /// 已經指向其他討論串的值不變：不以主旨歸併，也不合併既有的討論串。
    /// </summary>
    private static long AssignThread(IWriteTransaction transaction, long account, AccountFacts facts, string? providerThreadId, ReferenceSample sample)
    {
        string values = MailSql.JsonArray(sample.Values);
        string? provider = null;
        long? thread = null;
        if (facts.UsesLabels && !string.IsNullOrWhiteSpace(providerThreadId))
        {
            provider = providerThreadId.Trim();
            thread = transaction.Int64OrNull(
                "SELECT id FROM thread WHERE account_id = @account AND provider_thread_id = @provider", ("@account", account), ("@provider", provider));
        }
        else if (sample.Values.Count > 0)
        {
            Dictionary<string, long> found = transaction.Query(
                    """
                    SELECT header_message_id, thread_id FROM thread_reference
                    WHERE account_id = @account AND header_message_id IN (SELECT value FROM json_each(@values))
                    """,
                    r => (Value: r.GetString(0), Thread: r.GetInt64(1)),
                    ("@account", account),
                    ("@values", values))
                .ToDictionary(r => r.Value, r => r.Thread, StringComparer.Ordinal);
            foreach (string value in sample.LookupOrder)
            {
                if (found.TryGetValue(value, out long match))
                {
                    thread = match;
                    break;
                }
            }
        }

        thread ??= transaction.Int64(
            "INSERT INTO thread (account_id, provider_thread_id) VALUES (@account, @provider) RETURNING id", ("@account", account), ("@provider", provider));

        if (sample.Values.Count > 0)
        {
            // SELECT 之後的 ON CONFLICT 需要 WHERE 子句，否則會被當成聯結的一部分
            transaction.Execute(
                """
                INSERT INTO thread_reference (account_id, header_message_id, thread_id)
                SELECT @account, value, @thread FROM json_each(@values) WHERE true
                ON CONFLICT (account_id, header_message_id) DO NOTHING
                """,
                ("@account", account),
                ("@values", values),
                ("@thread", thread));
        }

        return thread.Value;
    }
}
