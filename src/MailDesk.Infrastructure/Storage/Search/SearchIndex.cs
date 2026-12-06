using System.Text.Json;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Storage.Search;

/// <summary>重建全文索引的進度。</summary>
/// <param name="Processed">已重寫的郵件數。</param>
/// <param name="Total">重建開始時的郵件數；重建期間新增的郵件可能讓已處理數超過它，只供估計。</param>
public readonly record struct SearchRebuildProgress(int Processed, int Total);

/// <summary>
/// 以郵件為單位的全文索引的維護：在寫入交易中隨郵件的新增、內文下載與清除整列重寫或刪除，背景補上以舊規則索引的郵件，
/// 以及完整重建。兩個主要索引（主旨、寄件者、收件者、內文、附件檔名）與兩個變體索引的 rowid 都是郵件識別碼。
/// </summary>
/// <remarks>
/// <para>
/// 作為交易參與者時必須登錄在郵件儲存之後：被動到的郵件取自郵件儲存在交易中記錄的
/// <see cref="MailWriteLog"/>，索引的文字讀取提交前的資料。
/// </para>
/// <para>
/// 每封郵件在 <c>search_document</c> 有一列索引狀態，與它的索引列在同一個交易中寫入或刪除：索引版本是寫入時的
/// <see cref="CurrentVersion"/>，內文是否已索引是寫入時有沒有任何內文部分的內容。整列重寫時一併刪除郵件的變體索引列、
/// 變體版本為空：變體由之後的參與者或背景工作依新的內容寫入。
/// </para>
/// <para>
/// 郵件寫入後標頭與 MIME 結構（含附件檔名）不再改變——MIME 部分只在建立郵件的交易中寫入，沒有之後才補上結構的路徑——
/// 快取回收也不重寫索引，所以內文被回收的郵件仍保留已經索引的內文、內文是否已索引維持原值；
/// 孤兒也保留在索引中，搜尋結果要排除不存在的郵件。
/// </para>
/// </remarks>
public sealed class SearchIndex : ITransactionParticipant
{
    /// <summary>
    /// 目前的索引版本。正規化（<see cref="SearchText"/>）、欄位或萃取（<see cref="SearchDocument"/>）的規則改變時加一，
    /// 既有的郵件因此由 <see cref="BackfillAsync"/> 以新的規則補上。
    /// </summary>
    public const int CurrentVersion = 1;

    /// <summary>重建時一個交易處理的郵件數。</summary>
    public const int RebuildBatchSize = 200;

    /// <summary>補上時一個交易處理的郵件數：補上在應用程式執行期間進行，交易要短，才不會讓使用者的操作久等。</summary>
    public const int BackfillBatchSize = 50;

    private const string InsertUnigram =
        "INSERT INTO search_unigram (rowid, subject, sender, recipients, body, attachments) VALUES (@id, @subject, @sender, @recipients, @body, @attachments)";

    private const string InsertTrigram =
        "INSERT INTO search_trigram (rowid, subject, sender, recipients, body, attachments) VALUES (@id, @subject, @sender, @recipients, @body, @attachments)";

    private const string InsertDocument =
        "INSERT INTO search_document (message_id, index_version, body_indexed, variants_version) VALUES (@id, @version, @bodyIndexed, NULL)";

