using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Storage.Drafts.Sync;

/// <summary>上傳完成時新副本記在哪一列。</summary>
public enum UploadBinding
{
    /// <summary>記在上傳的那份草稿。</summary>
    Draft,

    /// <summary>
    /// 上傳期間草稿改屬於其他帳號，原帳號的副本交給了一份墓碑：新副本記在那份墓碑，由它刪除。
    /// </summary>
    Tombstone,

    /// <summary>沒有任何一列等著這次上傳（例如草稿已被刪除）：新副本交給一份新的墓碑刪除，伺服器上不留下沒有人記得的副本。</summary>
    Orphan,
}

/// <summary>
/// 草稿與伺服器同步的讀取與寫入：讀出帳號的草稿資料夾、草稿與墓碑的同步欄位、已確認狀態中的草稿副本，
/// 以及上傳、核對、採用、衝突、墓碑的每一個狀態轉換。寫入都在呼叫端的寫入交易中同步執行、以目前的狀態為條件，
/// 不等待網路；改變的草稿記錄在 <see cref="DraftStore.Changes"/>，由呼叫端在提交之後通知監看者。
/// </summary>
/// <remarks>
/// <para>
/// 判斷都只依同步寫入的已確認狀態（副本、標籤、檢查點），不另外查伺服器。別人的副本是草稿資料夾中（使用標籤的帳號：
/// 帶草稿標籤）與草稿 Message-ID 相同、而沒有被同一帳號任何一列（草稿或墓碑）記錄的副本；寄出的郵件也帶同一個 Message-ID，
/// 但不在草稿資料夾、不是草稿，所以不在其中。
/// </para>
/// <para>
/// 要從伺服器刪除的副本（上傳之後的上一份、衝突副本的來源、捨棄與寄出的草稿）一律以一份已捨棄的墓碑記錄；
/// 墓碑在伺服器上刪除之後留到已確認狀態也看不到那些副本才刪除，所以在那之前副本仍被取代、也不會被當成別人的副本。
/// </para>
/// </remarks>
public sealed class DraftSyncStore
{
    private const string RowColumns =
        """
        SELECT id AS Id, account_id AS Account, state AS State, header_message_id AS Header, revision AS Revision,
               synced_revision AS SyncedRevision, pristine AS Pristine, is_open AS IsOpen, updated_at AS UpdatedAt,
               remote_folder_id AS RemoteFolder, remote_uid_validity AS RemoteEpoch, remote_uid AS RemoteUid,
               remote_gm_msgid AS RemoteGmail, remote_state AS RemoteState, uploading_revision AS UploadingRevision,
               remote_attempts AS Attempts, remote_next_attempt_at AS NextAttemptAt, discarded_at AS DiscardedAt,
               remote_deleted_at AS RemoteDeletedAt
        FROM draft
        """;

    private readonly DraftStore _drafts;
    private readonly TimeProvider _time;

    /// <param name="drafts">草稿儲存：本機草稿郵件、墓碑與草稿的刪除經由它。</param>
    /// <param name="timeProvider">時間來源。</param>
    public DraftSyncStore(DraftStore drafts, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(drafts);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _drafts = drafts;
        _time = timeProvider;
    }

    /// <summary>
    /// 帳號的草稿資料夾：不使用標籤的帳號是草稿角色的資料夾，使用標籤的帳號是草稿角色的標籤（副本的已確認狀態在所有郵件）。
    /// 沒有草稿角色的集合，或使用標籤的帳號沒有所有郵件時為 <see langword="null"/>。呼叫端還要確認那個資料夾在列出的結果中。
    /// </summary>
    public static DraftsMailbox? ReadMailbox(SqliteConnection connection, SqliteTransaction transaction, AccountId account)
    {
        ArgumentNullException.ThrowIfNull(connection);
        bool usesLabels = connection.ExecuteScalar<long>("SELECT uses_labels FROM account WHERE id = @account", new { account = account.Value }, transaction) != 0;
        List<(long Id, string Kind, string Path)> drafts = connection.Query<(long, string, string)>(
            "SELECT id, kind, path FROM folder WHERE account_id = @account AND role = 'drafts'",
            new { account = account.Value },
            transaction).AsList();
        if (drafts.Count == 0)
        {
            return null;
        }

        (long Id, string Kind, string Path) collection = drafts[0];
        if (collection.Kind != (usesLabels ? "label" : "folder"))
        {
            return null;
        }

        if (!usesLabels)
        {
            return new DraftsMailbox(new FolderId(collection.Id), collection.Path, IsLabel: false, new FolderId(collection.Id));
        }

        long? allMail = connection.ExecuteScalar<long?>(
            "SELECT id FROM folder WHERE account_id = @account AND kind = 'folder' AND role = 'all'",
            new { account = account.Value },
            transaction);
        return allMail is { } all ? new DraftsMailbox(new FolderId(collection.Id), collection.Path, IsLabel: true, new FolderId(all)) : null;
    }

