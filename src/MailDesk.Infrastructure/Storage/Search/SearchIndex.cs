using System.Text.Json;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Storage.Search;

/// <summary>重建全文索引的進度。</summary>
/// <param name="Processed">已重寫的郵件數。</param>
/// <param name="Total">重建開始時的郵件數；重建期間新增的郵件可能讓已處理數超過它，只供估計。</param>
public readonly record struct SearchRebuildProgress(int Processed, int Total);

/// <summary>
/// 以郵件為單位的全文索引的維護：在寫入交易中隨郵件的新增、內文下載與清除整列重寫或刪除，以及背景重建。
/// 兩個索引的 rowid 都是郵件識別碼。
/// </summary>
/// <remarks>
/// <para>
/// 作為交易參與者時必須登錄在郵件儲存之後：被動到的郵件取自郵件儲存在交易中記錄的
/// <see cref="MailWriteLog"/>，索引的文字讀取提交前的資料。
/// </para>
/// <para>
/// 郵件寫入後標頭不再改變，快取回收也不重寫索引，所以內文被回收的郵件仍保留已經索引的內文；
/// 孤兒也保留在索引中，搜尋結果要排除不存在的郵件。
/// </para>
/// </remarks>
public sealed class SearchIndex : ITransactionParticipant
{
    /// <summary>重建時一個交易處理的郵件數。</summary>
    public const int RebuildBatchSize = 200;

    private const string DeleteUnigram = "DELETE FROM search_unigram WHERE rowid = @id";
    private const string DeleteTrigram = "DELETE FROM search_trigram WHERE rowid = @id";

    private const string InsertUnigram =
        "INSERT INTO search_unigram (rowid, subject, sender, recipients, body, variants) VALUES (@id, @subject, @sender, @recipients, @body, @variants)";

    private const string InsertTrigram =
        "INSERT INTO search_trigram (rowid, subject, sender, recipients, body, variants) VALUES (@id, @subject, @sender, @recipients, @body, @variants)";

    private readonly ContentStore _content;
    private readonly BodyTextDecoder? _decoder;

    /// <param name="content">讀取內文部分內容的內容檔案區。</param>
    /// <param name="decoder">內文的字元集解碼器；沒有時使用不記錄日誌的解碼器，規則相同。</param>
    public SearchIndex(ContentStore content, BodyTextDecoder? decoder = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        _content = content;
        _decoder = decoder;
    }

    /// <summary>
    /// 整列重寫這個交易中新增與寫入內文的郵件，刪除被清除的郵件。
    /// 同一個交易中被清除又以相同識別碼建立的郵件，以新的郵件重寫。
    /// </summary>
    public void BeforeCommit(IWriteTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        MailWriteLog log = transaction.State<MailWriteLog>();
        if (log.Created.Count == 0 && log.BodyWritten.Count == 0 && log.Deleted.Count == 0)
        {
            return;
        }

        HashSet<long> rewritten = [.. log.Created.Select(m => m.Value), .. log.BodyWritten.Select(m => m.Value)];
        Remove(transaction, [.. rewritten, .. log.Deleted.Select(m => m.Value)]);
        Insert(transaction, rewritten);
    }

