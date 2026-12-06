using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;

namespace MailDesk.Infrastructure.Storage.Operations;

/// <summary>日誌中一個操作要伺服器做的事。</summary>
public enum OperationKind
{
    /// <summary>把目標副本的一個旗標設為目標值。</summary>
    SetFlag,

    /// <summary>讓目標郵件帶有或不帶有一個標籤。</summary>
    SetLabel,

    /// <summary>把目標副本移到另一個資料夾。</summary>
    Move,

    /// <summary>永久刪除目標副本。</summary>
    Expunge,

    /// <summary>刪除資料夾中 UID 不大於上界的副本。</summary>
    EmptyFolder,
}

/// <summary>操作的狀態。前三個套入投影，後三個不套入。</summary>
public enum OperationState
{
    /// <summary>尚未送出，或等待重試、相依的操作、帳號恢復連線。</summary>
    Pending,

    /// <summary>已經開始送出非冪等的命令，結果尚未寫入。</summary>
    Sending,

    /// <summary>搬移在伺服器上已完成，等待同步在目的資料夾看到新的副本。</summary>
    AwaitingDestination,

    /// <summary>效果已寫入已確認狀態。</summary>
    Done,

    /// <summary>需要使用者處理。</summary>
    Failed,

    /// <summary>被復原或放棄。</summary>
    Cancelled,
}

/// <summary>沒有 MOVE 的伺服器上，複製退回路徑完成到哪一步。</summary>
public enum MoveProgress
{
    /// <summary>已經複製到目的資料夾。</summary>
    Copied,

    /// <summary>已經複製並在來源標記刪除。</summary>
    Marked,
}

/// <summary>操作結束時一個目標的結果。</summary>
public enum TargetOutcome
{
    /// <summary>效果已經套用在伺服器上。</summary>
    Applied,

    /// <summary>目標副本已不存在，沒有送出任何命令。</summary>
    Skipped,

    /// <summary>這個目標失敗。</summary>
    Failed,
}

/// <summary>
/// 一次失敗的類別、原因與伺服器的回應碼。三者都是英文的識別字，不含位址、主旨與內文；
/// 類別與原因沿用帳號錯誤分類的名稱，操作才能和帳號的狀態用同一套詞彙，
/// 只有分類中沒有的情形另外命名（<see cref="OperationReasons"/>）。
/// </summary>
/// <param name="Category">錯誤的類別。</param>
/// <param name="Reason">原因。</param>
/// <param name="Code">伺服器的回應碼；沒有時為 <see langword="null"/>。</param>
public sealed record OperationFailure(string Category, string Reason, string? Code = null)
{
    /// <summary>以帳號錯誤分類的類別與一個原因組成。</summary>
    public static OperationFailure Of(MailErrorCategory category, string reason, string? code = null) =>
        new(category.ToString(), reason, code);

    /// <summary>以連線或協定分類出的錯誤組成。</summary>
    public static OperationFailure Of(MailError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new OperationFailure(error.Category.ToString(), error.Reason.ToString(), error.Diagnostic);
    }
}

/// <summary>帳號錯誤分類中沒有、只在郵件操作上出現的失敗原因。</summary>
public static class OperationReasons
{
    /// <summary>資料夾在伺服器上被重建：它的 UIDVALIDITY 不等於操作記錄的世代。</summary>
    public const string FolderRecreated = "FolderRecreated";

    /// <summary>命令的結果不明，而且資料夾已被重建，無法核對。</summary>
    public const string UnknownResultAfterFolderRecreated = "UnknownResultAfterFolderRecreated";

    /// <summary>資料夾唯讀或沒有權限。</summary>
    public const string FolderReadOnly = "FolderReadOnly";

    /// <summary>信箱空間不足。</summary>
    public const string OverQuota = "OverQuota";

    /// <summary>伺服器沒有安全完成這個操作所需的擴充。</summary>
    public const string NotSupported = "NotSupported";
}

/// <summary>搬移在目的資料夾繫結到的一份副本。</summary>
/// <param name="Epoch">目的資料夾的世代。</param>
/// <param name="Uid">UID。</param>
public readonly record struct BoundCopy(long Epoch, long Uid);