    /// <summary>帳號所有的草稿與墓碑的同步欄位，依識別碼。</summary>
    public static IReadOnlyList<DraftSyncRow> ReadRows(SqliteConnection connection, SqliteTransaction transaction, AccountId account)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return [.. connection.Query<RowData>(RowColumns + " WHERE account_id = @account ORDER BY id", new { account = account.Value }, transaction).Select(row => row.ToRow())];
    }

    /// <summary>一份草稿的同步欄位；不存在時為 <see langword="null"/>。</summary>
    public static DraftSyncRow? ReadRow(SqliteConnection connection, SqliteTransaction transaction, DraftId draft)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.QuerySingleOrDefault<RowData>(RowColumns + " WHERE id = @id", new { id = draft.Value }, transaction)?.ToRow();
    }

    /// <summary>
    /// 已確認狀態中，草稿資料夾裡 Message-ID 等於 <paramref name="header"/> 的草稿副本：不使用標籤的帳號是草稿資料夾中的副本，
    /// 使用標籤的帳號是帶草稿標籤、在所有郵件中的郵件。本機草稿郵件、孤兒與不是草稿的郵件（例如寄出的郵件）不算。依收信時間由舊到新。
    /// </summary>
    public static IReadOnlyList<ServerDraftCopy> ReadServerCopies(SqliteConnection connection, SqliteTransaction transaction, AccountId account, DraftsMailbox mailbox, string header)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(mailbox);
        string sql = mailbox.IsLabel
            ? """
              SELECT m.id, p.folder_id, p.uid_validity, p.uid, substr(m.identity_key, 4), m.received_at
              FROM message m JOIN placement p ON p.message_id = m.id
              WHERE m.account_id = @account AND m.header_message_id = @header AND m.is_draft = 1 AND m.orphaned_at IS NULL
                AND substr(m.identity_key, 1, 3) = 'gm:' AND p.folder_id = @folder
                AND EXISTS (SELECT 1 FROM message_label l WHERE l.message_id = m.id AND l.label_id = @label)
              ORDER BY m.received_at, m.id, p.uid
              """
            : """
              SELECT m.id, p.folder_id, p.uid_validity, p.uid, NULL, m.received_at
              FROM message m JOIN placement p ON p.message_id = m.id
              WHERE m.account_id = @account AND m.header_message_id = @header AND m.is_draft = 1 AND m.orphaned_at IS NULL
                AND substr(m.identity_key, 1, 2) <> 'd:' AND p.folder_id = @folder
              ORDER BY m.received_at, m.id, p.uid
              """;
        return [.. connection.Query<(long Message, long Folder, long Epoch, long Uid, string? Gmail, long ReceivedAt)>(
                sql,
                new { account = account.Value, header, folder = mailbox.ConfirmedFolder.Value, label = mailbox.Collection.Value },
                transaction)
            .Select(row => new ServerDraftCopy(new MessageId(row.Message), new FolderId(row.Folder), row.Epoch, row.Uid, row.Gmail, row.ReceivedAt))];
    }

    /// <summary>
    /// 記錄的副本在已確認狀態中的情形。不使用標籤的帳號：副本在 → 在；資料夾已刪除或世代改變 → 失效；UID 在已同步的範圍中而副本不在 →
    /// 不見了；否則還不知道。使用標籤的帳號以 X-GM-MSGID 找郵件：沒看過 → 還不知道；成為孤兒、不再帶草稿標籤或不再是草稿 → 不見了。
    /// </summary>
    public static RecordedCopyState ReadRecordedState(SqliteConnection connection, SqliteTransaction transaction, AccountId account, DraftsMailbox mailbox, RecordedCopy? record)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(mailbox);
        if (record is null)
        {
            return RecordedCopyState.None;
        }

        if (mailbox.IsLabel)
        {
            if (record.GmailMessageId is not { } gmail)
            {
                return RecordedCopyState.Unknown;
            }

            GmailMessageRow? message = GmailMessage(connection, transaction, account, mailbox, gmail);
            return message switch
            {
                null => RecordedCopyState.Unknown,
                { Orphaned: true } or { Draft: false } or { Labelled: false } => RecordedCopyState.Gone,
                _ => RecordedCopyState.Present,
            };
        }

        if (record.Folder is not { } folder)
        {
            return RecordedCopyState.Invalid;
        }

        List<(long Epoch, long UidNext, long SyncedMin)> checkpoints = connection.Query<(long, long, long)>(
            "SELECT uid_validity, uid_next, synced_min_uid FROM folder_sync WHERE folder_id = @folder",
            new { folder = folder.Value },
            transaction).AsList();
        if (checkpoints.Count == 0)
        {
            return RecordedCopyState.Unknown;
        }

        (long Epoch, long UidNext, long SyncedMin) synced = checkpoints[0];

        if (synced.Epoch != record.UidValidity)
        {
            return RecordedCopyState.Invalid;
        }

        if (PlacementExists(connection, transaction, folder, record.UidValidity, record.Uid))
        {
            return RecordedCopyState.Present;
        }

        return record.Uid >= synced.SyncedMin && record.Uid < synced.UidNext ? RecordedCopyState.Gone : RecordedCopyState.Unknown;
    }

    /// <summary>
    /// 記錄的副本仍在已確認狀態中（墓碑以它判斷刪除是否已被同步確認）：不使用標籤的帳號是那份副本還在，
    /// 使用標籤的帳號是那封郵件還存在而且帶著草稿標籤。
    /// </summary>
    public static bool IsRecordedCopyPresent(SqliteConnection connection, SqliteTransaction transaction, AccountId account, DraftsMailbox mailbox, RecordedCopy? record)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(mailbox);
        if (record is null)
        {
            return false;
        }

        if (mailbox.IsLabel)
        {
            return record.GmailMessageId is { } gmail
                && GmailMessage(connection, transaction, account, mailbox, gmail) is { Orphaned: false, Labelled: true };
        }

        return record.Folder is { } folder && PlacementExists(connection, transaction, folder, record.UidValidity, record.Uid);
    }

    /// <summary>
    /// 帳號下一個有時間性的同步工作的時間：撰寫檢視開著、等待 30 秒沒有新保存的上傳，失敗之後的重試，以及還在復原時間內的墓碑。
    /// 只算還沒到的時間；沒有時為 <see langword="null"/>。
    /// </summary>
    public static DateTimeOffset? ReadNextDueAt(SqliteConnection connection, SqliteTransaction transaction, AccountId account, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(connection);
        long? next = connection.ExecuteScalar<long?>(
            $"""
            SELECT min(due) FROM (
                SELECT updated_at + @quiet AS due FROM draft
                WHERE account_id = @account AND state = 'editing' AND pristine = 0 AND revision > synced_revision
                  AND remote_state IN ('local', 'synced') AND is_open = 1
                UNION ALL
                SELECT remote_next_attempt_at FROM draft WHERE account_id = @account AND remote_next_attempt_at IS NOT NULL
                UNION ALL
                SELECT discarded_at + @undo FROM draft
                WHERE account_id = @account AND state = 'discarded' AND remote_deleted_at IS NULL AND {DraftSql.HasServerCopy})
            WHERE due > @now
            """,
            new
            {
                account = account.Value,
                quiet = (long)DraftSyncRules.QuietPeriod.TotalMilliseconds,
                undo = (long)DraftStore.UndoWindow.TotalMilliseconds,
                now = now.ToUnixTimeMilliseconds(),
            },
            transaction);
        return next is { } at ? DateTimeOffset.FromUnixTimeMilliseconds(at) : null;
    }

    /// <summary>
    /// 帳號沒有草稿資料夾或伺服器不支援安全的草稿同步：還沒有伺服器副本、不是上傳中的編輯中草稿改為不支援（只保存在這台電腦）。
    /// </summary>
    /// <returns>改變的草稿數。</returns>
    public static int MarkUnsupported(IWriteTransaction transaction, AccountId account)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        List<long> changed = transaction.Query(
            """
            UPDATE draft SET remote_state = 'unsupported', remote_attempts = 0, remote_next_attempt_at = NULL,
                             remote_error_category = NULL, remote_error_reason = NULL
            WHERE account_id = @account AND state = 'editing' AND remote_state IN ('local', 'failed') AND remote_uid IS NULL
            RETURNING id
            """,
            r => r.GetInt64(0),
            ("@account", account.Value));
        RecordServer(transaction, changed);
        return changed.Count;
    }

    /// <summary>帳號具備草稿同步的條件了：不支援的草稿回到尚未上傳。</summary>
    /// <returns>改變的草稿數。</returns>
    public static int MarkSupported(IWriteTransaction transaction, AccountId account)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        List<long> changed = transaction.Query(
            "UPDATE draft SET remote_state = 'local' WHERE account_id = @account AND remote_state = 'unsupported' RETURNING id",
            r => r.GetInt64(0),
            ("@account", account.Value));
        RecordServer(transaction, changed);
        return changed.Count;
    }

    /// <summary>
    /// 開始上傳：草稿仍是編輯中、修訂仍是 <paramref name="revision"/>、可以上傳時改為上傳中並記下這次的修訂。
    /// 這一列寫入之後才送出 APPEND，所以當機或回覆遺失之後一定會先核對。
    /// </summary>
    /// <returns>開始了；草稿在讀取之後改變了時為否（下一次再試）。</returns>
    public static bool BeginUpload(IWriteTransaction transaction, DraftId draft, long revision)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        int updated = transaction.Execute(
            """
            UPDATE draft SET remote_state = 'uploading', uploading_revision = @revision
            WHERE id = @id AND state = 'editing' AND revision = @revision AND revision > synced_revision AND pristine = 0
              AND remote_state IN ('local', 'synced', 'failed')
            """,
            ("@revision", revision),
            ("@id", draft.Value));
        RecordServer(transaction, updated > 0 ? [draft.Value] : []);
        return updated > 0;
    }

    /// <summary>
    /// APPEND 成功：新副本記在等著這次上傳的那一列（草稿本身，或上傳期間接手原帳號副本的墓碑），已同步的修訂設為這次的修訂；
    /// 那一列原本記錄的上一份副本交給一份新的墓碑刪除。沒有任何一列在等時，新副本也交給墓碑刪除。
    /// </summary>
    public UploadBinding CompleteUpload(IWriteTransaction transaction, DraftId draft, AccountId account, string header, long revision, DraftRemoteCopy copy)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentException.ThrowIfNullOrEmpty(header);
        ArgumentNullException.ThrowIfNull(copy);
        if (ReadRow(transaction.Connection, transaction.Transaction, draft) is { IsUploading: true } row
            && row.Account == account && row.UploadingRevision == revision)
        {
            Bind(transaction, row, copy, revision);
            return UploadBinding.Draft;
        }

        long? heir = transaction.Int64OrNull(
            """
            SELECT id FROM draft
            WHERE account_id = @account AND header_message_id = @header AND remote_state = 'uploading' AND uploading_revision = @revision
            ORDER BY id LIMIT 1
            """,
            ("@account", account.Value),
            ("@header", header),
            ("@revision", revision));
        if (heir is { } tombstone && ReadRow(transaction.Connection, transaction.Transaction, new DraftId(tombstone)) is { } waiting)
        {
            Bind(transaction, waiting, copy, revision);
            return UploadBinding.Tombstone;
        }

        _drafts.InsertCopyTombstone(transaction, account, header, copy);
        return UploadBinding.Orphan;
    }

    /// <summary>
    /// APPEND 確定沒有執行（伺服器以 NO 回應、或組裝之前就失敗）：取消上傳中，回到上傳之前的狀態（有記錄的副本時是已同步）。
    /// </summary>
    /// <returns>草稿仍在上傳這個修訂而且改了。</returns>
    public static bool AbandonUpload(IWriteTransaction transaction, DraftId draft, long revision)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        int updated = transaction.Execute(
            """
            UPDATE draft SET remote_state = CASE WHEN remote_uid IS NULL THEN 'local' ELSE 'synced' END, uploading_revision = NULL
            WHERE id = @id AND remote_state = 'uploading' AND uploading_revision = @revision
            """,
            ("@id", draft.Value),
            ("@revision", revision));
        RecordServer(transaction, updated > 0 ? [draft.Value] : []);
        return updated > 0;
    }

    /// <summary>
    /// 上傳確定失敗（APPEND 被拒等）：記下原因，改為失敗，依失敗次數排定下一次嘗試（1、5、15 分鐘，之後每小時）。
    /// 記錄的上一份副本不變。
    /// </summary>
    /// <returns>草稿仍在上傳這個修訂而且改了。</returns>
    public bool FailUpload(IWriteTransaction transaction, DraftId draft, long revision, DraftSyncFailure failure)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(failure);
        if (ReadRow(transaction.Connection, transaction.Transaction, draft) is not { IsUploading: true } row || row.UploadingRevision != revision)
        {
            return false;
        }

        int attempts = row.Attempts + 1;
        transaction.Execute(
            """
            UPDATE draft SET remote_state = 'failed', uploading_revision = NULL, remote_attempts = @attempts, remote_next_attempt_at = @next,
                             remote_error_category = @category, remote_error_reason = @reason
            WHERE id = @id
            """,
            ("@attempts", attempts),
            ("@next", Now() + (long)DraftSyncRules.RetryDelay(attempts).TotalMilliseconds),
            ("@category", failure.Category),
            ("@reason", failure.Reason),
            ("@id", draft.Value));
        RecordServer(transaction, [draft.Value]);
        return true;
    }

    /// <summary>
    /// 核對一份上傳中的列（草稿或墓碑）：伺服器上找到這次修訂的副本時記下第一份（其餘的是重複的上傳，交給墓碑刪除），
    /// 沒有找到時回到上傳之前的狀態，之後依上傳的規則重新上傳。
    /// </summary>
    /// <param name="transaction">寫入交易。</param>
    /// <param name="row">上傳中的列。</param>
    /// <param name="revision">核對的修訂（上傳中的修訂）。</param>
    /// <param name="found">伺服器上 Message-ID 與修訂都相符的副本，依 UID。</param>
    /// <returns>那一列仍在上傳這個修訂、而且寫入了結果。</returns>
    public bool CompleteReconcile(IWriteTransaction transaction, DraftId row, long revision, IReadOnlyList<DraftRemoteCopy> found)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(found);
        if (ReadRow(transaction.Connection, transaction.Transaction, row) is not { IsUploading: true } current || current.UploadingRevision != revision)
        {
            return false;
        }

        if (found.Count == 0)
        {
            return AbandonUpload(transaction, row, revision);
        }

        Bind(transaction, current, found[0], revision);
        foreach (DraftRemoteCopy duplicate in found.Skip(1))
        {
            _drafts.InsertCopyTombstone(transaction, current.Account, current.Header, duplicate);
        }

        return true;
    }

    /// <summary>
    /// 清除伺服器副本的記錄（記錄的副本不見了而不能刪除本機草稿，或記錄已經失效）：改為尚未上傳、已同步的修訂歸零，之後重新上傳。
    /// 以記錄沒有改變為條件。
    /// </summary>
    /// <returns>草稿仍是編輯中、記錄沒有改變，而且清除了。</returns>
    public static bool ClearRecord(IWriteTransaction transaction, DraftId draft, RecordedCopy record)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(record);
        int updated = transaction.Execute(
            """
            UPDATE draft SET remote_folder_id = NULL, remote_uid_validity = NULL, remote_uid = NULL, remote_gm_msgid = NULL,
                             remote_state = 'local', synced_revision = 0, remote_attempts = 0, remote_next_attempt_at = NULL,
                             remote_error_category = NULL, remote_error_reason = NULL
            WHERE id = @id AND state = 'editing' AND remote_state IN ('synced', 'failed')
              AND remote_uid = @uid AND remote_uid_validity = @epoch AND remote_folder_id IS @folder AND remote_gm_msgid IS @gm
            """,
            ("@id", draft.Value),
            ("@uid", record.Uid),
            ("@epoch", record.UidValidity),
            ("@folder", record.Folder?.Value),
            ("@gm", record.GmailMessageId));
        RecordServer(transaction, updated > 0 ? [draft.Value] : []);
        return updated > 0;
    }

    /// <summary>其他用戶端刪除了這份草稿：刪除本機草稿、它的本機草稿郵件與附件。草稿必須仍是編輯中。</summary>
    /// <returns>刪除了。</returns>
    public bool DeleteDraft(IWriteTransaction transaction, DraftId draft)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return ReadRow(transaction.Connection, transaction.Transaction, draft) is { IsEditing: true } && _drafts.Delete(transaction, draft);
    }

    /// <summary>建立一份立即可以處理的墓碑，記錄要從伺服器刪除的一份副本。</summary>
    public DraftId TombstoneCopy(IWriteTransaction transaction, AccountId account, string header, DraftRemoteCopy copy) =>
        _drafts.InsertCopyTombstone(transaction, account, header, copy);

    /// <summary>墓碑負責的副本已在伺服器上刪除：記下時間、清除失敗；墓碑留到已確認狀態也看不到它們。</summary>
    /// <returns>墓碑仍存在。</returns>
    public bool RecordTombstoneDeleted(IWriteTransaction transaction, DraftId tombstone)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return transaction.Execute(
            """
            UPDATE draft SET remote_deleted_at = @now, remote_attempts = 0, remote_next_attempt_at = NULL,
                             remote_error_category = NULL, remote_error_reason = NULL
            WHERE id = @id AND state = 'discarded'
            """,
            ("@now", Now()),
            ("@id", tombstone.Value)) > 0;
    }

    /// <summary>
    /// 一個步驟失敗而狀態不變（刪除墓碑負責的副本、核對上傳中的副本、APPEND 成功之後的繫結）：記下原因，
    /// 依失敗次數排定下一次嘗試（1、5、15 分鐘，之後每小時）。
    /// </summary>
    /// <returns>那一列仍存在。</returns>
    public bool RecordFailure(IWriteTransaction transaction, DraftId row, DraftSyncFailure failure)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(failure);
        if (ReadRow(transaction.Connection, transaction.Transaction, row) is not { } current)
        {
            return false;
        }

        int attempts = current.Attempts + 1;
        transaction.Execute(
            """
            UPDATE draft SET remote_attempts = @attempts, remote_next_attempt_at = @next, remote_error_category = @category, remote_error_reason = @reason
            WHERE id = @id
            """,
            ("@attempts", attempts),
            ("@next", Now() + (long)DraftSyncRules.RetryDelay(attempts).TotalMilliseconds),
            ("@category", failure.Category),
            ("@reason", failure.Reason),
            ("@id", row.Value));
        return true;
    }

    /// <summary>
    /// 墓碑刪除過伺服器副本、而草稿資料夾之後同步過仍看得到它負責的副本（例如之後又出現了別人的副本）：清除刪除的時間，再刪除一次。
    /// </summary>
    /// <returns>墓碑仍存在。</returns>
    public static bool ResetTombstoneDeletion(IWriteTransaction transaction, DraftId tombstone)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return transaction.Execute("UPDATE draft SET remote_deleted_at = NULL WHERE id = @id AND state = 'discarded'", ("@id", tombstone.Value)) > 0;
    }

    /// <summary>墓碑的工作完成（伺服器上的副本已刪除而且同步確認了，或它沒有任何伺服器副本）：刪除墓碑與它的附件記錄。</summary>
    /// <returns>刪除了。</returns>
    public bool CompleteTombstone(IWriteTransaction transaction, DraftId tombstone)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return ReadRow(transaction.Connection, transaction.Transaction, tombstone) is { IsTombstone: true } && _drafts.Delete(transaction, tombstone);
    }

    /// <summary>
    /// 把新副本記在一列：原本記錄的另一份副本先交給墓碑刪除，已同步的修訂設為 <paramref name="revision"/>，清除失敗。
    /// </summary>
    private void Bind(IWriteTransaction transaction, DraftSyncRow row, DraftRemoteCopy copy, long revision)
    {
        if (row.Record is { } previous && !SameCopy(previous, copy) && previous.Folder is { } folder)
        {
            _drafts.InsertCopyTombstone(transaction, row.Account, row.Header, new DraftRemoteCopy(folder, previous.UidValidity, previous.Uid, previous.GmailMessageId));
        }

        transaction.Execute(
            """
            UPDATE draft SET remote_folder_id = @folder, remote_uid_validity = @epoch, remote_uid = @uid, remote_gm_msgid = @gm,
                             remote_state = 'synced', uploading_revision = NULL, synced_revision = min(@revision, revision),
                             remote_attempts = 0, remote_next_attempt_at = NULL, remote_error_category = NULL, remote_error_reason = NULL
            WHERE id = @id
            """,
            ("@folder", copy.Folder.Value),
            ("@epoch", copy.UidValidity),
            ("@uid", copy.Uid),
            ("@gm", copy.GmailMessageId),
            ("@revision", revision),
            ("@id", row.Id.Value));
        RecordServer(transaction, [row.Id.Value]);
    }

    private static bool SameCopy(RecordedCopy record, DraftRemoteCopy copy) =>
        copy.GmailMessageId is not null && record.GmailMessageId is not null
            ? string.Equals(copy.GmailMessageId, record.GmailMessageId, StringComparison.Ordinal)
            : record.Folder == copy.Folder && record.UidValidity == copy.UidValidity && record.Uid == copy.Uid;

    private static bool PlacementExists(SqliteConnection connection, SqliteTransaction transaction, FolderId folder, long epoch, long uid) =>
        connection.ExecuteScalar<long>(
            "SELECT EXISTS (SELECT 1 FROM placement WHERE folder_id = @folder AND uid_validity = @epoch AND uid = @uid)",
            new { folder = folder.Value, epoch, uid },
            transaction) != 0;

    private static GmailMessageRow? GmailMessage(SqliteConnection connection, SqliteTransaction transaction, AccountId account, DraftsMailbox mailbox, string gmail)
    {
        List<(long Orphaned, long Draft, long Labelled)> rows = connection.Query<(long, long, long)>(
            """
            SELECT m.orphaned_at IS NOT NULL, m.is_draft,
                   EXISTS (SELECT 1 FROM message_label l WHERE l.message_id = m.id AND l.label_id = @label)
            FROM message m WHERE m.account_id = @account AND m.identity_key = @key
            """,
            new { account = account.Value, key = "gm:" + gmail, label = mailbox.Collection.Value },
            transaction).AsList();
        return rows.Count > 0 ? new GmailMessageRow(rows[0].Orphaned != 0, rows[0].Draft != 0, rows[0].Labelled != 0) : null;
    }

    private static void RecordServer(IWriteTransaction transaction, IEnumerable<long> drafts)
    {
        DraftChangeLog log = DraftStore.Changes(transaction);
        foreach (long draft in drafts)
        {
            log.Record(draft, DraftChangeKinds.Server);
        }
    }

    private long Now() => _time.GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>使用標籤的帳號中一封郵件的已確認狀態：是否孤兒、是否草稿、是否帶草稿標籤。</summary>
    private sealed record GmailMessageRow(bool Orphaned, bool Draft, bool Labelled);

