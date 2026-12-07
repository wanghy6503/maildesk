using MailDesk.Core.Operations;

namespace MailDesk.Infrastructure.Storage.Operations;

/// <summary>操作日誌中的列舉值名稱，以及讀取列的共用輔助方法。</summary>
internal static class OperationSql
{
    public const string SetFlag = "set_flag";
    public const string SetLabel = "set_label";
    public const string Move = "move";
    public const string Expunge = "expunge";
    public const string EmptyFolder = "empty_folder";

    public const string Pending = "pending";
    public const string Sending = "sending";
    public const string AwaitingDestination = "awaiting_destination";
    public const string Done = "done";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";

    public const string Applied = "applied";
    public const string Skipped = "skipped";
    public const string FailedOutcome = "failed";

    public const string Seen = "seen";
    public const string Flagged = "flagged";
    public const string Answered = "answered";
    public const string Forwarded = "forwarded";

    public const string Copied = "copied";
    public const string Marked = "marked";

    /// <summary>套入投影的狀態，直接寫進 SQL 的 <c>IN</c> 子句。</summary>
    public const string Unfinished = "('pending', 'sending', 'awaiting_destination')";

    /// <summary>擋住同一封郵件之後的操作的狀態：尚未結束的，加上需要使用者處理的。</summary>
    public const string UnfinishedOrFailed = "('pending', 'sending', 'awaiting_destination', 'failed')";

    public static string Name(OperationKind kind) => kind switch
    {
        OperationKind.SetFlag => SetFlag,
        OperationKind.SetLabel => SetLabel,
        OperationKind.Move => Move,
        OperationKind.Expunge => Expunge,
        OperationKind.EmptyFolder => EmptyFolder,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    public static OperationKind Kind(string name) => name switch
    {
        SetFlag => OperationKind.SetFlag,
        SetLabel => OperationKind.SetLabel,
        Move => OperationKind.Move,
        Expunge => OperationKind.Expunge,
        EmptyFolder => OperationKind.EmptyFolder,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    public static string Name(OperationState state) => state switch
    {
        OperationState.Pending => Pending,
        OperationState.Sending => Sending,
        OperationState.AwaitingDestination => AwaitingDestination,
        OperationState.Done => Done,
        OperationState.Failed => Failed,
        OperationState.Cancelled => Cancelled,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
    };

    public static OperationState State(string name) => name switch
    {
        Pending => OperationState.Pending,
        Sending => OperationState.Sending,
        AwaitingDestination => OperationState.AwaitingDestination,
        Done => OperationState.Done,
        Failed => OperationState.Failed,
        Cancelled => OperationState.Cancelled,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    public static string Name(TargetOutcome outcome) => outcome switch
    {
        TargetOutcome.Applied => Applied,
        TargetOutcome.Skipped => Skipped,
        TargetOutcome.Failed => FailedOutcome,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null),
    };

    public static TargetOutcome Outcome(string name) => name switch
    {
        Applied => TargetOutcome.Applied,
        Skipped => TargetOutcome.Skipped,
        FailedOutcome => TargetOutcome.Failed,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    public static string Name(MailFlagKind flag) => flag switch
    {
        MailFlagKind.Seen => Seen,
        MailFlagKind.Flagged => Flagged,
        MailFlagKind.Answered => Answered,
        MailFlagKind.Forwarded => Forwarded,
        _ => throw new ArgumentOutOfRangeException(nameof(flag), flag, null),
    };

    public static MailFlagKind Flag(string name) => name switch
    {
        Seen => MailFlagKind.Seen,
        Flagged => MailFlagKind.Flagged,
        Answered => MailFlagKind.Answered,
        Forwarded => MailFlagKind.Forwarded,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    public static string Name(MoveProgress progress) => progress switch
    {
        MoveProgress.Copied => Copied,
        MoveProgress.Marked => Marked,
        _ => throw new ArgumentOutOfRangeException(nameof(progress), progress, null),
    };

    public static MoveProgress Progress(string name) => name switch
    {
        Copied => MoveProgress.Copied,
        Marked => MoveProgress.Marked,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    /// <summary>
    /// 批次的來源欄位的值。規則的批次寫成 <c>automatic</c> 加上規則的名稱（<c>rule_name</c>）：來源欄位的檢查條件
    /// 不重建資料表就無法放寬，而重建被操作參照的資料表會串聯刪除操作，所以以名稱欄位區分。
    /// 新郵件通知上的動作寫成 <c>user</c>：它就是使用者下的命令，只是從通知按下的。
    /// </summary>
    public static string Name(OperationSource source) => source switch
    {
        OperationSource.User or OperationSource.Notification => "user",
        OperationSource.Automatic or OperationSource.Rule => "automatic",
        OperationSource.Undo => "undo",
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, null),
    };

    /// <summary>由來源欄位與規則名稱欄位讀回批次的來源。</summary>
    public static OperationSource Source(string name, string? ruleName) => name switch
    {
        "user" => OperationSource.User,
        "automatic" => ruleName is null ? OperationSource.Automatic : OperationSource.Rule,
        "undo" => OperationSource.Undo,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    /// <summary>旗標在副本旗標欄位中的位元。</summary>
    public static long Bit(MailFlagKind flag) => flag switch
    {
        MailFlagKind.Seen => 1,
        MailFlagKind.Flagged => 2,
        MailFlagKind.Answered => 8,
        MailFlagKind.Forwarded => 16,
        _ => throw new ArgumentOutOfRangeException(nameof(flag), flag, null),
    };

    /// <summary>旗標名稱在副本旗標欄位中的位元；不認得的名稱沒有位元。</summary>
    public static long Bit(string flag) => flag switch
    {
        Seen => 1,
        Flagged => 2,
        Answered => 8,
        Forwarded => 16,
        _ => 0,
    };
}
