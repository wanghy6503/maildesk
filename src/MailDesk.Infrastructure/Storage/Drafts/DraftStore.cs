using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Storage.Drafts;

/// <summary>
/// 草稿的寫入模型：建立、整份保存、附件列、開啟與關閉、捨棄與復原、墓碑、當機復原，以及寄送在同一個交易中對草稿做的事。
/// 每個方法都在呼叫端提供的寫入交易中同步執行，不等待網路或檔案；附件內容的取得在交易之外。
/// </summary>
/// <remarks>
/// <para>
/// 編輯中的草稿恰好有一封本機草稿郵件（識別鍵 <c>d:</c> 加草稿識別碼），已捨棄與已提交的草稿沒有；
/// 這裡在同一個交易中建立、更新與刪除它。它的本機副本、旗標與成員關係由郵件儲存在提交前重算。
/// </para>
/// <para>
/// 草稿建立、刪除、改變狀態或 Message-ID 時，同一帳號中 Message-ID 相同的郵件在同一個交易中重算，
/// 所以伺服器上的同一份草稿是否被取代永遠與草稿一致。
/// </para>
/// <para>
/// 改變的草稿記錄在 <see cref="DraftChangeLog"/>；呼叫端在提交之後以 <see cref="DraftChangeFeed"/> 通知監看者。
/// </para>
/// </remarks>
public sealed class DraftStore : IDraftSubmissionParticipant
{
    /// <summary>捨棄之後可以復原的時間；之後沒有伺服器副本的已捨棄草稿被刪除。</summary>
    public static readonly TimeSpan UndoWindow = TimeSpan.FromSeconds(10);

    /// <summary>一份草稿所有附件與內嵌圖片合計的上限（位元組）。</summary>
    public const long MaxAttachmentBytes = 25_000_000;

    private const string DraftColumns =
        """
        SELECT id, account_id, identity_id, kind, state, header_message_id, message_id, thread_id, source_message_id, source_headers,
               in_reply_to, reference_ids, subject, addresses, manual_addresses, body_text, revision, pristine,
               remote_folder_id, remote_uid_validity, remote_uid, remote_gm_msgid, remote_state, uploading_revision, discarded_at, updated_at
        FROM draft
        """;

    private readonly MailStore _mail;
    private readonly TimeProvider _time;

    /// <param name="mail">郵件儲存；本機草稿郵件經由它寫入，必須是登錄為交易參與者的同一個實例。</param>
    /// <param name="timeProvider">時間來源。</param>
    public DraftStore(MailStore mail, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(mail);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _mail = mail;
        _time = timeProvider;
    }

    /// <summary>
    /// 寫入一份新的編輯中草稿（修訂 1）與它的本機草稿郵件、附件列。有伺服器副本的（採用）同時記為已同步。
    /// </summary>
    /// <exception cref="ArgumentException">Message-ID 是空的，或身分不屬於草稿的帳號。</exception>
    /// <exception cref="InvalidOperationException">帳號不存在。</exception>
    public DraftId Create(IWriteTransaction transaction, NewDraft draft)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(draft);
        string header = DraftSql.NormalizeId(draft.MessageIdHeader) ?? throw new ArgumentException("A draft needs a Message-ID.", nameof(draft));
        if (draft.Identity is { } identity && IdentityAccount(transaction, identity) != draft.Account.Value)
        {
            throw new ArgumentException("The identity must belong to the draft's account.", nameof(draft));
        }

        long now = Now();
        DraftRemoteCopy? remote = draft.RemoteCopy;
        long id = transaction.Int64(
            """
            INSERT INTO draft (account_id, identity_id, kind, header_message_id, thread_id, source_message_id, source_headers,
                               in_reply_to, reference_ids, subject, addresses, format, document, body_html, body_text, import_html,
                               revision, synced_revision, pristine, conflict_of, remote_folder_id, remote_uid_validity, remote_uid,
                               remote_gm_msgid, remote_state, created_at, updated_at)
            VALUES (@account, @identity, @kind, @header, @thread, @source, @sourceHeaders, @inReplyTo, @references, @subject,
                    @addresses, @format, @document, @html, @text, @import, 1, @synced, @pristine, @conflictOf, @remoteFolder,
                    @remoteEpoch, @remoteUid, @remoteGm, @remoteState, @now, @now)
            RETURNING id
            """,
            ("@account", draft.Account.Value),
            ("@identity", draft.Identity?.Value),
            ("@kind", DraftSql.Name(draft.Kind)),
            ("@header", header),
            ("@thread", draft.Thread?.Value),
            ("@source", draft.Source?.Message.Value),
            ("@sourceHeaders", draft.Source is { } source ? DraftSql.SourceHeaders(source) : null),
            ("@inReplyTo", DraftSql.NormalizeId(draft.InReplyTo)),
            ("@references", DraftSql.Strings(draft.References.Select(DraftSql.NormalizeId).OfType<string>())),
            ("@subject", draft.Subject),
            ("@addresses", DraftSql.Addresses(draft.Addresses)),
            ("@format", DraftSql.Name(draft.Format)),
            ("@document", draft.Document),
            ("@html", draft.BodyHtml),
            ("@text", draft.BodyText),
            ("@import", draft.ImportHtml),
            ("@synced", remote is null ? 0L : 1L),
            ("@pristine", draft.IsPristine),
            ("@conflictOf", draft.ConflictOf?.Value),
            ("@remoteFolder", remote?.Folder.Value),
            ("@remoteEpoch", remote?.UidValidity),
            ("@remoteUid", remote?.Uid),
            ("@remoteGm", remote?.GmailMessageId),
            ("@remoteState", remote is null ? "local" : "synced"),
            ("@now", now));

        foreach (NewDraftAttachment attachment in draft.Attachments)
        {
            InsertAttachment(transaction, id, attachment);
        }

