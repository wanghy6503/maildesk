using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Drafts.Sync;

namespace MailDesk.Infrastructure.Compose.Sync;

/// <summary>伺服器上別人的副本被處理的結果。</summary>
internal enum ServerChangeOutcome
{
    /// <summary>沒有改變（情形在準備內容的期間變了，或已經沒有別人的副本）。</summary>
    Unchanged,

    /// <summary>還有別人的副本的內容沒有準備好。</summary>
    NotReady,

    /// <summary>採用了最新的一份（其餘的成為衝突副本）。</summary>
    Adopted,

    /// <summary>每一份別人的副本都成為一份衝突副本。</summary>
    Conflicted,
}

/// <summary>
/// 在一個寫入交易中處理一份草稿在伺服器上的別人的副本：重新以已確認狀態確認情形，已同步而且沒有開啟的草稿採用最新的一份，
/// 其餘（或草稿未同步、開啟中時全部）成為衝突副本；處理過的別人的副本與被取代的上一份副本交給墓碑刪除。
/// </summary>
/// <remarks>
/// 匯入的內容依採用伺服器上草稿的規則：收件者、主旨取自郵件的標頭，內文是消毒後的匯入 HTML（撰寫檢視開啟時轉成文件模型），
/// 附件複製成草稿的附件，身分依寄件者比對（沒有符合時為帳號身分）。衝突副本是新信、屬於那封郵件的討論串、有新的 Message-ID、
/// 衝突來源指向原本的草稿、不是未修改而且尚未同步；原本的草稿的內容與修訂不受影響。
/// </remarks>
internal static class ServerDraftImport
{
    /// <summary>處理草稿 <paramref name="draft"/> 的別人的副本；內容由 <paramref name="prepared"/> 提供。</summary>
    /// <param name="transaction">寫入交易。</param>
    /// <param name="store">草稿同步的寫入。</param>
    /// <param name="drafts">草稿儲存。</param>
    /// <param name="mailbox">帳號的草稿資料夾。</param>
    /// <param name="draft">編輯中的草稿。</param>
    /// <param name="prepared">別人的副本已經準備好的內容；沒有時為 <see langword="null"/>。</param>
    /// <param name="random">衝突副本 Message-ID 的亂數來源。</param>
    /// <param name="handled">處理過的別人的副本（郵件），供呼叫端釋放準備好的內容。</param>
    public static ServerChangeOutcome Resolve(
        IWriteTransaction transaction,
        DraftSyncStore store,
        DraftStore drafts,
        DraftsMailbox mailbox,
        DraftId draft,
        Func<MessageId, PreparedCopy?> prepared,
        RandomFill random,
        List<MessageId> handled)
    {
        DraftSyncRow? row = DraftSyncStore.ReadRow(transaction.Connection, transaction.Transaction, draft);
        if (row is not { IsEditing: true } || row.RemoteState is not (DraftSyncSql.Local or DraftSyncSql.Synced or DraftSyncSql.Failed))
        {
            return ServerChangeOutcome.Unchanged;
        }

        List<ServerDraftCopy> others = Others(transaction, mailbox, row);
        if (others.Count == 0)
        {
            return ServerChangeOutcome.Unchanged;
        }

        Dictionary<MessageId, PreparedCopy> contents = [];
        foreach (ServerDraftCopy copy in others)
        {
            if (prepared(copy.Message) is not { } content)
            {
                return ServerChangeOutcome.NotReady;
            }

            contents[copy.Message] = content;
        }

        bool synced = row.Revision == row.SyncedRevision && row.RemoteState == DraftSyncSql.Synced && row.Record is not null;
        ServerChangeAction action = DraftSyncRules.Decide(synced, row.IsOpen, others.Count, RecordedCopyState.Present);
        List<ServerDraftCopy> conflicts = others;
        if (action == ServerChangeAction.Adopt)
        {
            ServerDraftCopy newest = others.MaxBy(copy => (copy.ReceivedAt, copy.Message.Value))!;
            conflicts = [.. others.Where(copy => copy != newest)];
            if (Content(transaction, row.Account, newest, contents[newest.Message]) is not { } content)
            {
                return ServerChangeOutcome.Unchanged;
            }

            // 之前記錄的副本若仍存在就刪除：記錄改指向採用的那一份之前，先交給墓碑
            if (row.Record is { Folder: { } folder } previous && !newest.IsRecordedBy(previous))
            {
                store.TombstoneCopy(transaction, row.Account, row.Header, new DraftRemoteCopy(folder, previous.UidValidity, previous.Uid, previous.GmailMessageId));
            }

            drafts.AdoptServerVersion(transaction, row.Id, content, newest.ToRemoteCopy());
            handled.Add(newest.Message);
        }

        foreach (ServerDraftCopy copy in conflicts)
        {
            if (!CreateConflictCopy(transaction, drafts, row, copy, contents[copy.Message], random))
            {
                continue;
            }

            // 別人的副本的內容已保存在衝突副本中，伺服器上的那一份交給墓碑刪除
            store.TombstoneCopy(transaction, row.Account, row.Header, copy.ToRemoteCopy());
            handled.Add(copy.Message);
        }

        // 衝突時原本的草稿開著或有未同步的修改；它記錄的副本若也不見了（其他用戶端存新版本時刪了它），
        // 依「沒有開啟而且已同步」以外的規則清除記錄、之後重新上傳。在同一個交易中做：否則草稿在下一次判斷之前被關閉，
        // 會被當成「其他用戶端刪除了它」而刪除
        if (action == ServerChangeAction.Conflict && row.Record is { } record
            && DraftSyncStore.ReadRecordedState(transaction.Connection, transaction.Transaction, row.Account, mailbox, record) is RecordedCopyState.Gone or RecordedCopyState.Invalid)
        {
            DraftSyncStore.ClearRecord(transaction, row.Id, record);
        }

        return action == ServerChangeAction.Adopt ? ServerChangeOutcome.Adopted : ServerChangeOutcome.Conflicted;
    }

