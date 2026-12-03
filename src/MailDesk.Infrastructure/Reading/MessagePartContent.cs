using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;

namespace MailDesk.Infrastructure.Reading;

/// <summary>一個已下載的 MIME 部分：解除傳輸編碼後的位元組與它宣告的型別。</summary>
/// <param name="Content">內容；呼叫端負責釋放。</param>
/// <param name="ContentType">部分宣告的型別（小寫、不含參數）。</param>
/// <param name="Length">位元組數。</param>
public sealed record OpenedPart(Stream Content, string ContentType, long Length);

/// <summary>依郵件與部分編號開啟已下載的部分（內嵌圖片、附件的本機內容）。</summary>
public interface IMessagePartContent
{
    /// <summary>
    /// 開啟郵件的一個部分。郵件不存在或已沒有任何副本、部分不存在、部分尚未下載，
    /// 或資料庫參照的內容檔案不存在時為 <see langword="null"/>；後兩者呼叫端應視為尚未下載。
    /// </summary>
    ValueTask<OpenedPart?> OpenAsync(MessageId message, string section, CancellationToken cancellationToken = default);
}

/// <summary>以郵件資料庫與內容檔案區實作。</summary>
public sealed class MessagePartContent : IMessagePartContent
{
    // 孤兒（沒有副本的郵件）的部分不提供，與討論串內容的規則相同
    private const string PartSql =
        "SELECT p.content_type AS ContentType, p.content_hash AS ContentHash FROM message_part p"
        + " WHERE p.message_id = @message AND p.section = @section"
        + " AND EXISTS (SELECT 1 FROM placement x WHERE x.message_id = p.message_id)";

    private readonly IStorageReader _reader;
    private readonly ContentStore _content;

    /// <param name="reader">唯讀的資料庫讀取。</param>
    /// <param name="content">內容檔案區。</param>
    public MessagePartContent(IStorageReader reader, ContentStore content)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(content);
        _reader = reader;
        _content = content;
    }

    public async ValueTask<OpenedPart?> OpenAsync(MessageId message, string section, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(section);
        PartRow? row = await _reader.ReadAsync(
            (connection, transaction) => connection.QuerySingleOrDefault<PartRow>(
                PartSql,
                new { message = message.Value, section },
                transaction),
            cancellationToken).ConfigureAwait(false);
        if (row?.ContentHash is not { } value || !ContentHash.TryParse(value, out ContentHash hash))
        {
            return null;
        }

        if (!_content.TryOpenRead(hash, out Stream? stream))
        {
            return null;
        }

        string contentType = row.ContentType.Split(';', 2)[0].Trim().ToLowerInvariant();
        return new OpenedPart(stream, contentType, stream.Length);
    }

    private sealed class PartRow
    {
        public string ContentType { get; init; } = string.Empty;

        public string? ContentHash { get; init; }
    }
}
