using System.Globalization;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ThreadMessage = MailDesk.Core.Mailbox.ThreadMessage;

namespace MailDesk.Infrastructure.Storage.Reading;

/// <summary>
/// 以郵件資料庫與內容檔案區實作的討論串內容：只列出存在的郵件（至少有一份副本），依收信時間由舊到新；
/// 內文取自內文角色的 MIME 部分，以 <see cref="BodyTextDecoder"/> 依部分的字元集解碼（與摘要、全文索引的規則相同）。
/// 不隨變更更新，呼叫端要新的內容時重新讀取。
/// </summary>
/// <remarks>
/// 資料庫參照的內容檔案不存在時（例如被外部刪除）視為尚未下載：回傳 <see langword="null"/>，
/// 並以維護請求移除該參照、重新計算下載完整性，例外不交給介面。
/// </remarks>
public sealed partial class StorageThreadReader : IThreadReader
{
    private const string ThreadSql =
        "SELECT t.account_id, t.subject, a.kind = '" + MailStore.LocalArchiveKind + "' FROM thread t JOIN account a ON a.id = t.account_id WHERE t.id = @thread";

    // 孤兒（沒有任何有效副本的郵件）不出現在討論串內容中；只有待定副本的郵件不是孤兒。
    // 被取代的伺服器副本也不出現：草稿只以它的本機草稿郵件出現一次，本機草稿郵件帶草稿的識別碼
    private const string MessagesSql =
        "SELECT m.id, m.addresses, m.received_at, m.is_unread, m.is_draft, m.download_state,"
        + " m.header_message_id, m.in_reply_to, m.snippet, d.id, m.list_unsubscribe, m.list_unsubscribe_post FROM message m"
        + " LEFT JOIN draft d ON d.message_id = m.id AND d.state = 'editing'"
        + " WHERE m.thread_id = @thread AND m.orphaned_at IS NULL AND m.is_superseded = 0"
        + " ORDER BY m.received_at, m.id";

    private const string AttachmentsSql =
        "SELECT p.message_id, p.file_name, p.size, p.content_type, p.section, p.content_hash"
        + " FROM message_part p JOIN message m ON m.id = p.message_id"
        + " WHERE m.thread_id = @thread AND p.role = 'attachment' ORDER BY p.message_id, p.section";

    // 投影後的副本與標籤所在的集合；兩者共用同一張集合表，待定副本的集合是產生它的搬移的目的地
    private const string CollectionsSql = "SELECT id, role, path, delimiter, kind FROM folder WHERE id IN (SELECT value FROM json_each(@ids))";

    private const string BodyPartsSql =
        "SELECT p.section, p.content_type, p.charset, p.content_hash FROM message_part p"
        + " WHERE p.message_id = @message AND p.role = 'body'"
        + " AND EXISTS (SELECT 1 FROM placement x WHERE x.message_id = p.message_id)"
        + " ORDER BY p.section";

    private const string HtmlType = "text/html";
    private const string PlainType = "text/plain";

    /// <summary>沒有指定解碼器時使用：解碼的規則相同，只是不記錄沒有照宣告解碼的情形。</summary>
    private static readonly BodyTextDecoder UnloggedDecoder = new(NullLogger<BodyTextDecoder>.Instance);

    private readonly IStorageReader _reader;
    private readonly IStorageWriter _writer;
    private readonly MailStore _store;
    private readonly ContentStore _content;
    private readonly ILogger<StorageThreadReader> _logger;
    private readonly BodyTextDecoder _decoder;

    /// <param name="reader">唯讀的資料庫讀取。</param>
    /// <param name="writer">修正遺失內容檔案的參照時使用。</param>
    /// <param name="store">郵件儲存；修正參照的寫入方法。</param>
    /// <param name="content">內容檔案區。</param>
    /// <param name="logger">日誌；只記錄失敗，不記錄郵件內容或雜湊。</param>
    /// <param name="decoder">內文的字元集解碼器；沒有時使用不記錄日誌的解碼器，規則相同。</param>
    public StorageThreadReader(IStorageReader reader, IStorageWriter writer, MailStore store, ContentStore content, ILogger<StorageThreadReader> logger, BodyTextDecoder? decoder = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(logger);
        _reader = reader;
        _writer = writer;
        _store = store;
        _content = content;
        _logger = logger;
        _decoder = decoder ?? UnloggedDecoder;
    }

