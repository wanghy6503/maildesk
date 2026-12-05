using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Storage.Drafts.Sync;

/// <summary>
/// 一個帳號的草稿資料夾：伺服器上要附加與刪除草稿副本的信箱，以及同步寫入那些副本已確認狀態的資料夾。
/// </summary>
/// <param name="Collection">草稿角色的集合（不使用標籤的帳號是資料夾，使用標籤的帳號是標籤）。</param>
/// <param name="Path">它在伺服器上的完整路徑；附加、搜尋與刪除都在這個信箱。</param>
/// <param name="IsLabel">帳號使用標籤：郵件以 X-GM-MSGID 識別，副本的已確認狀態在所有郵件、以草稿標籤表示。</param>
/// <param name="ConfirmedFolder">副本的已確認狀態所在的被同步的資料夾：不使用標籤的帳號就是草稿資料夾，使用標籤的帳號是所有郵件。</param>
public sealed record DraftsMailbox(FolderId Collection, string Path, bool IsLabel, FolderId ConfirmedFolder);

/// <summary>草稿記錄的伺服器副本。</summary>
/// <param name="Folder">所在的信箱；信箱已被刪除時為 <see langword="null"/>（記錄因此失效）。</param>
/// <param name="UidValidity">信箱的世代。</param>
/// <param name="Uid">UID。</param>
/// <param name="GmailMessageId">使用標籤的帳號的 X-GM-MSGID（十進位）；其他帳號為 <see langword="null"/>。</param>
public sealed record RecordedCopy(FolderId? Folder, long UidValidity, long Uid, string? GmailMessageId);

/// <summary>一份草稿（包括墓碑）與伺服器同步有關的欄位，在一個讀取或寫入交易中讀出。</summary>
public sealed record DraftSyncRow
{
    public required DraftId Id { get; init; }

    public required AccountId Account { get; init; }

    /// <summary>狀態：editing、discarded（墓碑）或 submitted。</summary>
    public required string State { get; init; }

    /// <summary>Message-ID（正規化，不含角括號）。</summary>
    public required string Header { get; init; }

    public required long Revision { get; init; }

    public required long SyncedRevision { get; init; }

    public required bool Pristine { get; init; }

    public required bool IsOpen { get; init; }

    /// <summary>最後保存的時間（Unix 毫秒）。</summary>
    public required long UpdatedAt { get; init; }

    /// <summary>記錄的伺服器副本；沒有時為 <see langword="null"/>。</summary>
    public RecordedCopy? Record { get; init; }

    /// <summary>local、uploading、synced、unsupported 或 failed。</summary>
    public required string RemoteState { get; init; }

    /// <summary>上傳中的修訂；不是上傳中時為 <see langword="null"/>。</summary>
    public long? UploadingRevision { get; init; }

    public int Attempts { get; init; }

    /// <summary>失敗之後下一次嘗試的時間（Unix 毫秒）。</summary>
    public long? NextAttemptAt { get; init; }

    /// <summary>捨棄的時間（Unix 毫秒）；只有墓碑有。</summary>
    public long? DiscardedAt { get; init; }

    /// <summary>墓碑負責的副本已在伺服器上刪除的時間（Unix 毫秒）；還沒刪除時為 <see langword="null"/>。</summary>
    public long? RemoteDeletedAt { get; init; }

    public bool IsEditing => State == DraftSql.Editing;

    public bool IsTombstone => State == DraftSql.Discarded;

    public bool IsUploading => RemoteState == DraftSyncSql.Uploading;

    /// <summary>修訂等於已同步的修訂（伺服器上記錄的副本就是目前的內容）。</summary>
    public bool IsSynced => Revision == SyncedRevision && Record is not null && RemoteState == DraftSyncSql.Synced;

    /// <summary>與 <see cref="DraftSql.HasServerCopy"/> 相同的條件：可能在伺服器上有副本。</summary>
    public bool HasServerCopy => Record is not null || RemoteState is DraftSyncSql.Uploading or DraftSyncSql.Synced;
}

/// <summary>
/// 已確認狀態中伺服器草稿資料夾的一份草稿副本：同步寫入的郵件、它在副本所在資料夾的世代與 UID。
/// </summary>
/// <param name="Message">郵件。</param>
/// <param name="Folder">副本所在的被同步的資料夾。</param>
/// <param name="UidValidity">世代。</param>
/// <param name="Uid">UID。</param>
/// <param name="GmailMessageId">使用標籤的帳號的 X-GM-MSGID（十進位）；其他帳號為 <see langword="null"/>。</param>
/// <param name="ReceivedAt">收信時間（Unix 毫秒）；多份別人的副本時最新的一份被採用。</param>
public sealed record ServerDraftCopy(MessageId Message, FolderId Folder, long UidValidity, long Uid, string? GmailMessageId, long ReceivedAt)
{
    /// <summary>這份副本就是 <paramref name="record"/> 記錄的那一份。</summary>
    public bool IsRecordedBy(RecordedCopy? record) =>
        record is not null
        && (GmailMessageId is not null
            ? string.Equals(record.GmailMessageId, GmailMessageId, StringComparison.Ordinal)
            : record.Folder == Folder && record.UidValidity == UidValidity && record.Uid == Uid);

    /// <summary>以這份副本作為草稿記錄的伺服器副本。</summary>
    public DraftRemoteCopy ToRemoteCopy() => new(Folder, UidValidity, Uid, GmailMessageId);
}

/// <summary>記錄的副本在已確認狀態中的情形。</summary>
public enum RecordedCopyState
{
    /// <summary>沒有記錄任何副本。</summary>
    None,

    /// <summary>副本在已確認狀態中。</summary>
    Present,

    /// <summary>
    /// 還不知道：副本的 UID 不在已同步的範圍中（例如剛上傳、同步還沒看到），或使用標籤的帳號還沒看過這封郵件。
    /// </summary>
    Unknown,

    /// <summary>同步已經涵蓋它、而它不在了（其他用戶端刪除或移走了它），資料夾的世代沒有改變。</summary>
    Gone,

    /// <summary>記錄已經失效：資料夾的世代改變了，或資料夾已被刪除。</summary>
    Invalid,
}

/// <summary>一個上傳完成或核對找到的副本。</summary>
/// <param name="UidValidity">信箱的世代（APPENDUID 回報的）。</param>
/// <param name="Uid">UID。</param>
/// <param name="GmailMessageId">使用標籤的帳號的 X-GM-MSGID（十進位）；其他帳號為 <see langword="null"/>。</param>
public sealed record UploadedCopy(long UidValidity, long Uid, string? GmailMessageId);

/// <summary>草稿同步記錄的失敗：錯誤類別與原因的名稱。</summary>
/// <param name="Category">錯誤類別。</param>
/// <param name="Reason">原因。</param>
public sealed record DraftSyncFailure(string Category, string Reason);

/// <summary>草稿資料表中伺服器同步狀態的名稱。</summary>
internal static class DraftSyncSql
{
    public const string Local = "local";
    public const string Uploading = "uploading";
    public const string Synced = "synced";
    public const string Unsupported = "unsupported";
    public const string Failed = "failed";
}
