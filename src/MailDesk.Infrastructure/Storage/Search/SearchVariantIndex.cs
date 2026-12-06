using MailDesk.Infrastructure.Conversion;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Storage.Search;

/// <summary>
/// 一個交易中整列重寫了主要索引列的郵件與寫入的索引欄位，依郵件識別碼。排在全文索引之後的變體索引以它取得同一份萃取結果，
/// 不必再讀一次內文；同一個交易中之後又被刪除的郵件會被移除。
/// </summary>
internal sealed class SearchIndexWrites
{
    private readonly Dictionary<long, SearchDocument> _documents = [];

    public IReadOnlyDictionary<long, SearchDocument> Documents => _documents;

    public void Written(long message, SearchDocument document) => _documents[message] = document;

    public void Removed(long message) => _documents.Remove(message);
}

/// <summary>
/// 簡繁通用的變體索引：在全文索引整列重寫郵件的主要索引列的同一個交易中，以目前的正規化寫入那些郵件的變體，
/// 並把 <c>search_document</c> 的變體版本設為正規化的版本。
/// </summary>
/// <remarks>
/// <para>
/// 變體是主旨、內文與附件檔名的正規化文字，以與主要索引相同的切分寫入兩個變體索引；與原文相同的欄位寫空字串，
/// 三個欄位都與原文相同時不寫變體列（變體版本照樣寫入，表示已經以這個版本處理過）。寄件者與收件者沒有變體。
/// </para>
/// <para>
/// 目前沒有正規化（功能關閉、引擎還在載入或無法使用、正規化器尚未建立）時不寫，變體版本維持全文索引寫入的空值，
/// 由背景的補上（<see cref="SearchVariantBackfill"/>）在正規化可以使用之後寫入。轉換是記憶體中的運算；引擎的載入從不在這裡發生。
/// </para>
/// <para>作為交易參與者時必須登錄在全文索引（<see cref="SearchIndex"/>）之後，才看得到它在交易中寫入的郵件。</para>
/// </remarks>
public sealed class SearchVariantIndex : ITransactionParticipant
{
    private const string InsertUnigram =
        "INSERT INTO search_variant_unigram (rowid, subject, body, attachments) VALUES (@id, @subject, @body, @attachments)";

    private const string InsertTrigram =
        "INSERT INTO search_variant_trigram (rowid, subject, body, attachments) VALUES (@id, @subject, @body, @attachments)";

    private readonly SearchNormalizationState _state;

    /// <param name="state">目前的正規化，由正規化器（<see cref="ChineseSearchTextNormalizer"/>）更新。</param>
    public SearchVariantIndex(SearchNormalizationState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _state = state;
    }

    /// <summary>以目前的正規化寫入這個交易中整列重寫了主要索引列的郵件的變體與變體版本。</summary>
    public void BeforeCommit(IWriteTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        IReadOnlyDictionary<long, SearchDocument> written = transaction.State<SearchIndexWrites>().Documents;
        if (written.Count == 0 || _state.Current is not { } normalization)
        {
            return;
        }

        // 全文索引整列重寫時已經刪除這些郵件的變體列，所以直接寫入
        foreach ((long message, SearchDocument document) in written)
        {
            Write(transaction, message, document, normalization);
        }
    }

    /// <summary>
    /// 寫入一封郵件的變體列（呼叫端要先刪除舊的列）並把變體版本設為 <paramref name="normalization"/> 的版本。
    /// 郵件沒有索引狀態時只寫變體列，不會建立索引狀態。
    /// </summary>
    internal static void Write(IWriteTransaction transaction, long message, SearchDocument document, SearchNormalization normalization)
    {
        string? subject = normalization.Normalize(document.Subject);
        string? body = normalization.Normalize(document.Body);
        string? attachments = normalization.Normalize(document.Attachments);
        if (subject is not null || body is not null || attachments is not null)
        {
            Insert(transaction, InsertUnigram, message, subject, body, attachments, SearchText.Segment);
            Insert(transaction, InsertTrigram, message, subject, body, attachments, SearchText.LatinText);
        }

        transaction.Execute(
            "UPDATE search_document SET variants_version = @version WHERE message_id = @id",
            ("@id", message),
            ("@version", normalization.Version));
    }

    /// <summary>刪除一封郵件的變體列（不存在時不做任何事）。</summary>
    internal static void Delete(IWriteTransaction transaction, long message)
    {
        transaction.Execute("DELETE FROM search_variant_unigram WHERE rowid = @id", ("@id", message));
        transaction.Execute("DELETE FROM search_variant_trigram WHERE rowid = @id", ("@id", message));
    }

    /// <summary>刪除一封郵件的變體列並把變體版本設為空。</summary>
    internal static void Clear(IWriteTransaction transaction, long message)
    {
        Delete(transaction, message);
        transaction.Execute("UPDATE search_document SET variants_version = NULL WHERE message_id = @id", ("@id", message));
    }

    private static void Insert(
        IWriteTransaction transaction,
        string sql,
        long message,
        string? subject,
        string? body,
        string? attachments,
        Func<string, string> segment) =>
        transaction.Execute(
            sql,
            ("@id", message),
            ("@subject", segment(subject ?? string.Empty)),
            ("@body", segment(body ?? string.Empty)),
            ("@attachments", segment(attachments ?? string.Empty)));
}
