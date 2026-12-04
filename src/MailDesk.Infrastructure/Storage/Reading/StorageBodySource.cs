using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Storage.Reading;

/// <summary>
/// 以郵件資料庫與內容檔案區實作閱讀需要的內文來源：所有內文角色的部分依結構順序各自解碼，
/// 內嵌角色的部分一併列出（不論是否已下載），供內容管線對應 <c>cid:</c> 參照。
/// </summary>
/// <remarks>
/// 資料庫參照的內容檔案不存在時回報 <see cref="BodyReadState.Missing"/>，並以維護請求移除該參照、
/// 重新計算下載完整性；呼叫端重新請求下載一次即可。例外不交給呼叫端（取消除外）。
/// </remarks>
public sealed partial class StorageBodySource : IMessageBodySource
{
    // 孤兒（沒有副本的郵件）與討論串內容的規則相同：不提供內容
    private const string ExistsSql =
        "SELECT 1 FROM message m WHERE m.id = @message AND EXISTS (SELECT 1 FROM placement p WHERE p.message_id = m.id)";

    private const string PartsSql =
        "SELECT p.section, p.content_type, p.charset, p.content_hash, p.role, p.content_id, p.size FROM message_part p"
        + " WHERE p.message_id = @message AND p.role IN ('body', 'inline') ORDER BY p.section";

    private const string HtmlType = "text/html";

    private readonly IStorageReader _reader;
    private readonly IStorageWriter _writer;
    private readonly MailStore _store;
    private readonly ContentStore _content;
    private readonly BodyTextDecoder _decoder;
    private readonly ILogger<StorageBodySource> _logger;

    /// <param name="reader">唯讀的資料庫讀取。</param>
    /// <param name="writer">修正遺失內容檔案的參照時使用。</param>
    /// <param name="store">郵件儲存；修正參照的寫入方法。</param>
    /// <param name="content">內容檔案區。</param>
    /// <param name="decoder">內文的字元集解碼器；與摘要、全文索引使用同一個。</param>
    /// <param name="logger">日誌；只記錄失敗，不記錄郵件內容。</param>
    public StorageBodySource(
        IStorageReader reader,
        IStorageWriter writer,
        MailStore store,
        ContentStore content,
        BodyTextDecoder decoder,
        ILogger<StorageBodySource> logger)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(decoder);
        ArgumentNullException.ThrowIfNull(logger);
        _reader = reader;
        _writer = writer;
        _store = store;
        _content = content;
        _decoder = decoder;
        _logger = logger;
    }

    /// <inheritdoc/>
    public async ValueTask<BodyReadResult> ReadBodiesAsync(MessageId message, CancellationToken cancellationToken = default)
    {
        PartSet parts = await _reader.ReadAsync((connection, transaction) => ReadParts(connection, transaction, message), cancellationToken).ConfigureAwait(false);
        if (!parts.Exists)
        {
            return new BodyReadResult(BodyReadState.NotFound, [], []);
        }

        IReadOnlyList<InlinePartInfo> inline =
        [
            .. parts.Inline.Select(part => new InlinePartInfo(
                part.Section,
                part.ContentId,
                MediaType(part.ContentType),
                part.Size,
                part.Hash is not null)),
        ];

        if (parts.Bodies.Any(part => part.Hash is null))
        {
            return new BodyReadResult(BodyReadState.NotDownloaded, [], inline);
        }

        var bodies = new List<BodyText>(parts.Bodies.Count);
        foreach (PartRow part in parts.Bodies)
        {
            if (!ContentHash.TryParse(part.Hash, out ContentHash hash))
            {
                return new BodyReadResult(BodyReadState.NotDownloaded, [], inline);
            }

            if (!_content.TryOpenRead(hash, out Stream? stream))
            {
                _ = RemoveMissingReferenceAsync(hash.Value);
                return new BodyReadResult(BodyReadState.Missing, [], inline);
            }

            byte[] bytes;
            await using (stream.ConfigureAwait(false))
            {
                // 內容檔案保存解除傳輸編碼後的原始位元組，字元集的判斷需要整段內容
                using var buffer = new MemoryStream();
                await stream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
                bytes = buffer.ToArray();
            }

            string text = _decoder.Decode(bytes, part.Charset, message, part.Section).Text;
            BodyTextFormat format = string.Equals(MediaType(part.ContentType), HtmlType, StringComparison.OrdinalIgnoreCase)
                ? BodyTextFormat.Html
                : BodyTextFormat.PlainText;
            bodies.Add(new BodyText(part.Section, format, text));
        }

        return new BodyReadResult(BodyReadState.Available, bodies, inline);
    }

    private static string MediaType(string contentType) => contentType.Split(';', 2)[0].Trim().ToLowerInvariant();

    private static PartSet ReadParts(SqliteConnection connection, SqliteTransaction transaction, MessageId message)
    {
        using (SqliteCommand exists = Command(connection, transaction, ExistsSql, message))
        using (SqliteDataReader reader = exists.ExecuteReader())
        {
            if (!reader.Read())
            {
                return PartSet.Missing;
            }
        }

        var bodies = new List<PartRow>();
        var inline = new List<PartRow>();
        using SqliteCommand command = Command(connection, transaction, PartsSql, message);
        using SqliteDataReader parts = command.ExecuteReader();
        while (parts.Read())
        {
            var row = new PartRow(
                parts.GetString(0),
                parts.GetString(1),
                parts.StringOrNull(2),
                parts.StringOrNull(3),
                parts.StringOrNull(5),
                parts.Int64OrNull(6));
            (parts.GetString(4) == "body" ? bodies : inline).Add(row);
        }

        return new PartSet(true, bodies, inline);
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction transaction, string sql, MessageId message)
    {
        SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // 只有這個類別中的常數 SQL，值一律以參數傳遞
        command.CommandText = sql;
#pragma warning restore CA2100
        command.Parameters.AddWithValue("@message", message.Value);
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

    private sealed record PartRow(string Section, string ContentType, string? Charset, string? Hash, string? ContentId, long? Size);

    private sealed record PartSet(bool Exists, IReadOnlyList<PartRow> Bodies, IReadOnlyList<PartRow> Inline)
    {
        public static readonly PartSet Missing = new(false, [], []);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A content file referenced by the mail database was missing; the reference was removed and the content counts as not downloaded")]
    private static partial void MissingContentReferenceRemoved(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Removing the reference to a missing content file failed; it is retried the next time the content is read")]
    private static partial void RemovingMissingReferenceFailed(ILogger logger, Exception exception);
}
