using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Operations;

namespace MailDesk.Infrastructure.Storage.Mail;

public sealed partial class MailStore
{
    /// <summary>摘要最多的字元數；超過時由儲存截斷。</summary>
    public const int MaxSnippetLength = 400;

    /// <summary>
    /// 下載完整性：有完整原始內容時為 2；否則至少有一個內文部分、而且所有內文部分都已下載時為 1；其他情形為 0。
    /// 在 UPDATE 中使用時，<c>raw_content_hash</c> 讀到的是更新前的值，所以同一個敘述不能同時改變它。
    /// </summary>
    private const string DownloadStateExpression =
        """
        CASE
            WHEN raw_content_hash IS NOT NULL THEN 2
            WHEN EXISTS (SELECT 1 FROM message_part p WHERE p.message_id = message.id AND p.role = 'body')
             AND NOT EXISTS (SELECT 1 FROM message_part p WHERE p.message_id = message.id AND p.role = 'body' AND p.content_hash IS NULL) THEN 1
            ELSE 0
        END
        """;

    /// <summary>
    /// 寫入一個 MIME 部分的內容：內容檔案的雜湊、解碼後的大小與抓取時間，並重新計算下載完整性。
    /// 內容檔案必須已經完整存在於內容檔案區。
    /// </summary>
    /// <exception cref="InvalidOperationException">郵件沒有這個部分。</exception>
    public void WritePartContent(IWriteTransaction transaction, MessageId message, string section, string contentHash, long size)
    {
        MailTransactionState state = Begin(transaction);
        ArgumentNullException.ThrowIfNull(section);
        ValidateHash(contentHash);
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        MessageRow row = LoadMessage(transaction, message);
        List<string> roles = transaction.Query(
            "UPDATE message_part SET content_hash = @contentHash, fetched_at = @now, size = @size WHERE message_id = @id AND section = @section RETURNING role",
            r => r.GetString(0),
            ("@contentHash", contentHash),
            ("@now", Now(state)),
            ("@size", size),
            ("@id", row.Id),
            ("@section", section));
        if (roles.Count == 0)
        {
            throw new InvalidOperationException($"Message {row.Id} has no part {section}.");
        }

        transaction.Execute($"UPDATE message SET download_state = {DownloadStateExpression} WHERE id = @id", ("@id", row.Id));
        if (roles[0] == MailSql.BodyPartRole)
        {
            transaction.State<MailWriteLog>().BodyContentWritten(row.Id);
        }

        Touch(transaction, state, row, thread: false);
    }

    /// <summary>寫入完整原始內容的雜湊與抓取時間；下載完整性成為完整原始內容。內容檔案必須已經完整存在。</summary>
    public void WriteRawContent(IWriteTransaction transaction, MessageId message, string contentHash)
    {
        MailTransactionState state = Begin(transaction);
        ValidateHash(contentHash);
        MessageRow row = LoadMessage(transaction, message);
        transaction.Execute(
            "UPDATE message SET raw_content_hash = @contentHash, raw_fetched_at = @now, download_state = 2 WHERE id = @id",
            ("@contentHash", contentHash),
            ("@now", Now(state)),
            ("@id", row.Id));
        Touch(transaction, state, row, thread: false);
    }

    /// <summary>寫入摘要；超過 <see cref="MaxSnippetLength"/> 個字元時截斷。摘要隨內文一起寫入。</summary>
    public void SetSnippet(IWriteTransaction transaction, MessageId message, string? snippet)
    {
        MailTransactionState state = Begin(transaction);
        MessageRow row = LoadMessage(transaction, message);
        string? value = Truncate(snippet);
        if (transaction.Execute("UPDATE message SET snippet = @value WHERE id = @id AND snippet IS NOT @value", ("@value", value), ("@id", row.Id)) > 0)
        {
            Touch(transaction, state, row, thread: true);
        }
    }