    /// <summary>
    /// 取得討論串的郵件清單。討論串不存在，或已經沒有任何存在的郵件（全部成為孤兒，不屬於任何清單）時為 <see langword="null"/>。
    /// </summary>
    public async ValueTask<ThreadContent?> GetThreadAsync(ThreadId thread, CancellationToken cancellationToken) =>
        await _reader.ReadAsync((connection, transaction) => ReadThread(connection, transaction, thread), cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// 取得一封郵件可顯示的內文：有已下載的 HTML 內文部分時用它，否則用已下載的純文字內文部分。
    /// 郵件不存在（含孤兒）、內文尚未下載，或內容檔案不存在時為 <see langword="null"/>。
    /// </summary>
    public async ValueTask<MessageBody?> GetBodyAsync(MessageId message, CancellationToken cancellationToken)
    {
        List<BodyPart> parts = await _reader.ReadAsync((connection, transaction) => ReadBodyParts(connection, transaction, message), cancellationToken).ConfigureAwait(false);
        BodyPart? chosen = parts.FirstOrDefault(part => part.Hash is not null && IsType(part, HtmlType))
            ?? parts.FirstOrDefault(part => part.Hash is not null && IsType(part, PlainType));
        if (chosen is null || !ContentHash.TryParse(chosen.Hash, out ContentHash hash))
        {
            return null;
        }

        if (!_content.TryOpenRead(hash, out Stream? stream))
        {
            _ = RemoveMissingReferenceAsync(hash.Value);
            return null;
        }

        byte[] bytes;
        await using (stream.ConfigureAwait(false))
        {
            // 內容檔案保存解除傳輸編碼後的原始位元組，字元集的判斷需要整段內容
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            bytes = buffer.ToArray();
        }

        string text = _decoder.Decode(bytes, chosen.Charset, message, chosen.Section).Text;
        return new MessageBody(message, text, IsType(chosen, HtmlType) ? MessageBodyFormat.Html : MessageBodyFormat.PlainText);
    }

    private static bool IsType(BodyPart part, string type) => string.Equals(part.ContentType.Trim(), type, StringComparison.OrdinalIgnoreCase);

    private static ThreadContent? ReadThread(SqliteConnection connection, SqliteTransaction transaction, ThreadId thread)
    {
        long account;
        string subject;
        bool localArchive;
        using (SqliteCommand command = Command(connection, transaction, ThreadSql, "@thread", thread.Value))
        using (SqliteDataReader reader = command.ExecuteReader())
        {
            if (!reader.Read())
            {
                return null;
            }

            account = reader.GetInt64(0);
            subject = reader.GetString(1);
            localArchive = reader.GetInt64(2) != 0;
        }

        var attachments = new Dictionary<long, List<AttachmentInfo>>();
        using (SqliteCommand command = Command(connection, transaction, AttachmentsSql, "@thread", thread.Value))
        using (SqliteDataReader reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                long message = reader.GetInt64(0);
                if (!attachments.TryGetValue(message, out List<AttachmentInfo>? list))
                {
                    list = [];
                    attachments[message] = list;
                }

                string contentType = reader.GetString(3);
                list.Add(new AttachmentInfo(reader.StringOrNull(1) ?? string.Empty, reader.Int64OrNull(2) ?? 0, contentType)
                {
                    Section = reader.GetString(4),
                    IsDownloaded = reader.StringOrNull(5) is not null,
                    IsMessage = IsMessageType(contentType),
                });
            }
        }

        Dictionary<long, MessageLocations> locations = ReadLocations(connection, transaction, thread);

        var messages = new List<ThreadMessage>();
        var labels = new SortedDictionary<long, ThreadLabel>();
        using (SqliteCommand command = Command(connection, transaction, MessagesSql, "@thread", thread.Value))
        using (SqliteDataReader reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                long id = reader.GetInt64(0);
                MessageAddresses addresses = MailJson.All(reader.GetString(1));
                MessageLocations placed = locations.GetValueOrDefault(id) ?? MessageLocations.None;
                foreach (ThreadLabel label in placed.Labels)
                {
                    labels.TryAdd(label.Id.Value, label);
                }

                messages.Add(new ThreadMessage(
                    new MessageId(id),
                    addresses.From.Count > 0 ? addresses.From[0] : new EmailAddress(null, string.Empty),
                    addresses.To,
                    addresses.Cc,
                    DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)),
                    IsUnread: reader.Boolean(3),
                    IsDraft: reader.Boolean(4),
                    attachments.TryGetValue(id, out List<AttachmentInfo>? list) ? list : [],
                    reader.GetInt64(5) > 0 ? BodyAvailability.Available : BodyAvailability.HeadersOnly)
                {
                    MessageIdHeader = Bracketed(reader.StringOrNull(6)),
                    InReplyTo = Bracketed(reader.StringOrNull(7)),
                    Snippet = reader.StringOrNull(8) ?? string.Empty,
                    ReplyTo = addresses.ReplyTo,
                    Bcc = addresses.Bcc,
                    HasJunkPlacement = placed.HasJunk,
                    OnlyInJunkOrTrash = placed.OnlyDiscarded,
                    Locations = placed.Names,
                    Collections = placed.Collections,
                    Draft = reader.Int64OrNull(9) is { } draft ? new DraftId(draft) : null,
                    ListUnsubscribe = reader.StringOrNull(10),
                    ListUnsubscribePost = reader.StringOrNull(11),
                });
            }
        }

        return messages.Count == 0
            ? null
            : new ThreadContent(thread, new AccountId(account), subject, messages) { IsLocalArchive = localArchive, Labels = [.. labels.Values] };
    }

    /// <summary>資料庫保存去掉角括號的識別；讀取契約的標頭值含角括號。</summary>
    private static string? Bracketed(string? headerMessageId) =>
        headerMessageId is null or "" ? headerMessageId
        : headerMessageId.StartsWith('<') ? headerMessageId
        : "<" + headerMessageId + ">";

    private static bool IsMessageType(string contentType) =>
        contentType.Split(';', 2)[0].Trim() is { } type
        && (string.Equals(type, "message/rfc822", StringComparison.OrdinalIgnoreCase)
            || string.Equals(type, "message/global", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 每封郵件依投影所在的集合：識別碼與顯示名稱（都去重、副本在前、標籤依識別碼）以及它是否在垃圾郵件或垃圾桶中；
    /// 另有討論串標頭用的標籤：郵件有副本在所有郵件中時它帶有的標籤（與成員關係的規則相同，垃圾桶中的郵件的標籤不算）。
    /// </summary>
    private static Dictionary<long, MessageLocations> ReadLocations(SqliteConnection connection, SqliteTransaction transaction, ThreadId thread)
    {
        Dictionary<long, ProjectedMessage> projected = OperationProjectionReader.ForThreads(
            connection,
            transaction,
            ("@ids", "[" + thread.Value.ToString(CultureInfo.InvariantCulture) + "]"));
        if (projected.Count == 0)
        {
            return [];
        }

        var collections = new Dictionary<long, (string Role, string Name, bool IsLabel)>();
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = CollectionsSql;
            command.Parameters.AddWithValue(
                "@ids",
                "[" + string.Join(
                    ',',
                    projected.Values
                        .SelectMany(m => m.Copies.Select(c => c.Folder).Concat(m.Labels))
                        .Distinct()
                        .Select(id => id.ToString(CultureInfo.InvariantCulture))) + "]");
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                collections[reader.GetInt64(0)] = (
                    reader.GetString(1),
                    MailboxDirectoryReader.NameOf(reader.GetString(2), reader.StringOrNull(3)),
                    reader.GetString(4) == MailSql.LabelKind);
            }
        }

        var locations = new Dictionary<long, MessageLocations>();
        foreach ((long message, ProjectedMessage state) in projected)
        {
            if (state.Copies.Count == 0)
            {
                continue;
            }

            bool hasJunk = false;
            bool elsewhere = false;
            var names = new List<string>();
            var ids = new List<FolderId>();
            var labels = new List<ThreadLabel>();
            bool inAllMail = state.Copies.Any(copy => copy.Role == MailSql.AllRole);
            foreach (long collection in state.Copies.Select(c => c.Folder).Concat(state.Labels.Order()))
            {
                if (!collections.TryGetValue(collection, out (string Role, string Name, bool IsLabel) found))
                {
                    continue;
                }

                if (inAllMail && found.IsLabel && state.Labels.Contains(collection))
                {
                    FolderRole role = MailboxDirectoryReader.Role(found.Role);
                    labels.Add(new ThreadLabel(new FolderId(collection), LocationStrings.For(role, found.Name), role));
                }

                if (!ids.Contains(new FolderId(collection)))
                {
                    ids.Add(new FolderId(collection));
                }

                hasJunk |= found.Role == MailSql.JunkRole;
                elsewhere |= found.Role is not (MailSql.JunkRole or MailSql.TrashRole);
                string name = LocationStrings.For(MailboxDirectoryReader.Role(found.Role), found.Name);
                if (!names.Contains(name, StringComparer.Ordinal))
                {
                    names.Add(name);
                }
            }

            locations[message] = new MessageLocations(hasJunk, !elsewhere, names, ids, labels);
        }

        return locations;
    }

    /// <summary>一封郵件所在的集合，與它計入討論串標頭的標籤。</summary>
    private sealed record MessageLocations(
        bool HasJunk,
        bool OnlyDiscarded,
        IReadOnlyList<string> Names,
        IReadOnlyList<FolderId> Collections,
        IReadOnlyList<ThreadLabel> Labels)
    {
        public static readonly MessageLocations None = new(false, false, [], [], []);
    }

    private static List<BodyPart> ReadBodyParts(SqliteConnection connection, SqliteTransaction transaction, MessageId message)
    {
        var parts = new List<BodyPart>();
        using SqliteCommand command = Command(connection, transaction, BodyPartsSql, "@message", message.Value);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            parts.Add(new BodyPart(reader.GetString(0), reader.GetString(1), reader.StringOrNull(2), reader.StringOrNull(3)));
        }

        return parts;
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction transaction, string sql, string name, long value)
    {
        SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // 只有這個類別中的常數 SQL，值一律以參數傳遞
        command.CommandText = sql;
#pragma warning restore CA2100
        command.Parameters.AddWithValue(name, value);
        return command;
    }

#pragma warning disable CA1031 // 沒有人等待這個修正；任何失敗都只記錄，下次讀到同一個參照時會再試
    private async Task RemoveMissingReferenceAsync(string hash)
    {
        try
        {
            await _writer.ExecuteAsync(WritePriority.Background, ChangeOrigin.Maintenance, transaction => _store.RemoveContentReferences(transaction, hash)).ConfigureAwait(false);
            MissingContentReferenceRemoved(_logger);
        }
        catch (Exception exception)
        {
            RemovingMissingReferenceFailed(_logger, exception);
        }
    }
#pragma warning restore CA1031

    private sealed record BodyPart(string Section, string ContentType, string? Charset, string? Hash);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A content file referenced by the mail database was missing; the reference was removed and the content counts as not downloaded")]
    private static partial void MissingContentReferenceRemoved(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Removing the reference to a missing content file failed; it is retried the next time the content is read")]
    private static partial void RemovingMissingReferenceFailed(ILogger logger, Exception exception);
}
