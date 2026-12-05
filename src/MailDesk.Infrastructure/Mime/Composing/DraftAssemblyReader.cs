using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Drafts;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Mime.Composing;

/// <summary>
/// 由保存的草稿建立組裝的輸入：<see cref="DraftReader.ReadState"/> 的狀態，加上它沒有的寄件身分、In-Reply-To、References
/// 與附件內容的雜湊。在呼叫端的交易中執行（寫入交易中傳 <c>t.Connection</c>、<c>t.Transaction</c>），看到的是同一個修訂。
/// </summary>
public static class DraftAssemblyReader
{
    private const string ThreadingSql = "SELECT in_reply_to AS InReplyTo, reference_ids AS ReferenceIds FROM draft WHERE id = @id";

    private const string IdentitySql =
        """
        SELECT address AS Address, display_name AS DisplayName, reply_to AS ReplyTo FROM identity
        WHERE account_id = @account AND (id = @identity OR (@identity IS NULL AND is_account = 1))
        """;

    /// <summary>
    /// 草稿目前的修訂作為組裝的輸入；草稿不存在時為 <see langword="null"/>。
    /// </summary>
    /// <param name="connection">連線。</param>
    /// <param name="transaction">讀取或寫入交易。</param>
    /// <param name="draft">草稿。</param>
    /// <param name="purpose">
    /// 用途。寄送的快照要求草稿有寄件身分、而且所有附件都已就緒（送出前檢查已確保）；
    /// 草稿副本在還沒有身分時以帳號身分為 From，並略過加入中與失敗的附件（它們之後的修訂會再上傳）。
    /// </param>
    /// <param name="date">Date 標頭：凍結或上傳的時間，連同時區位移原樣寫出。</param>
    /// <exception cref="InvalidOperationException">
    /// 寄送的快照：草稿沒有寄件身分、身分不屬於草稿的帳號，或有附件不是就緒。
    /// </exception>
    public static MessageAssembly? Read(SqliteConnection connection, SqliteTransaction transaction, DraftId draft, MessageAssemblyPurpose purpose, DateTimeOffset date)
    {
        ArgumentNullException.ThrowIfNull(connection);
        DraftEditState? state = DraftReader.ReadState(connection, transaction, draft);
        if (state is null)
        {
            return null;
        }

        if (purpose == MessageAssemblyPurpose.Submission && state.Identity is null)
        {
            throw new InvalidOperationException("The draft has no sending identity.");
        }

        IdentityRow identity = connection.QuerySingleOrDefault<IdentityRow>(
            IdentitySql,
            new { account = state.Account.Value, identity = state.Identity?.Value },
            transaction)
            ?? throw new InvalidOperationException("The draft's sending identity does not belong to its account.");
        ThreadingRow threading = connection.QuerySingle<ThreadingRow>(ThreadingSql, new { id = draft.Value }, transaction);

        List<AttachmentRow> rows = DraftReader.Attachments(connection, transaction, draft);
        if (purpose == MessageAssemblyPurpose.Submission && rows.Any(row => row.ContentHash is null))
        {
            throw new InvalidOperationException("The draft has attachments that are not ready.");
        }

        return new MessageAssembly
        {
            Purpose = purpose,
            From = new MessageSender(identity.DisplayName, identity.Address, identity.ReplyTo),
            Recipients = state.Addresses,
            Subject = state.Subject,
            MessageId = state.MessageIdHeader,
            InReplyTo = threading.InReplyTo,
            References = DraftSql.ReadStrings(threading.ReferenceIds),
            Date = date,
            Format = state.Format,
            Html = state.BodyHtml ?? string.Empty,
            Text = state.BodyText ?? string.Empty,
            Attachments =
            [
                .. rows
                    .Where(row => row.ContentHash is not null)
                    .Select(row => new AssemblyAttachment(row.FileName, row.ContentType, AttachmentContent.FromStore(ContentHash.Parse(row.ContentHash!)))
                    {
                        ContentId = row.ContentId,
                    }),
            ],
            DraftRevision = purpose == MessageAssemblyPurpose.DraftCopy ? state.Revision : 0,
        };
    }

#pragma warning disable CA1812 // 由 Dapper 以反射建立
    private sealed class IdentityRow
    {
        public string Address { get; init; } = string.Empty;

        public string DisplayName { get; init; } = string.Empty;

        public string? ReplyTo { get; init; }
    }

    private sealed class ThreadingRow
    {
        public string? InReplyTo { get; init; }

        public string ReferenceIds { get; init; } = "[]";
    }
#pragma warning restore CA1812
}