    /// <summary>
    /// 清除帳號中成為孤兒的時間早於 <paramref name="orphanedBefore"/> 的郵件，最多 <paramref name="limit"/> 封；
    /// 討論串的最後一封郵件被清除時一併刪除討論串（它的參照也串聯刪除）。
    /// </summary>
    /// <remarks>
    /// 時間界線由同步決定：帳號的每個被同步的資料夾都成功處理過之後，界線才會晚於被其他用戶端搬走的郵件成為孤兒的時間，
    /// 所以郵件在目的資料夾被看到之前不會被清除。其他帳號的孤兒不受影響。
    /// 還是未結束操作的目標的郵件也不清除：那些操作還要以它找到或放棄目標。
    /// </remarks>
    public ContentRelease PurgeOrphans(IWriteTransaction transaction, AccountId account, DateTimeOffset orphanedBefore, int limit)
    {
        MailTransactionState state = Begin(transaction);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        // 先讓這個交易中的變動反映到孤兒時間，再依它選取
        Recompute(transaction, state);
        List<MessageRow> purged = transaction.Query(
            $"""
            SELECT id, account_id, thread_id FROM message
            WHERE account_id = @account AND orphaned_at < @cutoff
              AND NOT EXISTS (
                  SELECT 1 FROM operation_target t JOIN operation o ON o.id = t.operation_id
                  WHERE t.message_id = message.id AND o.state IN {OperationSql.Unfinished})
            ORDER BY orphaned_at, id LIMIT @limit
            """,
            r => new MessageRow(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2)),
            ("@account", account.Value),
            ("@cutoff", orphanedBefore.ToUnixTimeMilliseconds()),
            ("@limit", limit));
        if (purged.Count == 0)
        {
            return new ContentRelease(0, []);
        }

        string ids = MailSql.JsonArray(purged.Select(m => m.Id));
        List<string> hashes = ReferencedHashes(transaction, ids);
        transaction.Execute("DELETE FROM message WHERE id IN (SELECT value FROM json_each(@ids))", ("@ids", ids));

        // 孤兒不屬於任何集合，所以討論串的成員關係與彙總都不變；只有失去所有郵件的討論串要刪除
        HashSet<FolderId> none = [];
        foreach (long thread in transaction.Query(
            """
            DELETE FROM thread
            WHERE id IN (SELECT value FROM json_each(@threads)) AND NOT EXISTS (SELECT 1 FROM message WHERE message.thread_id = thread.id)
            RETURNING id
            """,
            r => r.GetInt64(0),
            ("@threads", MailSql.JsonArray(purged.Select(m => m.Thread).Distinct()))))
        {
            state.Threads.Remove(thread);
            transaction.Changes.ThreadChanged(new ThreadId(thread), account, none, none);
        }

        MailWriteLog log = transaction.State<MailWriteLog>();
        foreach (MessageRow message in purged)
        {
            state.Messages.Remove(message.Id);
            log.MessageDeleted(message.Id);
            transaction.Changes.MessageChanged(new MessageId(message.Id), new ThreadId(message.Thread), new AccountId(message.Account));
        }

