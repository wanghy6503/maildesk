using System.Text.Json;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Storage.Operations;

/// <summary>日誌的資料列與讀取模型之間的對應。寫入端與唯讀端共用，兩邊讀到的欄位與順序因此相同。</summary>
internal static class OperationRows
{
    public const string OperationColumns =
        "o.id, o.account_id, o.batch_id, o.kind, o.state, o.folder_id, o.uid_validity, o.flag, o.value, o.label_id,"
        + " o.destination_id, o.through_uid, o.depends_on, o.destination_uid_next, o.progress, o.attempts, o.next_attempt_at,"
        + " o.error_category, o.error_reason, o.error_code, o.created_at, o.finished_at";

    public const string TargetColumns =
        "t.id, t.operation_id, t.message_id, t.uid, t.previous, t.previous_labels, t.outcome, t.result_uid_validity, t.result_uid";

    public const string BatchColumns = "b.id, b.action, b.thread_count, b.source, b.created_at, b.rule_name";

    /// <summary>可以執行的操作（6.9 的條件）的識別碼，依建立的順序。</summary>
    public const string RunnableIdsSql =
        $"""
        SELECT o.id FROM operation o
        WHERE o.account_id = @account AND o.state = '{OperationSql.Pending}'
          AND (o.next_attempt_at IS NULL OR o.next_attempt_at <= @now)
          AND (o.depends_on IS NULL OR EXISTS (SELECT 1 FROM operation d WHERE d.id = o.depends_on AND d.state = '{OperationSql.Done}'))
          AND NOT EXISTS (
              SELECT 1 FROM operation_target t
              JOIN operation_target e ON e.message_id = t.message_id
              JOIN operation p ON p.id = e.operation_id
              WHERE t.operation_id = o.id AND p.id < o.id AND p.state IN {OperationSql.UnfinishedOrFailed})
        ORDER BY o.id
        """;

    public static LoggedOperation ReadOperation(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0),
        Account = new AccountId(r.GetInt64(1)),
        Batch = r.GetInt64(2),
        Kind = OperationSql.Kind(r.GetString(3)),
        State = OperationSql.State(r.GetString(4)),
        Folder = Folder(r, 5),
        Epoch = r.Int64OrNull(6),
        Flag = r.StringOrNull(7) is { } flag ? OperationSql.Flag(flag) : null,
        Value = r.Int64OrNull(8) is { } value ? value != 0 : null,
        Label = Folder(r, 9),
        Destination = Folder(r, 10),
        ThroughUid = r.Int64OrNull(11),
        DependsOn = r.Int64OrNull(12),
        DestinationUidNext = r.Int64OrNull(13),
        Progress = r.StringOrNull(14) is { } progress ? OperationSql.Progress(progress) : null,
        Attempts = (int)r.GetInt64(15),
        NextAttemptAt = Time(r, 16),
        Error = r.StringOrNull(18) is { } reason ? new OperationFailure(r.StringOrNull(17) ?? string.Empty, reason, r.StringOrNull(19)) : null,
        CreatedAt = Time(r, 20)!.Value,
        FinishedAt = Time(r, 21),
    };

    public static (long Operation, LoggedTarget Target) ReadTarget(SqliteDataReader r) => (
        r.GetInt64(1),
        new LoggedTarget
        {
            Id = r.GetInt64(0),
            Message = new MessageId(r.GetInt64(2)),
            Uid = r.Int64OrNull(3),
            Previous = r.Int64OrNull(4) is { } previous ? previous != 0 : null,
            PreviousLabels = Labels(r.StringOrNull(5)),
            Outcome = r.StringOrNull(6) is { } outcome ? OperationSql.Outcome(outcome) : null,
            Bound = r.Int64OrNull(7) is { } epoch && r.Int64OrNull(8) is { } uid ? new BoundCopy(epoch, uid) : null,
        });

    public static LoggedBatch ReadBatch(SqliteDataReader r, IReadOnlyList<LoggedOperation> operations) => new(
        r.GetInt64(0),
        r.GetString(1),
        (int)r.GetInt64(2),
        OperationSql.Source(r.GetString(3), r.StringOrNull(5)),
        DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(4)),
        operations)
    {
        RuleName = r.StringOrNull(5),
    };

    /// <summary>把讀到的目標接到它們的操作上，並依操作原本的順序傳回。</summary>
    public static List<LoggedOperation> Attach(List<LoggedOperation> operations, IEnumerable<(long Operation, LoggedTarget Target)> targets)
    {
        ILookup<long, LoggedTarget> byOperation = targets.ToLookup(t => t.Operation, t => t.Target);
        return [.. operations.Select(o => o with { Targets = [.. byOperation[o.Id]] })];
    }

    /// <summary>集合識別碼的 JSON 陣列。</summary>
    public static string Json(IEnumerable<FolderId> labels) => MailSql.JsonArray(labels.Select(l => l.Value));

    private static FolderId? Folder(SqliteDataReader r, int ordinal) => r.Int64OrNull(ordinal) is { } id ? new FolderId(id) : null;

    private static DateTimeOffset? Time(SqliteDataReader r, int ordinal) =>
        r.Int64OrNull(ordinal) is { } value ? DateTimeOffset.FromUnixTimeMilliseconds(value) : null;

    private static IReadOnlyList<FolderId>? Labels(string? json) =>
        json is null ? null : [.. JsonSerializer.Deserialize<long[]>(json)!.Select(id => new FolderId(id))];
}