#pragma warning disable CA1812 // 由 Dapper 以反射建立
    private sealed class RowData
    {
        public long Id { get; init; }

        public long Account { get; init; }

        public string State { get; init; } = string.Empty;

        public string Header { get; init; } = string.Empty;

        public long Revision { get; init; }

        public long SyncedRevision { get; init; }

        public long Pristine { get; init; }

        public long IsOpen { get; init; }

        public long UpdatedAt { get; init; }

        public long? RemoteFolder { get; init; }

        public long? RemoteEpoch { get; init; }

        public long? RemoteUid { get; init; }

        public string? RemoteGmail { get; init; }

        public string RemoteState { get; init; } = string.Empty;

        public long? UploadingRevision { get; init; }

        public long Attempts { get; init; }

        public long? NextAttemptAt { get; init; }

        public long? DiscardedAt { get; init; }

        public long? RemoteDeletedAt { get; init; }

        public DraftSyncRow ToRow() => new()
        {
            Id = new DraftId(Id),
            Account = new AccountId(Account),
            State = State,
            Header = Header,
            Revision = Revision,
            SyncedRevision = SyncedRevision,
            Pristine = Pristine != 0,
            IsOpen = IsOpen != 0,
            UpdatedAt = UpdatedAt,
            Record = RemoteUid is { } uid && RemoteEpoch is { } epoch
                ? new RecordedCopy(RemoteFolder is { } folder ? new FolderId(folder) : null, epoch, uid, RemoteGmail)
                : null,
            RemoteState = RemoteState,
            UploadingRevision = UploadingRevision,
            Attempts = (int)Attempts,
            NextAttemptAt = NextAttemptAt,
            DiscardedAt = DiscardedAt,
            RemoteDeletedAt = RemoteDeletedAt,
        };
    }
#pragma warning restore CA1812
}
