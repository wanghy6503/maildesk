using Dapper;
using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Downloads;

/// <summary>一個 MIME 部分與它的下載狀態。</summary>
internal sealed record PartRow(
    long MessageId,
    string Section,
    string ContentType,
    string? Charset,
    string Role,
    string? FileName,
    long? Size,
    string? TransferEncoding,
    string? ContentHash)
{
    public bool IsDownloaded => ContentHash is not null;

    public ContentPartKind Kind => Role switch
    {
        MailSql.BodyPartRole => ContentPartKind.Body,
        "inline" => ContentPartKind.Inline,
        MailSql.AttachmentPartRole => ContentPartKind.Attachment,
        _ => ContentPartKind.Other,
    };

    /// <summary>從伺服器下載的位元組數的估計：base64 約是解碼後的 4/3，其他與解碼後相同。</summary>
    public long? EncodedSizeEstimate =>
        Size is { } size && string.Equals(TransferEncoding?.Trim(), "base64", StringComparison.OrdinalIgnoreCase) ? size * 4 / 3 : Size;

    public MissingPart ToMissingPart() => new(Section, Kind, ContentType, FileName, Size);
}

/// <summary>郵件的一份副本：在哪個資料夾、哪個世代、哪個 UID。</summary>
internal sealed record CopyRow(long MessageId, long FolderId, string Path, string Role, long UidValidity, long Uid)
{
    /// <summary>選擇副本的順序：收件匣的副本，其次不在垃圾郵件與垃圾桶的副本，最後是垃圾郵件與垃圾桶的副本。</summary>
    public int Preference => Role switch
    {
        "inbox" => 0,
        MailSql.JunkRole or MailSql.TrashRole => 2,
        _ => 1,
    };
}

/// <summary>下載一封郵件需要的資料：所屬帳號、大小、完整原始內容是否已下載、部分與副本。</summary>
internal sealed record MessagePlan(MessageId Message, AccountId Account, long? Size, string? RawContentHash, IReadOnlyList<PartRow> Parts, IReadOnlyList<CopyRow> Copies)
{
    /// <summary>依選擇的順序排列的副本；同一順序中依資料夾與 UID，結果固定。</summary>
    public IReadOnlyList<CopyRow> OrderedCopies =>
        [.. Copies.OrderBy(c => c.Preference).ThenBy(c => c.FolderId).ThenBy(c => c.Uid)];
}

/// <summary>下載使用的唯讀查詢。</summary>
internal static class DownloadQueries
{
    private sealed record MessageRow(long Id, long AccountId, long? Size, string? RawContentHash);

    /// <summary>讀出郵件的下載資料；不存在的郵件不在結果中。</summary>
    public static Dictionary<MessageId, MessagePlan> Plans(SqliteConnection connection, SqliteTransaction transaction, IEnumerable<MessageId> messages)
    {
        string ids = MailSql.JsonArray(messages.Select(m => m.Value).Distinct());
        var parameters = new { Ids = ids };
        List<MessageRow> rows = connection.Query<MessageRow>(
            "SELECT id AS Id, account_id AS AccountId, size AS Size, raw_content_hash AS RawContentHash FROM message WHERE id IN (SELECT value FROM json_each(@Ids))",
            parameters,
            transaction).AsList();
        ILookup<long, PartRow> parts = connection.Query<PartRow>(
            """
            SELECT message_id AS MessageId, section AS Section, content_type AS ContentType, charset AS Charset, role AS Role,
                   file_name AS FileName, size AS Size, transfer_encoding AS TransferEncoding, content_hash AS ContentHash
            FROM message_part WHERE message_id IN (SELECT value FROM json_each(@Ids))
            ORDER BY message_id, section
            """,
            parameters,
            transaction).ToLookup(p => p.MessageId);
        // 本機封存的副本沒有世代與 UID，伺服器上沒有可以下載的地方；它的內容在匯入時就全部寫入
        ILookup<long, CopyRow> copies = connection.Query<CopyRow>(
            """
            SELECT p.message_id AS MessageId, p.folder_id AS FolderId, f.path AS Path, f.role AS Role, p.uid_validity AS UidValidity, p.uid AS Uid
            FROM placement p JOIN folder f ON f.id = p.folder_id
            WHERE p.message_id IN (SELECT value FROM json_each(@Ids)) AND p.uid IS NOT NULL
            """,
            parameters,
            transaction).ToLookup(c => c.MessageId);
        return rows.ToDictionary(
            row => new MessageId(row.Id),
            row => new MessagePlan(new MessageId(row.Id), new AccountId(row.AccountId), row.Size, row.RawContentHash, [.. parts[row.Id]], [.. copies[row.Id]]));
    }

    /// <summary>
    /// 帳號中待預抓的郵件，依收信時間由新到舊最多 <paramref name="limit"/> 封：下載完整性為只有標頭、收信時間不早於
    /// <paramref name="receivedSince"/>（草稿不限時間）、至少有一份副本不在垃圾郵件與垃圾桶，而且還有可以預抓的部分沒有下載
    /// （<paramref name="bodyLimit"/> 位元組以下的內文部分，或 <paramref name="inlineLimit"/> 位元組以下的內嵌部分）。
    /// 沒有可以預抓的部分的郵件不列出，所以只有過大部分的郵件不會一再被選到。
    /// </summary>
    public static List<MessageId> PrefetchCandidates(
        SqliteConnection connection,
        SqliteTransaction transaction,
        AccountId account,
        DateTimeOffset receivedSince,
        IEnumerable<MessageId> excluded,
        long bodyLimit,
        long inlineLimit,
        int limit) =>
        [.. connection.Query<long>(
            """
            SELECT m.id FROM message m
            WHERE m.account_id = @Account AND m.download_state = 0
              AND (m.received_at >= @Since OR m.is_draft = 1)
              AND m.id NOT IN (SELECT value FROM json_each(@Excluded))
              AND EXISTS (SELECT 1 FROM placement p JOIN folder f ON f.id = p.folder_id
                          WHERE p.message_id = m.id AND f.role NOT IN ('junk', 'trash'))
              AND EXISTS (SELECT 1 FROM message_part x
                          WHERE x.message_id = m.id AND x.content_hash IS NULL
                            AND ((x.role = 'body' AND x.size <= @BodyLimit) OR (x.role = 'inline' AND x.size <= @InlineLimit)))
            ORDER BY m.received_at DESC, m.id DESC
            LIMIT @Limit
            """,
            new
            {
                Account = account.Value,
                Since = receivedSince.ToUnixTimeMilliseconds(),
                Excluded = MailSql.JsonArray(excluded.Select(m => m.Value)),
                BodyLimit = bodyLimit,
                InlineLimit = inlineLimit,
                Limit = limit,
            },
            transaction).Select(id => new MessageId(id))];
}
