using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Compose;

/// <summary>建立草稿時讀取的資料：身分、帳號、來源郵件與簽名。都在一個讀取交易中執行。</summary>
internal static class ComposeQueries
{
    /// <summary>啟用中帳號的所有身分，依帳號與身分的排序。</summary>
    public static List<SendingIdentity> Identities(SqliteConnection connection, SqliteTransaction transaction) =>
        [.. connection.Query<IdentityRow>(
                """
                SELECT i.id AS Id, i.account_id AS Account, i.address AS Address, i.display_name AS DisplayName, i.reply_to AS ReplyTo,
                       i.signature_id AS Signature, i.is_account AS IsAccount, i.sort_order AS SortOrder, i.version AS Version
                FROM identity i JOIN account a ON a.id = i.account_id
                WHERE a.enabled = 1
                ORDER BY a.sort_order, a.id, i.sort_order, i.id
                """,
                transaction: transaction)
            .Select(row => new SendingIdentity(
                new IdentityId(row.Id),
                new AccountId(row.Account),
                row.Address,
                row.DisplayName,
                row.ReplyTo,
                row.Signature is { } signature ? new SignatureId(signature) : null,
                row.IsAccount != 0,
                (int)row.SortOrder,
                row.Version))];

    /// <summary>排序第一的帳號（啟用中的優先）與它的位址；沒有任何帳號時為 <see langword="null"/>。</summary>
    public static (AccountId Account, string Address)? FirstAccount(SqliteConnection connection, SqliteTransaction transaction)
    {
        List<(long Id, string Address)> rows = connection.Query<(long, string)>(
            "SELECT id, address FROM account WHERE kind = 'server' ORDER BY enabled DESC, sort_order, id LIMIT 1",
            transaction: transaction).AsList();
        return rows.Count > 0 ? (new AccountId(rows[0].Id), rows[0].Address) : null;
    }

    /// <summary>帳號的位址；帳號不存在時為 <see langword="null"/>。</summary>
    public static string? AccountAddress(SqliteConnection connection, SqliteTransaction transaction, AccountId account) =>
        connection.QuerySingleOrDefault<string?>("SELECT address FROM account WHERE id = @id", new { id = account.Value }, transaction);

    /// <summary>簽名的內容；不存在時為 <see langword="null"/>。</summary>
    public static SignatureContent? Signature(SqliteConnection connection, SqliteTransaction transaction, SignatureId signature)
    {
        List<(long Id, string Html, string Text)> rows = connection.Query<(long, string, string)>(
            "SELECT id, html, text FROM signature WHERE id = @id",
            new { id = signature.Value },
            transaction).AsList();
        return rows.Count > 0 ? new SignatureContent(new SignatureId(rows[0].Id), rows[0].Html, rows[0].Text) : null;
    }

    /// <summary>
    /// 回覆、轉寄、再次寄送與採用的來源郵件：標頭、所屬的討論串與帳號、附件與內嵌資源。郵件不存在、已經沒有任何副本（孤兒）、
    /// 它是本機草稿郵件，或它在本機封存中（本機封存沒有寄件身分，草稿不能屬於它）時為 <see langword="null"/>。Date 標頭缺少時以收信時間代替。
    /// </summary>
    public static LoadedSource? Source(SqliteConnection connection, SqliteTransaction transaction, MessageId message)
    {
        SourceRow? row = connection.QuerySingleOrDefault<SourceRow>(
            """
            SELECT account_id AS Account, thread_id AS Thread, identity_key AS IdentityKey, header_message_id AS Header,
                   in_reply_to AS InReplyTo, reference_ids AS ReferenceIds, addresses AS Addresses, subject AS Subject,
                   sent_at AS SentAt, received_at AS ReceivedAt, is_draft AS IsDraft
            FROM message WHERE id = @id AND orphaned_at IS NULL
              AND account_id NOT IN (SELECT id FROM account WHERE kind = 'local_archive')
            """,
            new { id = message.Value },
            transaction);
        if (row is null || row.IdentityKey.StartsWith(MailStore.LocalDraftKeyPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        List<PartRow> parts = connection.Query<PartRow>(
            """
            SELECT section AS Section, role AS Role, file_name AS FileName, content_type AS ContentType, size AS Size, content_id AS ContentId
            FROM message_part WHERE message_id = @id AND role IN ('attachment', 'inline') ORDER BY section
            """,
            new { id = message.Value },
            transaction).AsList();
        MessageAddresses addresses = MailJson.All(row.Addresses);
        var source = new SourceMessage(
            message,
            new ThreadId(row.Thread),
            new AccountId(row.Account),
            row.Header is { Length: > 0 } header ? DraftSql.Bracketed(header) : null,
            [.. DraftSql.ReadStrings(row.ReferenceIds).Where(r => r.Length > 0).Select(DraftSql.Bracketed)],
            addresses.From.Count > 0 ? addresses.From[0] : null,
            addresses.To,
            addresses.Cc,
            addresses.ReplyTo,
            row.Subject,
            DateTimeOffset.FromUnixTimeMilliseconds(row.SentAt ?? row.ReceivedAt))
        {
            Attachments = [.. parts.Where(p => p.Role == "attachment").Select(p => p.ToSourcePart())],
            InlineParts = [.. parts.Where(p => p.Role == "inline").Select(p => p.ToSourcePart())],
        };
        return new LoadedSource(source, row.Header, row.InReplyTo, row.IsDraft != 0, addresses.Bcc);
    }

#pragma warning disable CA1812 // 由 Dapper 以反射建立
    private sealed class IdentityRow
    {
        public long Id { get; init; }

        public long Account { get; init; }

        public string Address { get; init; } = string.Empty;

        public string DisplayName { get; init; } = string.Empty;

        public string? ReplyTo { get; init; }

        public long? Signature { get; init; }

        public long IsAccount { get; init; }

        public long SortOrder { get; init; }

        public long Version { get; init; }
    }

    private sealed class SourceRow
    {
        public long Account { get; init; }

        public long Thread { get; init; }

        public string IdentityKey { get; init; } = string.Empty;

        public string? Header { get; init; }

        public string? InReplyTo { get; init; }

        public string ReferenceIds { get; init; } = "[]";

        public string Addresses { get; init; } = "{}";

        public string Subject { get; init; } = string.Empty;

        public long? SentAt { get; init; }

        public long ReceivedAt { get; init; }

        public long IsDraft { get; init; }
    }

    private sealed class PartRow
    {
        public string Section { get; init; } = string.Empty;

        public string Role { get; init; } = string.Empty;

        public string? FileName { get; init; }

        public string ContentType { get; init; } = string.Empty;

        public long? Size { get; init; }

        public string? ContentId { get; init; }

        public SourcePart ToSourcePart() => new(Section, FileName ?? string.Empty, ContentType, Size, ContentId);
    }
#pragma warning restore CA1812
}

/// <summary>讀出的來源郵件，加上推導以外還需要的資料。</summary>
/// <param name="Message">推導使用的來源郵件。</param>
/// <param name="Header">Message-ID（正規化）；沒有時為 <see langword="null"/>。</param>
/// <param name="InReplyTo">In-Reply-To（正規化）；沒有時為 <see langword="null"/>。</param>
/// <param name="IsDraft">郵件依旗標是草稿。</param>
/// <param name="Bcc">密件副本（採用伺服器上的草稿時沿用）。</param>
internal sealed record LoadedSource(SourceMessage Message, string? Header, string? InReplyTo, bool IsDraft, IReadOnlyList<EmailAddress> Bcc);