        CreateLocalMessage(transaction, Load(transaction, id)!);
        _mail.TouchMessagesWithMessageId(transaction, draft.Account, header);
        Changes(transaction).Record(id, DraftChangeKinds.Saved | DraftChangeKinds.State | (draft.Attachments.Count > 0 ? DraftChangeKinds.Attachments : DraftChangeKinds.None));
        return new DraftId(id);
    }

    /// <summary>
    /// 整份保存：在預期的修訂等於目前的修訂時寫入所有欄位、修訂加一、清除待轉換的匯入 HTML，並更新本機草稿郵件。
    /// 新信改用其他帳號的身分時，草稿改屬於那個帳號：本機草稿郵件移到那個帳號新建的討論串，伺服器副本的記錄清除
    /// （原帳號伺服器上的副本以一份立即可以刪除的已捨棄墓碑記錄，留給草稿同步刪除）。
    /// </summary>
    /// <param name="transaction">寫入交易。</param>
    /// <param name="draft">草稿。</param>
    /// <param name="expectedRevision">呼叫端所知的修訂。</param>
    /// <param name="content">寫入的欄位。</param>
    /// <param name="userModified">這次保存包含使用者的修改；一旦為是，草稿就不再是未修改。</param>
    public DraftSaveOutcome Save(IWriteTransaction transaction, DraftId draft, long expectedRevision, DraftContent content, bool userModified)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(content);
        DraftRow? row = Load(transaction, draft.Value);
        if (row is null || row.State != DraftSql.Editing)
        {
            return new DraftSaveOutcome(DraftSaveStatus.NotEditable, row?.Revision ?? 0, null);
        }

        if (row.Revision != expectedRevision)
        {
            return new DraftSaveOutcome(DraftSaveStatus.Conflict, row.Revision, null);
        }

        long account = row.Account;
        if (content.Identity is { } identity)
        {
            long? owner = IdentityAccount(transaction, identity);
            if (owner is null || (owner != row.Account && DraftSql.Kind(row.Kind) != DraftKind.New))
            {
                return new DraftSaveOutcome(DraftSaveStatus.InvalidIdentity, row.Revision, null);
            }

            account = owner.Value;
        }

        long now = Now();
        if (account != row.Account)
        {
            MoveToAccount(transaction, row, account, now);
        }

        transaction.Execute(
            """
            UPDATE draft SET identity_id = @identity, addresses = @addresses, manual_addresses = @manual, subject = @subject,
                             format = @format, document = @document, body_html = @html, body_text = @text, import_html = NULL,
                             revision = revision + 1, pristine = pristine * (1 - @modified), updated_at = @now
            WHERE id = @id
            """,
            ("@identity", content.Identity?.Value),
            ("@addresses", DraftSql.Addresses(content.Addresses)),
            ("@manual", DraftSql.Strings(ManualAddresses(row, content.Addresses))),
            ("@subject", content.Subject),
            ("@format", DraftSql.Name(content.Format)),
            ("@document", content.Document),
            ("@html", content.Html),
            ("@text", content.Text),
            ("@modified", userModified),
            ("@now", now),
            ("@id", row.Id));

        DraftRow saved = Load(transaction, row.Id)!;
        if (saved.Message is { } message)
        {
            _mail.UpdateLocalDraftMessage(transaction, new MessageId(message), LocalContent(transaction, saved));
        }
        else
        {
            CreateLocalMessage(transaction, saved);
        }

        Changes(transaction).Record(row.Id, DraftChangeKinds.Saved | (account != row.Account ? DraftChangeKinds.Server : DraftChangeKinds.None));
        return new DraftSaveOutcome(DraftSaveStatus.Saved, saved.Revision, DateTimeOffset.FromUnixTimeMilliseconds(now));
    }

    /// <summary>
    /// 回覆與全部回覆互轉（再次以另一種回覆開啟同一份草稿時）：依保存的來源標頭與手動加入的位址轉換收件者，種類改變、修訂加一。
    /// 未修改的狀態不變（這不是使用者在撰寫檢視中的修改）。
    /// </summary>
    /// <returns>轉換了草稿；草稿不是編輯中的回覆或全部回覆、種類相同或沒有來源標頭時為否。</returns>
    public bool ConvertReplyKind(IWriteTransaction transaction, DraftId draft, DraftKind to, MyAddresses me)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(me);
        DraftRow? row = Load(transaction, draft.Value);
        if (row is not { State: DraftSql.Editing, SourceHeaders: { } headers } || to is not (DraftKind.Reply or DraftKind.ReplyAll))
        {
            return false;
        }

        DraftKind from = DraftSql.Kind(row.Kind);
        if (from is not (DraftKind.Reply or DraftKind.ReplyAll) || from == to)
        {
            return false;
        }

        SourceMessage source = DraftSql.ReadSourceHeaders(headers, new MessageId(row.Source ?? 0), new ThreadId(row.Thread ?? 0), new AccountId(row.Account));
        DraftAddresses converted = ReplyRecipients.Convert(
            DraftSql.ReadAddresses(row.Addresses),
            DraftSql.ReadStrings(row.ManualAddresses),
            from,
            to,
            source,
            me);
        transaction.Execute(
            "UPDATE draft SET kind = @kind, addresses = @addresses, revision = revision + 1, updated_at = @now WHERE id = @id",
            ("@kind", DraftSql.Name(to)),
            ("@addresses", DraftSql.Addresses(converted)),
            ("@now", Now()),
            ("@id", row.Id));
        DraftRow saved = Load(transaction, row.Id)!;
        if (saved.Message is { } message)
        {
            _mail.UpdateLocalDraftMessage(transaction, new MessageId(message), LocalContent(transaction, saved));
        }

        Changes(transaction).Record(row.Id, DraftChangeKinds.Saved);
        return true;
    }

    /// <summary>撰寫檢視開啟草稿：設定開啟中。</summary>
    /// <returns>草稿是編輯中。</returns>
    public static bool Open(IWriteTransaction transaction, DraftId draft)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return transaction.Execute("UPDATE draft SET is_open = 1 WHERE id = @id AND state = 'editing'", ("@id", draft.Value)) > 0;
    }

    /// <summary>撰寫檢視正常關閉：清除開啟中；未修改的編輯中草稿刪除。</summary>
    public DraftCloseResult Close(IWriteTransaction transaction, DraftId draft)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        DraftRow? row = Load(transaction, draft.Value);
        if (row is null)
        {
            return DraftCloseResult.NotFound;
        }

        if (row is { State: DraftSql.Editing, Pristine: true })
        {
            Delete(transaction, row);
            return DraftCloseResult.Deleted;
        }

        transaction.Execute("UPDATE draft SET is_open = 0 WHERE id = @id", ("@id", row.Id));

        // 介面看得到的部分沒有改變，但草稿同步要知道：撰寫檢視關閉之後不必再等 30 秒就可以上傳
        Changes(transaction).Record(row.Id, DraftChangeKinds.None);
        return DraftCloseResult.Closed;
    }

    /// <summary>刪除草稿（任何狀態）與它的附件記錄、本機草稿郵件。</summary>
    /// <returns>草稿存在。</returns>
    public bool Delete(IWriteTransaction transaction, DraftId draft)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        DraftRow? row = Load(transaction, draft.Value);
        if (row is null)
        {
            return false;
        }

        Delete(transaction, row);
        return true;
    }

    /// <summary>
    /// 捨棄：編輯中的草稿改為已捨棄（記下時間）、刪除本機草稿郵件、清除開啟中。伺服器上的副本仍被取代。
    /// </summary>
    /// <returns>草稿是編輯中。</returns>
    public bool Discard(IWriteTransaction transaction, DraftId draft)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        DraftRow? row = Load(transaction, draft.Value);
        if (row is not { State: DraftSql.Editing })
        {
            return false;
        }

        DeleteLocalMessage(transaction, row);
        transaction.Execute(
            "UPDATE draft SET state = 'discarded', discarded_at = @now, is_open = 0 WHERE id = @id",
            ("@now", Now()),
            ("@id", row.Id));
        _mail.TouchMessagesWithMessageId(transaction, new AccountId(row.Account), row.Header);
        Changes(transaction).Record(row.Id, DraftChangeKinds.State);
        return true;
    }

    /// <summary>
    /// 復原捨棄：捨棄之後 <see cref="UndoWindow"/> 之內，草稿回到編輯中並重建本機草稿郵件（收信時間仍是最後保存的時間）。
    /// 從來沒有本機內容的墓碑（捨棄伺服器上的草稿郵件時建立的）則直接刪除，那封郵件重新出現。
    /// </summary>
    /// <returns>復原了；草稿不是已捨棄或已超過復原的時間時為否。</returns>
    public bool UndoDiscard(IWriteTransaction transaction, DraftId draft)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        DraftRow? row = Load(transaction, draft.Value);
        if (row is not { State: DraftSql.Discarded, DiscardedAt: { } discardedAt } || Now() >= discardedAt + (long)UndoWindow.TotalMilliseconds)
        {
            return false;
        }

        if (row.Revision == 0)
        {
            Delete(transaction, row);
            return true;
        }

        transaction.Execute("UPDATE draft SET state = 'editing', discarded_at = NULL WHERE id = @id", ("@id", row.Id));
        CreateLocalMessage(transaction, Load(transaction, row.Id)!);
        _mail.TouchMessagesWithMessageId(transaction, new AccountId(row.Account), row.Header);
        Changes(transaction).Record(row.Id, DraftChangeKinds.State);
        return true;
    }

    /// <summary>
    /// 刪除已超過復原時間、而且沒有伺服器副本的已捨棄草稿（有伺服器副本的由草稿同步刪除副本之後刪除）。
    /// </summary>
    /// <returns>刪除的草稿。</returns>
    public IReadOnlyList<DraftId> PurgeExpiredDiscards(IWriteTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        long cutoff = Now() - (long)UndoWindow.TotalMilliseconds;
        List<long> expired = transaction.Query(
            $"SELECT id FROM draft WHERE state = 'discarded' AND discarded_at <= @cutoff AND NOT {DraftSql.HasServerCopy} ORDER BY id",
            r => r.GetInt64(0),
            ("@cutoff", cutoff));
        foreach (long id in expired)
        {
            Delete(transaction, Load(transaction, id)!);
        }

        return [.. expired.Select(id => new DraftId(id))];
    }

    /// <summary>
    /// 捨棄伺服器上不屬於任何本機草稿的草稿郵件：建立一份記錄它的已捨棄墓碑（Message-ID 相同、伺服器副本指向那封郵件的副本），
    /// 那封郵件因此成為被取代的副本而從清單消失；草稿同步之後刪除伺服器上的副本與墓碑。
    /// </summary>
    /// <returns>墓碑；郵件不存在、不是草稿、沒有 Message-ID，或帳號中已有草稿使用同一個 Message-ID 時為 <see langword="null"/>。</returns>
    public DraftId? DiscardServerDraft(IWriteTransaction transaction, MessageId message)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ServerDraft? server = ServerDraftOf(transaction, message);
        if (server is null)
        {
            return null;
        }

        long now = Now();
        long id = InsertTombstone(transaction, server.Account, DraftKind.New, server.Header, server.Copy, remoteState: "synced", uploadingRevision: null, revision: 0, discardedAt: now, now);
        _mail.TouchMessagesWithMessageId(transaction, new AccountId(server.Account), server.Header);
        Changes(transaction).Record(id, DraftChangeKinds.State);
        return new DraftId(id);
    }

    /// <summary>
    /// 一封可以由本機採用或捨棄的伺服器草稿郵件：存在、依旗標是草稿、不是本機草稿郵件、有 Message-ID，
    /// 而且帳號中沒有任何草稿使用同一個 Message-ID。不是時為 <see langword="null"/>。
    /// </summary>
    internal static ServerDraft? ServerDraftOf(IWriteTransaction transaction, MessageId message)
    {
        List<(long Account, string? Header, string Key, bool Draft)> rows = transaction.Query(
            "SELECT account_id, header_message_id, identity_key, is_draft FROM message WHERE id = @id",
            r => (r.GetInt64(0), r.StringOrNull(1), r.GetString(2), r.Boolean(3)),
            ("@id", message.Value));
        if (rows.Count == 0 || rows[0] is not { Draft: true, Header: { } header } row || row.Key.StartsWith(MailStore.LocalDraftKeyPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        if (transaction.Int64(
            "SELECT EXISTS (SELECT 1 FROM draft WHERE account_id = @account AND header_message_id = @header)",
            ("@account", row.Account),
            ("@header", header)) != 0)
        {
            return null;
        }

        // 記錄的副本優先取草稿資料夾中的，使用標籤的帳號是所有郵件中的那一份
        List<(long Folder, long Epoch, long Uid)> copies = transaction.Query(
            """
            SELECT p.folder_id, p.uid_validity, p.uid FROM placement p JOIN folder f ON f.id = p.folder_id
            WHERE p.message_id = @id
            ORDER BY CASE f.role WHEN 'drafts' THEN 0 WHEN 'all' THEN 1 ELSE 2 END, p.id
            """,
            r => (r.GetInt64(0), r.GetInt64(1), r.GetInt64(2)),
            ("@id", message.Value));
        string? gmail = row.Key.StartsWith("gm:", StringComparison.Ordinal) ? row.Key[3..] : null;
        DraftRemoteCopy? copy = copies.Count > 0 ? new DraftRemoteCopy(new FolderId(copies[0].Folder), copies[0].Epoch, copies[0].Uid, gmail) : null;
        return new ServerDraft(row.Account, header, copy);
    }

    /// <summary>
    /// 啟動時：清除仍是開啟中的草稿的旗標；其中未修改的編輯中草稿直接刪除，其餘的編輯中草稿傳回供通知列出。
    /// </summary>
    public IReadOnlyList<OpenDraftRecovery> RecoverOpenDrafts(IWriteTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        var recovered = new List<OpenDraftRecovery>();
        foreach (long id in transaction.Query("SELECT id FROM draft WHERE is_open = 1 ORDER BY id", r => r.GetInt64(0)))
        {
            DraftRow row = Load(transaction, id)!;
            if (row is { State: DraftSql.Editing, Pristine: true })
            {
                Delete(transaction, row);
                continue;
            }

            transaction.Execute("UPDATE draft SET is_open = 0 WHERE id = @id", ("@id", id));
            if (row.State == DraftSql.Editing)
            {
                recovered.Add(new OpenDraftRecovery(
                    new DraftId(id),
                    new AccountId(row.Account),
                    DraftSql.Kind(row.Kind),
                    row.Subject,
                    DateTimeOffset.FromUnixTimeMilliseconds(row.UpdatedAt)));
            }
        }

        return recovered;
    }

    /// <summary>
    /// 改變草稿的 Message-ID（例如凍結時換了不同網域的身分）：本機草稿郵件跟著改變，新舊 Message-ID 的郵件都重算是否被取代。
    /// </summary>
    /// <exception cref="InvalidOperationException">草稿不存在。</exception>
    /// <exception cref="ArgumentException">Message-ID 是空的。</exception>
    public void ReplaceMessageId(IWriteTransaction transaction, DraftId draft, string messageId)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        string header = DraftSql.NormalizeId(messageId) ?? throw new ArgumentException("A draft needs a Message-ID.", nameof(messageId));
        DraftRow row = Load(transaction, draft.Value) ?? throw new InvalidOperationException($"Draft {draft.Value} does not exist.");
        transaction.Execute("UPDATE draft SET header_message_id = @header WHERE id = @id", ("@header", header), ("@id", row.Id));
        if (row.Message is { } message)
        {
            _mail.UpdateLocalDraftMessage(transaction, new MessageId(message), LocalContent(transaction, Load(transaction, row.Id)!));
        }

        _mail.TouchMessagesWithMessageId(transaction, new AccountId(row.Account), row.Header);
        _mail.TouchMessagesWithMessageId(transaction, new AccountId(row.Account), header);
        Changes(transaction).Record(row.Id, DraftChangeKinds.Saved);
    }

    /// <summary>
    /// 加入一個附件列（依加入的順序排在最後）。<paramref name="userAction"/> 為是時草稿不再是未修改。
    /// 呼叫端負責大小上限的檢查（<see cref="AttachmentBytes"/>）。
    /// </summary>
    /// <returns>附件的識別碼；草稿不存在或不是編輯中時為 <see langword="null"/>。</returns>
    public static long? AddAttachment(IWriteTransaction transaction, DraftId draft, NewDraftAttachment attachment, bool userAction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(attachment);
        if (transaction.Int64OrNull("SELECT id FROM draft WHERE id = @id AND state = 'editing'", ("@id", draft.Value)) is null)
        {
            return null;
        }

        long id = InsertAttachment(transaction, draft.Value, attachment);
        if (userAction)
        {
            transaction.Execute("UPDATE draft SET pristine = 0 WHERE id = @id", ("@id", draft.Value));
        }

        Changes(transaction).Record(draft.Value, DraftChangeKinds.Attachments);
        return id;
    }

    /// <summary>草稿中加入中與就緒的附件與內嵌圖片合計的位元組數（加入中的是預估值）；加入新的檔案之前以它檢查上限。</summary>
    public static long AttachmentBytes(IWriteTransaction transaction, DraftId draft)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return transaction.Int64(
            "SELECT coalesce(sum(size), 0) FROM draft_attachment WHERE draft_id = @draft AND state IN ('adding', 'ready')",
            ("@draft", draft.Value));
    }

    /// <summary>
    /// 加入中的附件已取得內容：總和沒有超過上限時改為就緒，否則改為失敗（超過大小）。總和是已就緒的附件、排在它之前仍在加入中的附件
    /// （依加入的順序完成，所以通常沒有）與它自己的實際大小；排在它之後的不算，所以轉寄的多個附件依順序取用額度。
    /// 內容檔案必須已經完整存在。
    /// </summary>
    public static AttachmentCompletion CompleteAttachment(IWriteTransaction transaction, long attachment, string contentHash, long size)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentException.ThrowIfNullOrEmpty(contentHash);
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        List<(long Draft, long Ordinal)> rows = transaction.Query(
            "SELECT draft_id, ordinal FROM draft_attachment WHERE id = @id AND state = 'adding'",
            r => (r.GetInt64(0), r.GetInt64(1)),
            ("@id", attachment));
        if (rows.Count == 0)
        {
            return AttachmentCompletion.Gone;
        }

        (long draft, long ordinal) = rows[0];
        long others = transaction.Int64(
            """
            SELECT coalesce(sum(size), 0) FROM draft_attachment
            WHERE draft_id = @draft AND id <> @id AND (state = 'ready' OR (state = 'adding' AND ordinal < @ordinal))
            """,
            ("@draft", draft),
            ("@id", attachment),
            ("@ordinal", ordinal));
        bool fits = others + size <= MaxAttachmentBytes;
        transaction.Execute(
            fits
                ? "UPDATE draft_attachment SET state = 'ready', content_hash = @hash, size = @size, error_reason = NULL WHERE id = @id"
                : "UPDATE draft_attachment SET state = 'failed', content_hash = NULL, size = @size, error_reason = 'too_large' WHERE id = @id",
            ("@hash", contentHash),
            ("@size", size),
            ("@id", attachment));
        Changes(transaction).Record(draft, DraftChangeKinds.Attachments);
        return fits ? AttachmentCompletion.Ready : AttachmentCompletion.TooLarge;
    }

    /// <summary>加入中的附件無法取得內容：改為失敗並記下原因。</summary>
    /// <returns>附件仍是加入中。</returns>
    public static bool FailAttachment(IWriteTransaction transaction, long attachment, DraftAttachmentFailure failure)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        List<long> drafts = transaction.Query(
            "UPDATE draft_attachment SET state = 'failed', content_hash = NULL, error_reason = @reason WHERE id = @id AND state = 'adding' RETURNING draft_id",
            r => r.GetInt64(0),
            ("@reason", DraftSql.Name(failure)),
            ("@id", attachment));
        return RecordAttachments(transaction, drafts);
    }

    /// <summary>移除編輯中草稿的一個附件；草稿不再是未修改。</summary>
    /// <returns>附件屬於這份編輯中的草稿。</returns>
    public static bool RemoveAttachment(IWriteTransaction transaction, DraftId draft, long attachment)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        int removed = transaction.Execute(
            """
            DELETE FROM draft_attachment
            WHERE id = @id AND draft_id = @draft AND EXISTS (SELECT 1 FROM draft WHERE id = @draft AND state = 'editing')
            """,
            ("@id", attachment),
            ("@draft", draft.Value));
        if (removed == 0)
        {
            return false;
        }

        transaction.Execute("UPDATE draft SET pristine = 0 WHERE id = @id", ("@id", draft.Value));
        Changes(transaction).Record(draft.Value, DraftChangeKinds.Attachments);
        return true;
    }

    /// <summary>失敗而且知道內容來源的附件改回加入中，等待再取一次內容；草稿不再是未修改。</summary>
    /// <returns>附件是這份編輯中草稿的可以重試的失敗附件。</returns>
    public static bool RetryAttachment(IWriteTransaction transaction, DraftId draft, long attachment)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        int retried = transaction.Execute(
            """
            UPDATE draft_attachment SET state = 'adding', error_reason = NULL
            WHERE id = @id AND draft_id = @draft AND state = 'failed' AND (source_path IS NOT NULL OR source_message_id IS NOT NULL)
              AND EXISTS (SELECT 1 FROM draft WHERE id = @draft AND state = 'editing')
            """,
            ("@id", attachment),
            ("@draft", draft.Value));
        if (retried == 0)
        {
            return false;
        }

        transaction.Execute("UPDATE draft SET pristine = 0 WHERE id = @id", ("@id", draft.Value));
        Changes(transaction).Record(draft.Value, DraftChangeKinds.Attachments);
        return true;
    }

    /// <summary>凍結：編輯中的草稿改為已提交，刪除本機草稿郵件（是討論串最後一封時連同討論串）；內容、附件與伺服器副本保留。</summary>
    /// <exception cref="InvalidOperationException">草稿不存在或不是編輯中。</exception>
    public void MarkSubmitted(IWriteTransaction transaction, DraftId draft)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        DraftRow row = Load(transaction, draft.Value) is { State: DraftSql.Editing } editing
            ? editing
            : throw new InvalidOperationException($"Draft {draft.Value} does not exist or is not being edited.");
        DeleteLocalMessage(transaction, row);

        // 寄送是使用者的動作：返回草稿之後關閉撰寫檢視不會刪除它
        transaction.Execute("UPDATE draft SET state = 'submitted', is_open = 0, pristine = 0 WHERE id = @id", ("@id", row.Id));
        _mail.TouchMessagesWithMessageId(transaction, new AccountId(row.Account), row.Header);
        Changes(transaction).Record(row.Id, DraftChangeKinds.State);
    }

    /// <summary>返回草稿：已提交的草稿回到編輯中，重新建立本機草稿郵件。</summary>
    /// <exception cref="InvalidOperationException">草稿不存在或不是已提交。</exception>
    public void ReturnToEditing(IWriteTransaction transaction, DraftId draft)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        DraftRow row = Load(transaction, draft.Value) is { State: DraftSql.Submitted } submitted
            ? submitted
            : throw new InvalidOperationException($"Draft {draft.Value} does not exist or is not submitted.");
        transaction.Execute("UPDATE draft SET state = 'editing' WHERE id = @id", ("@id", row.Id));
        CreateLocalMessage(transaction, Load(transaction, row.Id)!);
        _mail.TouchMessagesWithMessageId(transaction, new AccountId(row.Account), row.Header);
        Changes(transaction).Record(row.Id, DraftChangeKinds.State);
    }

    /// <summary>
    /// 提交成功：刪除草稿與它的附件記錄。草稿可能有伺服器副本時，改為一份立即可以刪除伺服器副本的已捨棄墓碑
    /// （捨棄時間是現在減 <see cref="UndoWindow"/>，草稿同步不必等待，也不能再復原），內容與附件清除。
    /// 草稿已不存在時不做任何事。
    /// </summary>
    public void CompleteSent(IWriteTransaction transaction, DraftId draft)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        DraftRow? row = Load(transaction, draft.Value);
        if (row is null)
        {
            return;
        }

        if (!row.HasServerCopy)
        {
            Delete(transaction, row);
            return;
        }

        DeleteLocalMessage(transaction, row);
        transaction.Execute("DELETE FROM draft_attachment WHERE draft_id = @id", ("@id", row.Id));
        transaction.Execute(
            """
            UPDATE draft SET state = 'discarded', discarded_at = @discardedAt, is_open = 0, document = NULL, body_html = NULL,
                             body_text = NULL, import_html = NULL
            WHERE id = @id
            """,
            ("@discardedAt", Now() - (long)UndoWindow.TotalMilliseconds),
            ("@id", row.Id));
        _mail.TouchMessagesWithMessageId(transaction, new AccountId(row.Account), row.Header);
        Changes(transaction).Record(row.Id, DraftChangeKinds.State | DraftChangeKinds.Attachments);
    }

    /// <summary>
    /// 草稿同步要刪除一份伺服器副本（上傳新修訂之後的上一份、衝突副本的來源等）：建立一份立即可以處理、不能復原的已捨棄墓碑記錄它，
    /// Message-ID 相同，所以那份副本在刪除之前仍被取代。墓碑沒有本機內容（修訂 0）。
    /// </summary>
    /// <returns>墓碑的識別碼。</returns>
    public DraftId InsertCopyTombstone(IWriteTransaction transaction, AccountId account, string header, DraftRemoteCopy copy)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentException.ThrowIfNullOrEmpty(header);
        ArgumentNullException.ThrowIfNull(copy);
        long now = Now();
        long id = InsertTombstone(transaction, account.Value, DraftKind.New, header, copy, remoteState: "synced", uploadingRevision: null, revision: 0, now - (long)UndoWindow.TotalMilliseconds, now);
        _mail.TouchMessagesWithMessageId(transaction, account, header);
        Changes(transaction).Record(id, DraftChangeKinds.State);
        return new DraftId(id);
    }

    /// <summary>
    /// 採用其他用戶端修改的版本：編輯中的草稿以匯入的內容取代收件者、主旨、內文與附件（文件模型清除，撰寫檢視開啟時以匯入的 HTML 轉換），
    /// 伺服器副本改記為 <paramref name="copy"/>，修訂加一並視為已同步。種類、來源、討論串、References 與未修改的狀態不變。
    /// 呼叫端負責先把原本記錄的副本交給墓碑刪除。
    /// </summary>
    /// <returns>草稿是編輯中而且寫入了。</returns>
    public bool AdoptServerVersion(IWriteTransaction transaction, DraftId draft, ImportedDraftContent content, DraftRemoteCopy copy)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(copy);
        int updated = transaction.Execute(
            """
            UPDATE draft SET identity_id = @identity, addresses = @addresses, manual_addresses = '[]', subject = @subject, format = @format,
                             document = NULL, body_html = @html, body_text = @text, import_html = @import,
                             revision = revision + 1, synced_revision = revision + 1,
                             remote_folder_id = @folder, remote_uid_validity = @epoch, remote_uid = @uid, remote_gm_msgid = @gm,
                             remote_state = 'synced', uploading_revision = NULL, remote_attempts = 0, remote_next_attempt_at = NULL,
                             remote_error_category = NULL, remote_error_reason = NULL, updated_at = @now
            WHERE id = @id AND state = 'editing'
            """,
            ("@identity", content.Identity?.Value),
            ("@addresses", DraftSql.Addresses(content.Addresses)),
            ("@subject", content.Subject),
            ("@format", DraftSql.Name(content.Format)),
            ("@html", content.BodyHtml),
            ("@text", content.BodyText),
            ("@import", content.ImportHtml),
            ("@folder", copy.Folder.Value),
            ("@epoch", copy.UidValidity),
            ("@uid", copy.Uid),
            ("@gm", copy.GmailMessageId),
            ("@now", Now()),
            ("@id", draft.Value));
        if (updated == 0)
        {
            return false;
        }

        transaction.Execute("DELETE FROM draft_attachment WHERE draft_id = @id", ("@id", draft.Value));
        foreach (NewDraftAttachment attachment in content.Attachments)
        {
            InsertAttachment(transaction, draft.Value, attachment);
        }

        DraftRow saved = Load(transaction, draft.Value)!;
        if (saved.Message is { } message)
        {
            _mail.UpdateLocalDraftMessage(transaction, new MessageId(message), LocalContent(transaction, saved));
        }
        else
        {
            CreateLocalMessage(transaction, saved);
        }

        _mail.TouchMessagesWithMessageId(transaction, new AccountId(saved.Account), saved.Header);
        Changes(transaction).Record(draft.Value, DraftChangeKinds.Saved | DraftChangeKinds.Attachments | DraftChangeKinds.Server);
        return true;
    }

    /// <summary>這個交易中改變的草稿；呼叫端在工作結束前以 <see cref="DraftChangeLog.Snapshot"/> 取出。</summary>
    public static DraftChangeLog Changes(IWriteTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return transaction.State<DraftChangeLog>();
    }

    private static bool RecordAttachments(IWriteTransaction transaction, List<long> drafts)
    {
        foreach (long draft in drafts)
        {
            Changes(transaction).Record(draft, DraftChangeKinds.Attachments);
        }

        return drafts.Count > 0;
    }

    private static long? IdentityAccount(IWriteTransaction transaction, IdentityId identity) =>
        transaction.Int64OrNull("SELECT account_id FROM identity WHERE id = @id", ("@id", identity.Value));

    private static long InsertAttachment(IWriteTransaction transaction, long draft, NewDraftAttachment attachment)
    {
        bool ready = attachment.ContentHash is not null;
        return transaction.Int64(
            """
            INSERT INTO draft_attachment (draft_id, ordinal, file_name, content_type, size, content_hash, content_id, source,
                                          source_path, source_message_id, source_section, state)
            VALUES (@draft, (SELECT coalesce(max(ordinal), 0) + 1 FROM draft_attachment WHERE draft_id = @draft), @fileName,
                    @contentType, @size, @hash, @contentId, @source, @path, @message, @section, @state)
            RETURNING id
            """,
            ("@draft", draft),
            ("@fileName", attachment.FileName),
            ("@contentType", attachment.ContentType),
            ("@size", Math.Max(0, attachment.Size)),
            ("@hash", attachment.ContentHash),
            ("@contentId", DraftSql.NormalizeContentId(attachment.ContentId)),
            ("@source", DraftSql.Name(attachment.Source)),
            ("@path", attachment.SourcePath),
            ("@message", attachment.SourceMessage?.Value),
            ("@section", attachment.SourceSection),
            ("@state", ready ? DraftSql.Ready : DraftSql.Adding));
    }

    /// <summary>
    /// 新信改屬於其他帳號：原帳號伺服器上可能有的副本以一份立即可以刪除的墓碑記錄（Message-ID 相同，所以那份副本在原帳號中仍被取代），
    /// 本機草稿郵件刪除（之後在新帳號新建的討論串重建），伺服器副本的記錄與同步狀態清除，由草稿同步在新帳號重新上傳。
    /// </summary>
    private void MoveToAccount(IWriteTransaction transaction, DraftRow row, long account, long now)
    {
        if (row.HasServerCopy)
        {
            DraftRemoteCopy? copy = row.RemoteFolder is { } folder && row.RemoteUidValidity is { } epoch && row.RemoteUid is { } uid
                ? new DraftRemoteCopy(new FolderId(folder), epoch, uid, row.RemoteGmailId)
                : null;
            InsertTombstone(
                transaction,
                row.Account,
                DraftSql.Kind(row.Kind),
                row.Header,
                copy,
                row.RemoteState,
                row.UploadingRevision,
                row.Revision,
                now - (long)UndoWindow.TotalMilliseconds,
                now);
        }

        DeleteLocalMessage(transaction, row);
        transaction.Execute(
            """
            UPDATE draft SET account_id = @account, thread_id = NULL, remote_folder_id = NULL, remote_uid_validity = NULL,
                             remote_uid = NULL, remote_gm_msgid = NULL, remote_state = 'local', uploading_revision = NULL,
                             synced_revision = 0, remote_attempts = 0, remote_next_attempt_at = NULL, remote_error_category = NULL,
                             remote_error_reason = NULL
            WHERE id = @id
            """,
            ("@account", account),
            ("@id", row.Id));
        _mail.TouchMessagesWithMessageId(transaction, new AccountId(row.Account), row.Header);
        _mail.TouchMessagesWithMessageId(transaction, new AccountId(account), row.Header);
    }

    private static long InsertTombstone(
        IWriteTransaction transaction,
        long account,
        DraftKind kind,
        string header,
        DraftRemoteCopy? copy,
        string remoteState,
        long? uploadingRevision,
        long revision,
        long discardedAt,
        long now) =>
        transaction.Int64(
            """
            INSERT INTO draft (account_id, kind, state, header_message_id, revision, synced_revision, pristine, remote_folder_id,
                               remote_uid_validity, remote_uid, remote_gm_msgid, remote_state, uploading_revision, discarded_at,
                               created_at, updated_at)
            VALUES (@account, @kind, 'discarded', @header, @revision, 0, 0, @folder, @epoch, @uid, @gm, @remoteState, @uploading,
                    @discardedAt, @now, @now)
            RETURNING id
            """,
            ("@account", account),
            ("@kind", DraftSql.Name(kind)),
            ("@header", header),
            ("@revision", revision),
            ("@folder", copy?.Folder.Value),
            ("@epoch", copy?.UidValidity),
            ("@uid", copy?.Uid),
            ("@gm", copy?.GmailMessageId),
            ("@remoteState", remoteState),
            ("@uploading", uploadingRevision),
            ("@discardedAt", discardedAt),
            ("@now", now));

    private void Delete(IWriteTransaction transaction, DraftRow row)
    {
        DeleteLocalMessage(transaction, row);
        transaction.Execute("DELETE FROM draft WHERE id = @id", ("@id", row.Id));
        _mail.TouchMessagesWithMessageId(transaction, new AccountId(row.Account), row.Header);
        Changes(transaction).Record(row.Id, DraftChangeKinds.State);
    }

    private void DeleteLocalMessage(IWriteTransaction transaction, DraftRow row)
    {
        if (row.Message is not { } message)
        {
            return;
        }

        transaction.Execute("UPDATE draft SET message_id = NULL WHERE id = @id", ("@id", row.Id));
        _mail.DeleteLocalDraftMessage(transaction, new MessageId(message));
    }

    /// <summary>為編輯中的草稿建立本機草稿郵件，討論串是草稿記錄的討論串（已不存在時新建），收信時間是最後保存的時間。</summary>
    private void CreateLocalMessage(IWriteTransaction transaction, DraftRow row)
    {
        StoredMessage stored = _mail.WriteLocalDraftMessage(
            transaction,
            new AccountId(row.Account),
            row.Thread is { } thread ? new ThreadId(thread) : null,
            LocalContent(transaction, row));
        transaction.Execute(
            "UPDATE draft SET message_id = @message, thread_id = @thread WHERE id = @id",
            ("@message", stored.Id.Value),
            ("@thread", stored.Thread.Value),
            ("@id", row.Id));
    }

    /// <summary>本機草稿郵件的內容：寄件者是寄件身分（含回覆地址），摘要是內文純文字的開頭。</summary>
    private static LocalDraftMessage LocalContent(IWriteTransaction transaction, DraftRow row)
    {
        List<EmailAddress> from = [];
        List<EmailAddress> replyTo = [];
        if (row.Identity is { } identity)
        {
            foreach ((string address, string name, string? reply) in transaction.Query(
                "SELECT address, display_name, reply_to FROM identity WHERE id = @id",
                r => (r.GetString(0), r.GetString(1), r.StringOrNull(2)),
                ("@id", identity)))
            {
                from.Add(new EmailAddress(name.Length > 0 ? name : null, address));
                if (!string.IsNullOrWhiteSpace(reply))
                {
                    replyTo.Add(new EmailAddress(null, reply));
                }
            }
        }

        DraftAddresses addresses = DraftSql.ReadAddresses(row.Addresses);
        return new LocalDraftMessage(
            row.Id,
            row.Header,
            row.InReplyTo,
            DraftSql.ReadStrings(row.References),
            row.Subject,
            new MessageAddresses { From = from, To = addresses.To, Cc = addresses.Cc, Bcc = addresses.Bcc, ReplyTo = replyTo },
            row.UpdatedAt,
            MessageSnippet.FromBody([new DecodedBodyPart("text/plain", row.BodyText ?? string.Empty)]));
    }

    /// <summary>
    /// 手動加入的位址（等價形式）：保存時出現、而上一個修訂沒有的位址是使用者加入的；之後被移除的不再算。
    /// 建立時推導的位址與互轉加入的位址從來不是「新出現」，所以不在其中。
    /// </summary>
    private static IEnumerable<string> ManualAddresses(DraftRow row, DraftAddresses saved)
    {
        HashSet<string> previous = [.. DraftSql.ReadAddresses(row.Addresses).All.Select(a => AddressEquivalence.Normalize(a.Address))];
        HashSet<string> current = [.. saved.All.Select(a => AddressEquivalence.Normalize(a.Address))];
        HashSet<string> manual = [.. DraftSql.ReadStrings(row.ManualAddresses)];
        manual.UnionWith(current.Except(previous));
        manual.IntersectWith(current);
        return manual.Order(StringComparer.Ordinal);
    }

    private long Now() => _time.GetUtcNow().ToUnixTimeMilliseconds();

    private static DraftRow? Load(IWriteTransaction transaction, long id)
    {
        List<DraftRow> rows = transaction.Query(
            DraftColumns + " WHERE id = @id",
            r => new DraftRow(
                Id: r.GetInt64(0),
                Account: r.GetInt64(1),
                Identity: r.Int64OrNull(2),
                Kind: r.GetString(3),
                State: r.GetString(4),
                Header: r.GetString(5),
                Message: r.Int64OrNull(6),
                Thread: r.Int64OrNull(7),
                Source: r.Int64OrNull(8),
                SourceHeaders: r.StringOrNull(9),
                InReplyTo: r.StringOrNull(10),
                References: r.GetString(11),
                Subject: r.GetString(12),
                Addresses: r.GetString(13),
                ManualAddresses: r.GetString(14),
                BodyText: r.StringOrNull(15),
                Revision: r.GetInt64(16),
                Pristine: r.Boolean(17),
                RemoteFolder: r.Int64OrNull(18),
                RemoteUidValidity: r.Int64OrNull(19),
                RemoteUid: r.Int64OrNull(20),
                RemoteGmailId: r.StringOrNull(21),
                RemoteState: r.GetString(22),
                UploadingRevision: r.Int64OrNull(23),
                DiscardedAt: r.Int64OrNull(24),
                UpdatedAt: r.GetInt64(25)),
            ("@id", id));
        return rows.Count > 0 ? rows[0] : null;
    }

    /// <summary>寫入路徑需要的草稿欄位。</summary>
    private sealed record DraftRow(
        long Id,
        long Account,
        long? Identity,
        string Kind,
        string State,
        string Header,
        long? Message,
        long? Thread,
        long? Source,
        string? SourceHeaders,
        string? InReplyTo,
        string References,
        string Subject,
        string Addresses,
        string ManualAddresses,
        string? BodyText,
        long Revision,
        bool Pristine,
        long? RemoteFolder,
        long? RemoteUidValidity,
        long? RemoteUid,
        string? RemoteGmailId,
        string RemoteState,
        long? UploadingRevision,
        long? DiscardedAt,
        long UpdatedAt)
    {
        /// <summary>與 <see cref="DraftSql.HasServerCopy"/> 相同的條件。</summary>
        public bool HasServerCopy => RemoteUid is not null || RemoteState is "uploading" or "synced";
    }
}

/// <summary>一封伺服器上的草稿郵件：帳號、Message-ID（正規化）與要記錄的副本。</summary>
internal sealed record ServerDraft(long Account, string Header, DraftRemoteCopy? Copy);