/// <summary>日誌中一個操作的一個目標。</summary>
public sealed record LoggedTarget
{
    /// <summary>目標的識別碼；狀態轉換以它指稱目標。</summary>
    public required long Id { get; init; }

    /// <summary>目標的郵件。</summary>
    public required MessageId Message { get; init; }

    /// <summary>目標副本的 UID；目標是待定副本、還沒繫結時為 <see langword="null"/>。</summary>
    public long? Uid { get; init; }

    /// <summary>建立時投影後的值：設定旗標是這份副本原本的旗標值，設定標籤是郵件原本是否帶有該標籤。</summary>
    public bool? Previous { get; init; }

    /// <summary>使用標籤的帳號把郵件搬移到垃圾桶或垃圾郵件時，郵件原本的標籤；其他情形為 <see langword="null"/>。</summary>
    public IReadOnlyList<FolderId>? PreviousLabels { get; init; }

    /// <summary>結束時的結果；尚未結束時為 <see langword="null"/>。</summary>
    public TargetOutcome? Outcome { get; init; }

    /// <summary>搬移在目的地繫結到的副本；其他情形或尚未繫結時為 <see langword="null"/>。</summary>
    public BoundCopy? Bound { get; init; }
}

/// <summary>日誌中的一個操作與它的目標。</summary>
public sealed record LoggedOperation
{
    /// <summary>識別碼。同一封郵件的操作依它的順序執行。</summary>
    public required long Id { get; init; }

    public required AccountId Account { get; init; }

    /// <summary>所屬批次。</summary>
    public required long Batch { get; init; }

    public required OperationKind Kind { get; init; }

    public required OperationState State { get; init; }

    /// <summary>執行命令的資料夾；操作結束而集合已被刪除時為 <see langword="null"/>。</summary>
    public FolderId? Folder { get; init; }

    /// <summary>目標所在的世代；目標是待定副本、還沒繫結時為 <see langword="null"/>。</summary>
    public long? Epoch { get; init; }

    /// <summary>設定旗標的旗標。</summary>
    public MailFlagKind? Flag { get; init; }

    /// <summary>設定旗標與設定標籤的目標值。</summary>
    public bool? Value { get; init; }

    /// <summary>設定標籤的標籤。</summary>
    public FolderId? Label { get; init; }

    /// <summary>搬移的目的資料夾。</summary>
    public FolderId? Destination { get; init; }

    /// <summary>清空資料夾的上界。</summary>
    public long? ThroughUid { get; init; }

    /// <summary>目標是待定副本時，產生它的搬移。</summary>
    public long? DependsOn { get; init; }

    /// <summary>核對用：送出搬移之前目的資料夾的 UIDNEXT。</summary>
    public long? DestinationUidNext { get; init; }

    /// <summary>沒有 MOVE 時複製退回路徑的進度。</summary>
    public MoveProgress? Progress { get; init; }

    /// <summary>已經嘗試的次數。</summary>
    public int Attempts { get; init; }

    /// <summary>下次可以嘗試的時間；沒有退避時為 <see langword="null"/>。</summary>
    public DateTimeOffset? NextAttemptAt { get; init; }

    /// <summary>最後一次的錯誤。</summary>
    public OperationFailure? Error { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>結束的時間；尚未結束時為 <see langword="null"/>。</summary>
    public DateTimeOffset? FinishedAt { get; init; }

    /// <summary>目標，依識別碼排序。</summary>
    public IReadOnlyList<LoggedTarget> Targets { get; init; } = [];
}

/// <summary>日誌中的一個批次與它的操作。</summary>
/// <param name="Id">識別碼。</param>
/// <param name="Action">產生批次的動作名稱，供介面說明。</param>
/// <param name="ThreadCount">動作處理的討論串數。</param>
/// <param name="Source">來源。</param>
/// <param name="CreatedAt">建立時間。</param>
/// <param name="Operations">操作，依識別碼排序。</param>
public sealed record LoggedBatch(
    long Id,
    string Action,
    int ThreadCount,
    OperationSource Source,
    DateTimeOffset CreatedAt,
    IReadOnlyList<LoggedOperation> Operations)
{
    /// <summary>來源是規則時，規則在寫入當時的名稱；其他來源為 <see langword="null"/>。</summary>
    public string? RuleName { get; init; }
}
