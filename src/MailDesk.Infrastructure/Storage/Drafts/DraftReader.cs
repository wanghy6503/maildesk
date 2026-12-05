using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Storage.Drafts;

/// <summary>草稿的唯讀查詢，在一個讀取交易中執行，看到的是最後一次提交的修訂。</summary>
public static class DraftReader
{
    private const string StateSql =
        """
        SELECT id AS Id, account_id AS Account, identity_id AS Identity, kind AS Kind, state AS State, header_message_id AS Header,
               message_id AS Message, thread_id AS Thread, source_message_id AS Source, subject AS Subject, addresses AS Addresses,
               format AS Format, document AS Document, body_html AS BodyHtml, body_text AS BodyText, import_html AS ImportHtml,
               revision AS Revision, synced_revision AS SyncedRevision, pristine AS Pristine, conflict_of AS ConflictOf,
               remote_state AS RemoteState, remote_error_category AS ErrorCategory, remote_error_reason AS ErrorReason,
               updated_at AS UpdatedAt
        FROM draft WHERE id = @id
        """;

    private const string AttachmentsSql =
        """
        SELECT id AS Id, file_name AS FileName, content_type AS ContentType, size AS Size, content_hash AS ContentHash,
               content_id AS ContentId, source AS Source, state AS State, error_reason AS ErrorReason,
               source_path AS SourcePath, source_message_id AS SourceMessage, source_section AS SourceSection
        FROM draft_attachment WHERE draft_id = @draft ORDER BY ordinal, id
        """;

    /// <summary>草稿的最新修訂與附件；不存在時為 <see langword="null"/>。</summary>
    public static DraftEditState? ReadState(SqliteConnection connection, SqliteTransaction transaction, DraftId draft)
    {
        ArgumentNullException.ThrowIfNull(connection);
        StateRow? row = connection.QuerySingleOrDefault<StateRow>(StateSql, new { id = draft.Value }, transaction);
        if (row is null)
        {
            return null;
        }

        return new DraftEditState(
            new DraftId(row.Id),
            new AccountId(row.Account),
            DraftSql.Kind(row.Kind),
            DraftSql.State(row.State),
            row.Identity is { } identity ? new IdentityId(identity) : null,
            DraftSql.ReadAddresses(row.Addresses),
            row.Subject,
            DraftSql.Format(row.Format),
            row.Revision,
            row.Pristine != 0,
            DateTimeOffset.FromUnixTimeMilliseconds(row.UpdatedAt),
            Server(row))
        {
            Document = row.Document,
            ImportHtml = row.ImportHtml,
            BodyHtml = row.BodyHtml,
            BodyText = row.BodyText,
            Attachments = ReadAttachments(connection, transaction, draft),
            MessageIdHeader = DraftSql.Bracketed(row.Header),
            Source = row.Source is { } source ? new MessageId(source) : null,
            LocalMessage = row.Message is { } message ? new MessageId(message) : null,
            Thread = row.Thread is { } thread ? new ThreadId(thread) : null,
            ConflictOf = row.ConflictOf is { } conflict ? new DraftId(conflict) : null,
        };
    }

    /// <summary>草稿的附件與內嵌圖片，依加入的順序。</summary>
    public static IReadOnlyList<DraftAttachment> ReadAttachments(SqliteConnection connection, SqliteTransaction transaction, DraftId draft)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return [.. Attachments(connection, transaction, draft).Select(row => row.ToAttachment())];
    }

    /// <summary>同一封目標郵件最後保存的編輯中回覆或全部回覆草稿；沒有時為 <see langword="null"/>。</summary>
    public static DraftId? FindReplyDraft(SqliteConnection connection, SqliteTransaction transaction, MessageId target)
    {
        ArgumentNullException.ThrowIfNull(connection);
        long? id = connection.ExecuteScalar<long?>(
            """
            SELECT id FROM draft
            WHERE source_message_id = @target AND state = 'editing' AND kind IN ('reply', 'reply_all')
            ORDER BY updated_at DESC, id DESC LIMIT 1
            """,
            new { target = target.Value },
            transaction);
        return id is { } value ? new DraftId(value) : null;
    }

    /// <summary>草稿的附件列（內部的處理需要內容的雜湊與來源）。</summary>
    internal static List<AttachmentRow> Attachments(SqliteConnection connection, SqliteTransaction transaction, DraftId draft) =>
        connection.Query<AttachmentRow>(AttachmentsSql, new { draft = draft.Value }, transaction).AsList();

    private static DraftServerStatus Server(StateRow row) => row.RemoteState switch
    {
        "unsupported" => new DraftServerStatus(DraftServerState.LocalOnly),
        "failed" => new DraftServerStatus(DraftServerState.Failed, row.ErrorCategory, row.ErrorReason),
        "synced" when row.SyncedRevision == row.Revision => new DraftServerStatus(DraftServerState.Synced),
        _ => new DraftServerStatus(DraftServerState.Pending),
    };

#pragma warning disable CA1812 // 由 Dapper 以反射建立
    private sealed class StateRow
    {
        public long Id { get; init; }

        public long Account { get; init; }

        public long? Identity { get; init; }

        public string Kind { get; init; } = string.Empty;

        public string State { get; init; } = string.Empty;

        public string Header { get; init; } = string.Empty;

        public long? Message { get; init; }

        public long? Thread { get; init; }

        public long? Source { get; init; }

        public string Subject { get; init; } = string.Empty;

        public string Addresses { get; init; } = "{}";

        public string Format { get; init; } = string.Empty;

        public string? Document { get; init; }

        public string? BodyHtml { get; init; }

        public string? BodyText { get; init; }

        public string? ImportHtml { get; init; }

        public long Revision { get; init; }

        public long SyncedRevision { get; init; }

        public long Pristine { get; init; }

        public long? ConflictOf { get; init; }

        public string RemoteState { get; init; } = string.Empty;

        public string? ErrorCategory { get; init; }

        public string? ErrorReason { get; init; }

        public long UpdatedAt { get; init; }
    }
#pragma warning restore CA1812
}

/// <summary>一個草稿附件列。</summary>
#pragma warning disable CA1812 // 由 Dapper 以反射建立
internal sealed class AttachmentRow
#pragma warning restore CA1812
{
    public long Id { get; init; }

    public string FileName { get; init; } = string.Empty;

    public string ContentType { get; init; } = string.Empty;

    public long Size { get; init; }

    public string? ContentHash { get; init; }

    public string? ContentId { get; init; }

    public string Source { get; init; } = string.Empty;

    public string State { get; init; } = string.Empty;

    public string? ErrorReason { get; init; }

    public string? SourcePath { get; init; }

    public long? SourceMessage { get; init; }

    public string? SourceSection { get; init; }

    public DraftAttachment ToAttachment() => new(Id, FileName, ContentType, Size, DraftSql.AttachmentState(State))
    {
        ContentId = ContentId,
        Source = DraftSql.Source(Source),
        Failure = State == DraftSql.Failed ? DraftSql.Failure(ErrorReason) : null,
        CanRetry = State == DraftSql.Failed && (SourcePath is not null || SourceMessage is not null),
    };
}