    /// <summary>
    /// 清空兩個索引，再以背景請求由新到舊、每 <see cref="RebuildBatchSize"/> 封一個交易重寫所有郵件。
    /// 內文仍在本機的郵件，結果與增量維護相同；內文已被回收的郵件只剩標頭的欄位。
    /// 重建期間的寫入照常由增量維護處理，與重建的批次重疊時以整列重寫取得相同的結果。
    /// </summary>
    /// <param name="writer">寫入者。</param>
    /// <param name="progress">每個交易提交後回報進度；清空之後先回報一次已處理 0 封。</param>
    /// <param name="cancellationToken">
    /// 在批次之間取消；已提交的批次不復原，索引成為部分的，再次重建時從清空開始。
    /// </param>
    /// <exception cref="OperationCanceledException">重建被取消。</exception>
    public async Task RebuildAsync(IStorageWriter writer, IProgress<SearchRebuildProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(writer);
        int total = await writer.ExecuteAsync(
            WritePriority.Background,
            ChangeOrigin.Maintenance,
            transaction =>
            {
                transaction.Execute("INSERT INTO search_unigram (search_unigram) VALUES ('delete-all')");
                transaction.Execute("INSERT INTO search_trigram (search_trigram) VALUES ('delete-all')");
                return (int)transaction.Int64("SELECT count(*) FROM message");
            },
            cancellationToken).ConfigureAwait(false);
        progress?.Report(new SearchRebuildProgress(0, total));

        int processed = 0;
        long before = long.MaxValue;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            long cursor = before;
            List<long> batch = await writer.ExecuteAsync(
                WritePriority.Background,
                ChangeOrigin.Maintenance,
                transaction =>
                {
                    List<long> ids = transaction.Query(
                        "SELECT id FROM message WHERE id < @before ORDER BY id DESC LIMIT @limit",
                        r => r.GetInt64(0),
                        ("@before", cursor),
                        ("@limit", RebuildBatchSize));
                    Remove(transaction, ids);
                    Insert(transaction, ids);
                    return ids;
                },
                cancellationToken).ConfigureAwait(false);
            if (batch.Count == 0)
            {
                return;
            }

            processed += batch.Count;
            before = batch[^1];
            progress?.Report(new SearchRebuildProgress(processed, total));
            if (batch.Count < RebuildBatchSize)
            {
                return;
            }
        }
    }

    private static void Remove(IWriteTransaction transaction, IEnumerable<long> messages)
    {
        // 無內容的 FTS5 表以 rowid 逐列刪除最直接；刪除不存在的 rowid 不做任何事
        foreach (long message in messages.Distinct())
        {
            transaction.Execute(DeleteUnigram, ("@id", message));
            transaction.Execute(DeleteTrigram, ("@id", message));
        }
    }

    /// <summary>以目前（提交前）的資料寫入郵件的兩列索引；已經不存在的郵件略過。呼叫端要先刪除舊的列。</summary>
    private void Insert(IWriteTransaction transaction, IReadOnlyCollection<long> messages)
    {
        if (messages.Count == 0)
        {
            return;
        }

        string ids = MailSql.JsonArray(messages);
        Dictionary<long, List<SearchBodyPart>> bodies = [];
        foreach ((long message, string section, string contentType, string? charset, string hash) in transaction.Query(
            """
            SELECT message_id, section, content_type, charset, content_hash FROM message_part
            WHERE message_id IN (SELECT value FROM json_each(@ids)) AND role = 'body' AND content_hash IS NOT NULL
            ORDER BY message_id, section
            """,
            r => (r.GetInt64(0), r.GetString(1), r.GetString(2), r.StringOrNull(3), r.GetString(4)),
            ("@ids", ids)))
        {
            if (ReadContent(hash) is { } content)
            {
                if (!bodies.TryGetValue(message, out List<SearchBodyPart>? parts))
                {
                    parts = [];
                    bodies[message] = parts;
                }

                parts.Add(new SearchBodyPart(contentType, charset, content) { Message = new MessageId(message), Section = section });
            }
        }

        foreach ((long message, string subject, string addresses) in transaction.Query(
            "SELECT id, subject, addresses FROM message WHERE id IN (SELECT value FROM json_each(@ids))",
            r => (r.GetInt64(0), r.GetString(1), r.GetString(2)),
            ("@ids", ids)))
        {
            SearchDocument document = SearchDocument.Create(subject, ReadAddresses(addresses), bodies.GetValueOrDefault(message) ?? [], _decoder);
            Write(transaction, InsertUnigram, message, document, SearchText.Segment);
            Write(transaction, InsertTrigram, message, document, SearchText.LatinText);
        }
    }

    private static void Write(IWriteTransaction transaction, string sql, long message, SearchDocument document, Func<string, string> normalize) =>
        transaction.Execute(
            sql,
            ("@id", message),
            ("@subject", normalize(document.Subject)),
            ("@sender", normalize(document.Sender)),
            ("@recipients", normalize(document.Recipients)),
            ("@body", normalize(document.Body)),
            ("@variants", normalize(document.Variants)));

    /// <summary>內容檔案的位元組；檔案不存在時（例如被外部刪除）視為尚未下載。</summary>
    private byte[]? ReadContent(string hash)
    {
        if (!_content.TryOpenRead(ContentHash.Parse(hash), out Stream? stream))
        {
            return null;
        }

        using (stream)
        {
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }
    }

    /// <summary>讀出郵件位址 JSON 中的 From、To、Cc 與 Bcc；缺少或格式不符的項目視為空的。</summary>
    private static MessageAddresses ReadAddresses(string json)
    {
        using var document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        return new MessageAddresses
        {
            From = List(root, "from"),
            To = List(root, "to"),
            Cc = List(root, "cc"),
            Bcc = List(root, "bcc"),
        };

        static List<EmailAddress> List(JsonElement root, string name)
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
