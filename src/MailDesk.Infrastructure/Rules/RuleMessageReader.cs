using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Rules;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Rules;

/// <summary>一封要比對規則的郵件。</summary>
/// <param name="Message">郵件。</param>
/// <param name="Thread">所屬的討論串；規則的動作作用在它上面。</param>
/// <param name="Content">比對用的欄位；不需要內文時 <see cref="RuleMessage.Body"/> 是 <see langword="null"/>。</param>
/// <param name="ArrivedAt">記為待評估的時間（Unix 毫秒）；不是待評估的郵件為 <see langword="null"/>。</param>
internal sealed record RuleCandidate(MessageId Message, ThreadId Thread, RuleMessage Content, long? ArrivedAt)
{
    /// <summary>讀取時要內文，而郵件還有內文部分沒有下載。</summary>
    public bool BodyMissing { get; init; }
}

/// <summary>
/// 讀出規則比對需要的郵件欄位：主旨、位址、附件與內文的純文字。內文以閱讀、摘要與全文索引相同的規則解碼與轉換
/// （HTML 去掉標記、指令碼、樣式與文件標題），是內文部分依序以一個空白連接的文字。
/// </summary>
/// <remarks>
/// 郵件有任何內文部分沒有下載時內文是 <see langword="null"/>（還沒下載）；沒有內文部分的郵件內文是空字串。
/// 資料庫記錄已下載而內容檔案已不存在（例如被外部刪除）的部分略過，不視為沒有下載，所以「已下載」只依資料庫判斷，
/// 規則的執行不會因為讀不到檔案而一直等待內文。
/// </remarks>
internal sealed class RuleMessageReader(ContentStore content, BodyTextDecoder decoder)
{
    /// <summary>讀出郵件；不存在的郵件不在結果中。結果依 <paramref name="messages"/> 的順序。</summary>
    /// <param name="connection">連線。</param>
    /// <param name="transaction">交易（唯讀或寫入）。</param>
    /// <param name="messages">郵件與它記為待評估的時間（不是待評估的郵件為 <see langword="null"/>）。</param>
    /// <param name="withBody">讀出內文；規則沒有用到內文時不讀，內文是 <see langword="null"/>。</param>
    public List<RuleCandidate> Read(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IReadOnlyList<(long Message, long? ArrivedAt)> messages,
        bool withBody)
    {
        if (messages.Count == 0)
        {
            return [];
        }

        var parameters = new { Ids = MailSql.JsonArray(messages.Select(m => m.Message).Distinct()) };
        Dictionary<long, MessageRow> rows = connection.Query<MessageRow>(
                "SELECT id AS Id, thread_id AS Thread, subject AS Subject, addresses AS Addresses FROM message WHERE id IN (SELECT value FROM json_each(@Ids))",
                parameters,
                transaction)
            .ToDictionary(row => row.Id);
        ILookup<long, string?> attachments = connection.Query<AttachmentRow>(
                "SELECT message_id AS Message, file_name AS FileName FROM message_part WHERE role = 'attachment' AND message_id IN (SELECT value FROM json_each(@Ids)) ORDER BY message_id, section",
                parameters,
                transaction)
            .ToLookup(row => row.Message, row => row.FileName);
        ILookup<long, PartRow> bodies = withBody
            ? connection.Query<PartRow>(
                    """
                    SELECT message_id AS Message, section AS Section, content_type AS ContentType, charset AS Charset, content_hash AS ContentHash
                    FROM message_part WHERE role = 'body' AND message_id IN (SELECT value FROM json_each(@Ids))
                    ORDER BY message_id, section
                    """,
                    parameters,
                    transaction)
                .ToLookup(row => row.Message)
            : Enumerable.Empty<PartRow>().ToLookup(row => row.Message);

        var result = new List<RuleCandidate>(rows.Count);
        foreach ((long id, long? arrivedAt) in messages)
        {
            if (!rows.TryGetValue(id, out MessageRow? row))
            {
                continue;
            }

            MessageAddresses addresses = MailJson.All(row.Addresses);
            string? body = withBody ? Body(id, [.. bodies[id]]) : null;
            List<string?> files = [.. attachments[id]];
            result.Add(new RuleCandidate(
                new MessageId(id),
                new ThreadId(row.Thread),
                new RuleMessage
                {
                    Subject = row.Subject,
                    From = addresses.From,
                    To = addresses.To,
                    Cc = addresses.Cc,
                    Bcc = addresses.Bcc,
                    ReplyTo = addresses.ReplyTo,
                    Body = body,
                    AttachmentNames = [.. files.OfType<string>()],
                    HasAttachments = files.Count > 0,
                },
                arrivedAt)
            {
                BodyMissing = withBody && body is null,
            });
        }

        return result;
    }

    private string? Body(long message, List<PartRow> parts)
    {
        if (parts.Exists(part => part.ContentHash is null))
        {
            return null;
        }

        var texts = new List<string>(parts.Count);
        foreach (PartRow part in parts)
        {
            if (!content.TryOpenRead(ContentHash.Parse(part.ContentHash!), out Stream? stream))
            {
                continue;
            }

            byte[] bytes;
            using (stream)
            {
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                bytes = buffer.ToArray();
            }

            string text = SearchDocument.BodyText(
                new SearchBodyPart(part.ContentType, part.Charset, bytes) { Message = new MessageId(message), Section = part.Section },
                decoder);
            if (text.Length > 0)
            {
                texts.Add(text);
            }
        }

        return string.Join(' ', texts);
    }

    private sealed record MessageRow(long Id, long Thread, string Subject, string Addresses);

    private sealed record AttachmentRow(long Message, string? FileName);

    private sealed record PartRow(long Message, string Section, string ContentType, string? Charset, string? ContentHash);
}