    /// <summary>
    /// 草稿的別人的副本：草稿資料夾中 Message-ID 相同、而沒有被同一帳號任何一列（草稿或墓碑）記錄的草稿副本。
    /// </summary>
    public static List<ServerDraftCopy> Others(IWriteTransaction transaction, DraftsMailbox mailbox, DraftSyncRow draft)
    {
        IReadOnlyList<DraftSyncRow> sameMessage = [.. DraftSyncStore.ReadRows(transaction.Connection, transaction.Transaction, draft.Account).Where(r => r.Header == draft.Header)];
        return
        [
            .. DraftSyncStore.ReadServerCopies(transaction.Connection, transaction.Transaction, draft.Account, mailbox, draft.Header)
                .Where(copy => !sameMessage.Any(r => copy.IsRecordedBy(r.Record))),
        ];
    }

    /// <summary>以別人的副本建立一份衝突副本；那封郵件已不在（例如被清除）時不建立。</summary>
    private static bool CreateConflictCopy(IWriteTransaction transaction, DraftStore drafts, DraftSyncRow original, ServerDraftCopy copy, PreparedCopy content, RandomFill random)
    {
        if (ComposeQueries.Source(transaction.Connection, transaction.Transaction, copy.Message) is not { } source)
        {
            return false;
        }

        SendingIdentity? identity = IdentitySelection.ForResend(source.Message, ComposeQueries.Identities(transaction.Connection, transaction.Transaction));
        string address = identity?.Address ?? ComposeQueries.AccountAddress(transaction.Connection, transaction.Transaction, original.Account) ?? string.Empty;
        drafts.Create(transaction, new NewDraft(original.Account, DraftKind.New, DraftMessageId.Create(address, random), content.Format)
        {
            Identity = identity?.Id,
            Addresses = new DraftAddresses(source.Message.To, source.Message.Cc, source.Bcc),
            Subject = source.Message.Subject,
            ImportHtml = content.ImportHtml,
            BodyHtml = content.ImportHtml,
            BodyText = content.Text,
            InReplyTo = source.InReplyTo,
            References = source.Message.References,
            Thread = source.Message.Thread,
            Attachments = Attachments(copy.Message, content),
            ConflictOf = original.Id,
            IsPristine = false,
        });
        return true;
    }

    /// <summary>採用別人的副本時草稿的新內容；那封郵件已不在時為 <see langword="null"/>。</summary>
    private static ImportedDraftContent? Content(IWriteTransaction transaction, AccountId account, ServerDraftCopy copy, PreparedCopy content)
    {
        if (ComposeQueries.Source(transaction.Connection, transaction.Transaction, copy.Message) is not { } source || source.Message.Account != account)
        {
            return null;
        }

        SendingIdentity? identity = IdentitySelection.ForResend(source.Message, ComposeQueries.Identities(transaction.Connection, transaction.Transaction));
        return new ImportedDraftContent(
            identity?.Id,
            new DraftAddresses(source.Message.To, source.Message.Cc, source.Bcc),
            source.Message.Subject,
            content.Format,
            content.ImportHtml,
            content.ImportHtml,
            content.Text)
        {
            Attachments = Attachments(copy.Message, content),
        };
    }

    /// <summary>準備好的附件成為草稿的附件：內容已在內容檔案區，所以直接是就緒；來源記為那封郵件，失敗時可以重試。</summary>
    private static IReadOnlyList<NewDraftAttachment> Attachments(MessageId message, PreparedCopy content) =>
    [
        .. content.Attachments.Select(attachment => new NewDraftAttachment(attachment.FileName, attachment.ContentType, DraftAttachmentSource.Message)
        {
            Size = attachment.Size,
            ContentHash = attachment.ContentHash,
            ContentId = attachment.ContentId,
            SourceMessage = message,
            SourceSection = attachment.Section,
        }),
    ];
}