        return new ContentRelease(purged.Count, Unreferenced(transaction, hashes));
    }

    /// <summary>
    /// 快取回收的資料庫部分：選出收信時間早於 <paramref name="receivedBefore"/>、已下載的內容（MIME 部分與完整原始內容）
    /// 都在 <paramref name="fetchedBefore"/> 之前抓取、不是草稿、不屬於本機封存的郵件（最多 <paramref name="limit"/> 封），
    /// 移除它們的 MIME 部分內容與完整原始內容的參照，並重新計算下載完整性。
    /// 本機封存的原始內容是使用者的資料，沒有伺服器可以重新下載，所以永遠不回收。
    /// </summary>
    public ContentRelease EvictContent(IWriteTransaction transaction, DateTimeOffset receivedBefore, DateTimeOffset fetchedBefore, int limit)
    {
        MailTransactionState state = Begin(transaction);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        // 草稿旗標要反映這個交易中的變動
        Recompute(transaction, state);
        List<MessageRow> evicted = transaction.Query(
            $"""
            SELECT id, account_id, thread_id FROM message
            WHERE received_at < @receivedBefore AND is_draft = 0
              AND account_id NOT IN (SELECT id FROM account WHERE kind = '{LocalArchiveKind}')
              AND (raw_content_hash IS NOT NULL
                   OR EXISTS (SELECT 1 FROM message_part p WHERE p.message_id = message.id AND p.content_hash IS NOT NULL))
              AND NOT EXISTS (SELECT 1 FROM message_part p WHERE p.message_id = message.id AND p.fetched_at >= @fetchedBefore)
              AND (raw_fetched_at IS NULL OR raw_fetched_at < @fetchedBefore)
            ORDER BY received_at, id
            LIMIT @limit
            """,
            r => new MessageRow(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2)),
            ("@receivedBefore", receivedBefore.ToUnixTimeMilliseconds()),
            ("@fetchedBefore", fetchedBefore.ToUnixTimeMilliseconds()),
            ("@limit", limit));
        if (evicted.Count == 0)
        {
            return new ContentRelease(0, []);
        }

        string ids = MailSql.JsonArray(evicted.Select(m => m.Id));
        List<string> hashes = ReferencedHashes(transaction, ids);
        transaction.Execute(
            "UPDATE message_part SET content_hash = NULL, fetched_at = NULL WHERE message_id IN (SELECT value FROM json_each(@ids)) AND content_hash IS NOT NULL",
            ("@ids", ids));
        transaction.Execute("UPDATE message SET raw_content_hash = NULL, raw_fetched_at = NULL, download_state = 0 WHERE id IN (SELECT value FROM json_each(@ids))", ("@ids", ids));
        foreach (MessageRow message in evicted)
        {
            Touch(transaction, state, message, thread: false);
        }

        return new ContentRelease(evicted.Count, Unreferenced(transaction, hashes));
    }

    /// <summary>
    /// 內容檔案不存在時（例如被外部刪除），移除所有郵件對這個雜湊的參照並重新計算下載完整性，
    /// 之後視為尚未下載。
    /// </summary>
    public void RemoveContentReferences(IWriteTransaction transaction, string contentHash)
    {
        MailTransactionState state = Begin(transaction);
        ValidateHash(contentHash);
        List<long> messages = transaction.Query(
            "UPDATE message_part SET content_hash = NULL, fetched_at = NULL WHERE content_hash = @contentHash RETURNING message_id",
            r => r.GetInt64(0),
            ("@contentHash", contentHash));
        messages.AddRange(transaction.Query(
            "UPDATE message SET raw_content_hash = NULL, raw_fetched_at = NULL, download_state = 0 WHERE raw_content_hash = @contentHash RETURNING id",
            r => r.GetInt64(0),
            ("@contentHash", contentHash)));
        if (messages.Count == 0)
        {
            return;
        }

        transaction.Execute(
            $"UPDATE message SET download_state = {DownloadStateExpression} WHERE id IN (SELECT value FROM json_each(@ids))",
            ("@ids", MailSql.JsonArray(messages.Distinct())));
        Touch(transaction, state, messages, threads: false, changed: true);
    }

    private static void ValidateHash(string contentHash)
    {
        ArgumentNullException.ThrowIfNull(contentHash);
        if (contentHash.Length != 64 || !contentHash.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f'))
        {
            throw new ArgumentException("A content hash is 64 lowercase hexadecimal characters.", nameof(contentHash));
        }
    }

    private static string? Truncate(string? snippet)
    {
        if (snippet is null || snippet.Length <= MaxSnippetLength)
        {
            return snippet;
        }

        // 不把代理字組從中間切開
        int length = char.IsHighSurrogate(snippet[MaxSnippetLength - 1]) ? MaxSnippetLength - 1 : MaxSnippetLength;
        return snippet[..length];
    }

    /// <summary>一批郵件參照的內容雜湊（MIME 部分與完整原始內容）。</summary>
    private static List<string> ReferencedHashes(IWriteTransaction transaction, string messageIds) =>
        transaction.Query(
            """
            SELECT content_hash FROM message_part WHERE message_id IN (SELECT value FROM json_each(@ids)) AND content_hash IS NOT NULL
            UNION
            SELECT raw_content_hash FROM message WHERE id IN (SELECT value FROM json_each(@ids)) AND raw_content_hash IS NOT NULL
            """,
            r => r.GetString(0),
            ("@ids", messageIds));

    /// <summary>其中已經沒有任何郵件參照的雜湊。</summary>
    private static List<string> Unreferenced(IWriteTransaction transaction, List<string> hashes)
    {
        if (hashes.Count == 0)
        {
            return [];
        }

        HashSet<string> referenced = [.. transaction.Query(
            """
            SELECT content_hash FROM message_part WHERE content_hash IN (SELECT value FROM json_each(@values))
            UNION
            SELECT raw_content_hash FROM message WHERE raw_content_hash IN (SELECT value FROM json_each(@values))
            """,
            r => r.GetString(0),
            ("@values", MailSql.JsonArray(hashes)))];
        return [.. hashes.Where(h => !referenced.Contains(h)).Order(StringComparer.Ordinal)];
    }
}
