using MailDesk.Core.Mail;
using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Storage.Mail;

public sealed partial class MailStore
{
    /// <summary>本機草稿郵件識別鍵的前置字串，後面接草稿的識別碼；同步的識別鍵不會以它開頭。</summary>
    internal const string LocalDraftKeyPrefix = "d:";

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
        RequireServerAccount(facts);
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

        return InsertMessage(transaction, state, account, facts, key, message);
    }

    /// <summary>
    /// 以指定的識別鍵寫入一封新的郵件：以收信時間產生識別碼、歸入討論串，寫入標頭與 MIME 結構。
    /// 呼叫端已確認同一帳號沒有這個識別鍵的郵件。新的郵件還沒有副本，所以是孤兒。
    /// </summary>
    private static StoredMessage InsertMessage(IWriteTransaction transaction, MailTransactionState state, AccountId account, AccountFacts facts, string key, IncomingMessage message)
    {
        MessageAddresses addresses = message.Addresses;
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
    /// 寫入一份編輯中草稿的本機草稿郵件：識別鍵是 <c>d:</c> 加草稿識別碼，識別碼由保存的時間產生；
    /// 討論串是 <paramref name="thread"/>（必須屬於同一帳號而且仍然存在），否則建立新的討論串。
    /// 它不登記參照，所以伺服器上的副本與之後的回覆不會因為它而歸入這個討論串；它沒有 MIME 部分。
    /// </summary>
    /// <remarks>
    /// 郵件的本機副本只在重算時由草稿推導（草稿的 <c>message_id</c> 必須在同一個交易中指向它），
    /// 所以它在提交前就出現在草稿的集合與所有郵件檢視集合中、是草稿、不是孤兒。
    /// </remarks>
    internal StoredMessage WriteLocalDraftMessage(IWriteTransaction transaction, AccountId account, ThreadId? thread, LocalDraftMessage content)
    {
        MailTransactionState state = Begin(transaction);
        ArgumentNullException.ThrowIfNull(content);
        Account(transaction, state, account.Value);

        long id = MessageIdLayout.Allocate(
            content.SavedAt,
            second => transaction.Int64OrNull(
                "SELECT max(id) FROM message WHERE id BETWEEN @first AND @last",
                ("@first", MessageIdLayout.FirstIdOf(second)),
                ("@last", MessageIdLayout.LastIdOf(second))));
        long? existing = thread is { } wanted
            ? transaction.Int64OrNull("SELECT id FROM thread WHERE id = @id AND account_id = @account", ("@id", wanted.Value), ("@account", account.Value))
            : null;
        long threadId = existing ?? transaction.Int64("INSERT INTO thread (account_id) VALUES (@account) RETURNING id", ("@account", account.Value));

        transaction.Execute(
            """
            INSERT INTO message (id, account_id, thread_id, identity_key, header_message_id, in_reply_to, reference_ids,
                                 subject, addresses, received_at, snippet)
            VALUES (@id, @account, @thread, @key, @headerMessageId, @inReplyTo, @references, @subject, @addresses, @receivedAt, @snippet)
            """,
            ("@id", id),
            ("@account", account.Value),
            ("@thread", threadId),
            ("@key", LocalDraftKeyPrefix + content.Draft.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("@headerMessageId", content.HeaderMessageId),
            ("@inReplyTo", content.InReplyTo),
            ("@references", MailJson.Strings(content.References)),
            ("@subject", content.Subject),
            ("@addresses", MailJson.Addresses(content.Addresses)),
            ("@receivedAt", content.SavedAt),
            ("@snippet", Truncate(content.Snippet)));

        Touch(transaction, state, new MessageRow(id, account.Value, threadId), thread: true);
        transaction.State<MailWriteLog>().MessageCreated(id);
        return new StoredMessage(new MessageId(id), new ThreadId(threadId), Created: true);
    }

    /// <summary>
    /// 保存草稿之後更新它的本機草稿郵件：Message-ID、In-Reply-To、References、主旨、收件者、摘要與收信時間（最後保存的時間）。
    /// 識別碼與所屬的討論串不變。
    /// </summary>
    /// <exception cref="InvalidOperationException">郵件不存在。</exception>
    internal void UpdateLocalDraftMessage(IWriteTransaction transaction, MessageId message, LocalDraftMessage content)
    {
        MailTransactionState state = Begin(transaction);
        ArgumentNullException.ThrowIfNull(content);
        MessageRow row = LoadMessage(transaction, message);
        transaction.Execute(
            """
            UPDATE message SET header_message_id = @headerMessageId, in_reply_to = @inReplyTo, reference_ids = @references,
                               subject = @subject, addresses = @addresses, received_at = @receivedAt, snippet = @snippet
            WHERE id = @id
            """,
            ("@headerMessageId", content.HeaderMessageId),
            ("@inReplyTo", content.InReplyTo),
            ("@references", MailJson.Strings(content.References)),
            ("@subject", content.Subject),
            ("@addresses", MailJson.Addresses(content.Addresses)),
            ("@receivedAt", content.SavedAt),
            ("@snippet", Truncate(content.Snippet)),
            ("@id", row.Id));

        // 一般郵件寫入後標頭不再改變，本機草稿郵件卻在每次保存時改變主旨與收件者：記為內容已寫入，全文索引因此整列重寫
        transaction.State<MailWriteLog>().BodyContentWritten(row.Id);
        Touch(transaction, state, row, thread: true);
    }

    /// <summary>
    /// 刪除本機草稿郵件（草稿被捨棄、提交、刪除或改屬其他帳號時）。它是討論串的最後一封郵件時連同討論串刪除：
    /// 先依剩下的郵件重算討論串的成員關係與計數，再刪除已經沒有任何郵件的討論串。郵件已不存在時不做任何事。
    /// </summary>
    internal void DeleteLocalDraftMessage(IWriteTransaction transaction, MessageId message)
    {
        MailTransactionState state = Begin(transaction);
        List<MessageRow> rows = transaction.Query(
            "SELECT id, account_id, thread_id FROM message WHERE id = @id",
            r => new MessageRow(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2)),
            ("@id", message.Value));
        if (rows.Count == 0)
        {
            return;
        }

        MessageRow row = rows[0];
        transaction.Execute("DELETE FROM message WHERE id = @id", ("@id", row.Id));
        state.Messages.Remove(row.Id);
        transaction.State<MailWriteLog>().MessageDeleted(row.Id);
        transaction.Changes.MessageChanged(new MessageId(row.Id), new ThreadId(row.Thread), new AccountId(row.Account));
        state.Threads.Add(row.Thread);
        Recompute(transaction, state);

        if (transaction.Execute(
            "DELETE FROM thread WHERE id = @thread AND NOT EXISTS (SELECT 1 FROM message WHERE message.thread_id = @thread)",
            ("@thread", row.Thread)) > 0)
        {
            HashSet<FolderId> none = [];
            transaction.Changes.ThreadChanged(new ThreadId(row.Thread), new AccountId(row.Account), none, none);
        }
    }

    /// <summary>
    /// 記下同一帳號中 Message-ID 為 <paramref name="headerMessageId"/>（不含角括號的正規化形式）的郵件要重算：
    /// 草稿建立、刪除、改變狀態或 Message-ID 時，伺服器上的同一份草稿是否被取代隨之改變。
    /// </summary>
    internal void TouchMessagesWithMessageId(IWriteTransaction transaction, AccountId account, string headerMessageId)
    {
        MailTransactionState state = Begin(transaction);
        ArgumentException.ThrowIfNullOrEmpty(headerMessageId);
        Touch(
            transaction,
            state,
            transaction.Query(
                "SELECT id FROM message WHERE account_id = @account AND header_message_id = @header",
                r => r.GetInt64(0),
                ("@account", account.Value),
                ("@header", headerMessageId)),
            threads: false,
            changed: false);
    }

    /// <summary>
    /// 帳號草稿角色的集合新增、刪除或換人時，帳號所有編輯中草稿的本機副本跟著搬到新的位置：
    /// 旗標不變，但成員關係改變，所以連同討論串一起重算。
    /// </summary>
    private static void TouchLocalDrafts(IWriteTransaction transaction, MailTransactionState state, long account) =>
        Touch(
            transaction,
            state,
            transaction.Query(
                "SELECT message_id FROM draft WHERE account_id = @account AND state = 'editing' AND message_id IS NOT NULL",
                r => r.GetInt64(0),
                ("@account", account)),
            threads: true,
            changed: false);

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

/// <summary>本機草稿郵件的內容，全部取自草稿。</summary>
/// <param name="Draft">草稿的識別碼，成為識別鍵的一部分。</param>
/// <param name="HeaderMessageId">草稿的 Message-ID（不含角括號的正規化形式）。</param>
/// <param name="InReplyTo">In-Reply-To（同樣的形式）；沒有時為 <see langword="null"/>。</param>
/// <param name="References">References 的識別（同樣的形式），依標頭的順序。</param>
/// <param name="Subject">主旨。</param>
/// <param name="Addresses">寄件者（寄件身分；還沒有選擇時是空的）、收件者、副本、密件副本與回覆地址。</param>
/// <param name="SavedAt">最後保存的時間（Unix 毫秒），作為收信時間。</param>
/// <param name="Snippet">摘要：內文純文字的開頭；超過上限時由儲存截斷。</param>
internal sealed record LocalDraftMessage(
    long Draft,
    string HeaderMessageId,
    string? InReplyTo,
    IReadOnlyList<string> References,
    string Subject,
    MessageAddresses Addresses,
    long SavedAt,
    string? Snippet);