    /// <summary>郵件的所有索引列與索引狀態。無內容的 FTS5 表以 rowid 逐列刪除最直接；刪除不存在的 rowid 不做任何事。</summary>
    private static readonly string[] DeleteRows =
    [
        "DELETE FROM search_unigram WHERE rowid = @id",
        "DELETE FROM search_trigram WHERE rowid = @id",
        "DELETE FROM search_variant_unigram WHERE rowid = @id",
        "DELETE FROM search_variant_trigram WHERE rowid = @id",
        "DELETE FROM search_document WHERE message_id = @id",
    ];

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
    /// 整列重寫這個交易中新增與寫入內文的郵件（索引列與索引狀態），刪除被清除的郵件的索引列與索引狀態。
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
    /// 補上索引狀態的版本不是 <see cref="CurrentVersion"/>、或沒有索引狀態的郵件（例如資料庫移轉或索引規則改變之後）：
    /// 以背景優先級、維護來源的請求，每 <see cref="BackfillBatchSize"/> 封一個交易，依郵件識別碼由大到小
    /// （識別碼由收信時間產生，所以新的郵件先補上）整列重寫索引列與索引狀態，直到沒有剩下的郵件。
    /// </summary>
    /// <remarks>
    /// 補上期間的寫入照常由增量維護處理；兩者都是以交易中的資料整列重寫，所以與批次重疊時結果和只做增量維護相同。
    /// 批次的交易不記錄變更（索引列的改寫不改變郵件本身），不發布變更集；需要隨補上更新的訂閱者以進度判斷。
    /// 可以隨時取消並再次呼叫：剩下的郵件只依索引狀態判斷，不需要另外的檢查點。
    /// </remarks>
    /// <param name="writer">寫入者。</param>
    /// <param name="progress">
    /// 每個交易提交後同步回報一次（在提交後繼續執行的執行緒上，依序回報）。補上期間的回報
    /// <see cref="SearchIndexProgress.IsBackfilling"/> 為真；最後一次回報為假、剩下的郵件數為 0。
    /// 沒有任何郵件要補上時只回報一次。被取消時不另外回報。
    /// </param>
    /// <param name="cancellationToken">在批次之間取消；已提交的批次不復原。</param>
    /// <returns>這次重寫的郵件數。</returns>
    /// <exception cref="OperationCanceledException">補上被取消。</exception>
    public async Task<int> BackfillAsync(IStorageWriter writer, IProgress<SearchIndexProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(writer);
        int written = 0;
        int pending = 0;
        int total = 0;
        long before = long.MaxValue;
        bool first = true;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            long cursor = before;
            bool count = first;
            BackfillStep step = await writer.ExecuteAsync(
                WritePriority.Background,
                ChangeOrigin.Maintenance,
                transaction => Backfill(transaction, cursor, count),
                cancellationToken).ConfigureAwait(false);
            first = false;
            written += step.Written;
            if (step.Before is { } counted)
            {
                (pending, total) = counted;
            }

            pending = Math.Max(0, pending - step.Written);
            if (step.After is { } recounted)
            {
                // 這一輪已經走到最舊的郵件：精確地重新計算；仍有剩下的郵件（只可能在游標之上）時，再從最新的開始一輪
                (pending, total) = recounted;
                if (pending == 0)
                {
                    progress?.Report(new SearchIndexProgress(0, total, IsBackfilling: false));
                    return written;
                }

                before = long.MaxValue;
            }
            else
            {
                before = step.Last;
            }

            progress?.Report(new SearchIndexProgress(pending, total, IsBackfilling: true));
        }
    }

    /// <summary>
    /// 清空兩個主要索引、兩個變體索引與所有索引狀態，再以背景請求由新到舊、每 <see cref="RebuildBatchSize"/> 封一個交易
    /// 重寫所有郵件的索引列與索引狀態。內文仍在本機的郵件，結果與增量維護相同；內文已被回收的郵件只剩標頭與附件檔名的欄位，
    /// 內文是否已索引為否。變體在清空之後沒有任何郵件有，由變體的背景工作依功能是否開啟重新寫入。
    /// 重建期間的寫入照常由增量維護處理，與重建的批次重疊時以整列重寫取得相同的結果。
    /// </summary>
    /// <param name="writer">寫入者。</param>
    /// <param name="progress">每個交易提交後回報進度；清空之後先回報一次已處理 0 封。</param>
    /// <param name="cancellationToken">
    /// 在批次之間取消；已提交的批次不復原，索引成為部分的。還沒有重寫的郵件沒有索引狀態，
    /// 所以應用程式下次啟動時由 <see cref="BackfillAsync"/> 補上；再次重建則從清空開始。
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
                transaction.Execute("INSERT INTO search_variant_unigram (search_variant_unigram) VALUES ('delete-all')");
                transaction.Execute("INSERT INTO search_variant_trigram (search_variant_trigram) VALUES ('delete-all')");
                transaction.Execute("DELETE FROM search_document");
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

    /// <summary>
    /// 補上的一個交易：第一個交易先計算剩下的郵件數；重寫游標之下以舊規則索引的最新一批郵件；
    /// 不滿一批（這一輪已經沒有更舊的）時重新計算。
    /// </summary>
    private BackfillStep Backfill(IWriteTransaction transaction, long before, bool countFirst)
    {
        (int Pending, int Total)? counted = countFirst ? Count(transaction) : null;
        List<long> ids = transaction.Query(
            """
            SELECT id FROM message
            WHERE id < @before
              AND NOT EXISTS (SELECT 1 FROM search_document d WHERE d.message_id = message.id AND d.index_version = @version)
            ORDER BY id DESC LIMIT @limit
            """,
            r => r.GetInt64(0),
            ("@before", before),
            ("@version", CurrentVersion),
            ("@limit", BackfillBatchSize));
        Remove(transaction, ids);
        Insert(transaction, ids);
        (int Pending, int Total)? recounted = ids.Count < BackfillBatchSize ? Count(transaction) : null;
        return new BackfillStep(ids.Count, ids.Count > 0 ? ids[^1] : before, counted, recounted);
    }

    /// <summary>以舊規則索引或沒有索引狀態的郵件數，與郵件總數。</summary>
    private static (int Pending, int Total) Count(IWriteTransaction transaction)
    {
        (long total, long indexed) = transaction.Query(
            """
            SELECT count(*), count(d.message_id) FROM message m
            LEFT JOIN search_document d ON d.message_id = m.id AND d.index_version = @version
            """,
            r => (r.GetInt64(0), r.GetInt64(1)),
            ("@version", CurrentVersion))[0];
        return ((int)(total - indexed), (int)total);
    }

    private static void Remove(IWriteTransaction transaction, IEnumerable<long> messages)
    {
        SearchIndexWrites writes = transaction.State<SearchIndexWrites>();
        foreach (long message in messages.Distinct())
        {
            foreach (string sql in DeleteRows)
            {
                transaction.Execute(sql, ("@id", message));
            }

            writes.Removed(message);
        }
    }

    /// <summary>
    /// 以目前（提交前）的資料寫入郵件的兩列主要索引與索引狀態；已經不存在的郵件略過。呼叫端要先刪除舊的列。
    /// 寫入的索引欄位記在交易的 <see cref="SearchIndexWrites"/>，排在之後的變體索引以同一份萃取結果寫入變體。
    /// </summary>
    private void Insert(IWriteTransaction transaction, IReadOnlyCollection<long> messages)
    {
        SearchIndexWrites writes = transaction.State<SearchIndexWrites>();
        foreach ((long message, SearchDocument document, bool bodyIndexed) in Extract(transaction, messages))
        {
            Write(transaction, InsertUnigram, message, document, SearchText.Segment);
            Write(transaction, InsertTrigram, message, document, SearchText.LatinText);
            transaction.Execute(InsertDocument, ("@id", message), ("@version", CurrentVersion), ("@bodyIndexed", bodyIndexed ? 1 : 0));
            writes.Written(message, document);
        }
    }

    /// <summary>
    /// 以目前（提交前）的資料萃取郵件的索引欄位與「是否有任何內文部分的內容」；已經不存在的郵件略過。
    /// 內文從內容檔案區讀取，內文已被回收（或內容檔案不存在）的郵件內文是空字串。
    /// </summary>
    internal List<(long Message, SearchDocument Document, bool BodyIndexed)> Extract(IWriteTransaction transaction, IReadOnlyCollection<long> messages)
    {
        var documents = new List<(long, SearchDocument, bool)>();
        if (messages.Count == 0)
        {
            return documents;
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

        Dictionary<long, List<string>> attachments = [];
        foreach ((long message, string fileName) in transaction.Query(
            """
            SELECT message_id, file_name FROM message_part
            WHERE message_id IN (SELECT value FROM json_each(@ids)) AND role = 'attachment' AND file_name IS NOT NULL
            ORDER BY message_id, section
            """,
            r => (r.GetInt64(0), r.GetString(1)),
            ("@ids", ids)))
        {
            if (!attachments.TryGetValue(message, out List<string>? names))
            {
                names = [];
                attachments[message] = names;
            }

            names.Add(fileName);
        }

        foreach ((long message, string subject, string addresses) in transaction.Query(
            "SELECT id, subject, addresses FROM message WHERE id IN (SELECT value FROM json_each(@ids))",
            r => (r.GetInt64(0), r.GetString(1), r.GetString(2)),
            ("@ids", ids)))
        {
            List<SearchBodyPart>? body = bodies.GetValueOrDefault(message);
            SearchDocument document = SearchDocument.Create(subject, ReadAddresses(addresses), body ?? [], attachments.GetValueOrDefault(message), _decoder);
            documents.Add((message, document, body is not null));
        }

        return documents;
    }

    private static void Write(IWriteTransaction transaction, string sql, long message, SearchDocument document, Func<string, string> normalize) =>
        transaction.Execute(
            sql,
            ("@id", message),
            ("@subject", normalize(document.Subject)),
            ("@sender", normalize(document.Sender)),
            ("@recipients", normalize(document.Recipients)),
            ("@body", normalize(document.Body)),
            ("@attachments", normalize(document.Attachments)));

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

    /// <summary>補上的一個交易的結果。</summary>
    /// <param name="Written">重寫的郵件數。</param>
    /// <param name="Last">這批中最舊（識別碼最小）的郵件；沒有任何郵件時是原本的游標。</param>
    /// <param name="Before">第一個交易在重寫之前計算的剩下的郵件數與總數。</param>
    /// <param name="After">不滿一批時在重寫之後重新計算的剩下的郵件數與總數。</param>
    private readonly record struct BackfillStep(int Written, long Last, (int Pending, int Total)? Before, (int Pending, int Total)? After);
}
