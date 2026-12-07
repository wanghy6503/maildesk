using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Storage.Operations;

/// <summary>一封郵件投影後的有效副本與有效標籤。</summary>
internal sealed class ProjectedMessage
{
    /// <summary>沒有任何副本、標籤與目標的郵件；共用的實例，只能讀取。</summary>
    public static readonly ProjectedMessage Empty = new();

    public List<PlacementFacts> Copies { get; } = [];

    public HashSet<long> Labels { get; } = [];
}

/// <summary>
/// 從資料庫讀出已確認的副本與標籤指派，套上未結束的操作，得到每封郵件的有效副本與有效標籤。
/// 一批郵件（或一批討論串中的每封存在的郵件）各以三個查詢讀出，不在迴圈中逐封查詢。
/// </summary>
internal static class OperationProjectionReader
{
    private const string CopiesByMessage =
        "SELECT p.message_id, p.folder_id, f.role, p.flags, p.uid_validity, p.uid"
        + " FROM placement p JOIN folder f ON f.id = p.folder_id"
        + " WHERE p.message_id IN (SELECT value FROM json_each(@ids))";

    private const string CopiesByThread =
        "SELECT p.message_id, p.folder_id, f.role, p.flags, p.uid_validity, p.uid"
        + " FROM message m JOIN placement p ON p.message_id = m.id JOIN folder f ON f.id = p.folder_id"
        + " WHERE m.thread_id IN (SELECT value FROM json_each(@ids)) AND m.orphaned_at IS NULL";

    private const string LabelsByMessage =
        "SELECT message_id, label_id FROM message_label WHERE message_id IN (SELECT value FROM json_each(@ids))";

    private const string LabelsByThread =
        "SELECT ml.message_id, ml.label_id FROM message m JOIN message_label ml ON ml.message_id = m.id"
        + " WHERE m.thread_id IN (SELECT value FROM json_each(@ids)) AND m.orphaned_at IS NULL";

    private const string TargetColumns =
        "SELECT t.message_id, o.id, o.kind, o.folder_id, o.uid_validity, t.uid, o.flag, o.value, o.label_id, o.destination_id, d.role, o.depends_on"
        + " FROM operation_target t JOIN operation o ON o.id = t.operation_id LEFT JOIN folder d ON d.id = o.destination_id";

    private const string TargetsByMessage =
        TargetColumns
        + " WHERE t.message_id IN (SELECT value FROM json_each(@ids)) AND o.state IN " + OperationSql.Unfinished
        + " ORDER BY o.id, t.id";

    private const string TargetsByThread =
        TargetColumns + " JOIN message m ON m.id = t.message_id"
        + " WHERE m.thread_id IN (SELECT value FROM json_each(@ids)) AND m.orphaned_at IS NULL AND o.state IN " + OperationSql.Unfinished
        + " ORDER BY o.id, t.id";

    /// <summary>投影這些郵件。沒有任何副本、標籤與目標的郵件不在結果中。</summary>
    public static Dictionary<long, ProjectedMessage> ForMessages(IWriteTransaction transaction, (string Name, object? Value) ids) =>
        Read(new WriteQuery(transaction), ids, CopiesByMessage, LabelsByMessage, TargetsByMessage);

    /// <summary>投影這些討論串中每封存在的郵件。</summary>
    public static Dictionary<long, ProjectedMessage> ForThreads(IWriteTransaction transaction, (string Name, object? Value) ids) =>
        Read(new WriteQuery(transaction), ids, CopiesByThread, LabelsByThread, TargetsByThread);

    /// <summary>在唯讀的交易中投影這些討論串中每封存在的郵件。</summary>
    public static Dictionary<long, ProjectedMessage> ForThreads(SqliteConnection connection, SqliteTransaction transaction, (string Name, object? Value) ids) =>
        Read(new ReadQuery(connection, transaction), ids, CopiesByThread, LabelsByThread, TargetsByThread);

    /// <summary>角色是草稿的集合；郵件帶有其中任何一個標籤時是草稿。</summary>
    public static HashSet<long> DraftLabels(IWriteTransaction transaction) =>
        [.. transaction.Query("SELECT id FROM folder WHERE role = 'drafts'", r => r.GetInt64(0))];

    private static Dictionary<long, ProjectedMessage> Read(
        IProjectionQuery query,
        (string Name, object? Value) ids,
        string copiesSql,
        string labelsSql,
        string targetsSql)
    {
        var projected = new Dictionary<long, ProjectedMessage>();

        // 本機封存的副本沒有世代與 UID，讀成 0：任何操作的目標都比對不到它，它仍然決定旗標與成員關係
        foreach ((long message, PlacementFacts copy) in query.Query(
            copiesSql,
            r => (r.GetInt64(0), new PlacementFacts(r.GetInt64(1), r.GetString(2), r.GetInt64(3), r.Int64OrNull(4) ?? 0, r.Int64OrNull(5) ?? 0, PendingFrom: 0)),
            ids))
        {
            Of(projected, message).Copies.Add(copy);
        }

        foreach ((long message, long label) in query.Query(labelsSql, r => (r.GetInt64(0), r.GetInt64(1)), ids))
        {
            Of(projected, message).Labels.Add(label);
        }

        // 同一封郵件的目標已依操作的識別碼排序，所以按讀到的順序分組就是套用的順序
        var targets = new Dictionary<long, List<ProjectedTarget>>();
        foreach ((long message, ProjectedTarget target) in query.Query(targetsSql, ReadTarget, ids))
        {
            if (!targets.TryGetValue(message, out List<ProjectedTarget>? list))
            {
                targets[message] = list = [];
            }

            list.Add(target);
        }

        foreach ((long message, List<ProjectedTarget> list) in targets)
        {
            ProjectedMessage state = Of(projected, message);
            OperationProjection.Apply(state.Copies, state.Labels, list);
        }

        return projected;
    }

    private static (long Message, ProjectedTarget Target) ReadTarget(SqliteDataReader r) => (
        r.GetInt64(0),
        new ProjectedTarget(
            Operation: r.GetInt64(1),
            Kind: r.GetString(2),
            Folder: r.Int64OrNull(3) ?? 0,
            Epoch: r.Int64OrNull(4),
            Uid: r.Int64OrNull(5),
            Flag: r.StringOrNull(6),
            Value: (r.Int64OrNull(7) ?? 0) != 0,
            Label: r.Int64OrNull(8) ?? 0,
            Destination: r.Int64OrNull(9) ?? 0,
            DestinationRole: r.StringOrNull(10) ?? string.Empty,
            DependsOn: r.Int64OrNull(11) ?? 0));

    private static ProjectedMessage Of(Dictionary<long, ProjectedMessage> projected, long message)
    {
        if (!projected.TryGetValue(message, out ProjectedMessage? state))
        {
            projected[message] = state = new ProjectedMessage();
        }

        return state;
    }
}

/// <summary>投影讀取用的查詢，寫入交易與唯讀交易各有一個實作，兩邊的 SQL 因此只有一份。</summary>
internal interface IProjectionQuery
{
    List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, (string Name, object? Value) parameter);
}

internal readonly struct WriteQuery(IWriteTransaction transaction) : IProjectionQuery
{
    public List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, (string Name, object? Value) parameter) =>
        transaction.Query(sql, map, parameter);
}

internal readonly struct ReadQuery(SqliteConnection connection, SqliteTransaction transaction) : IProjectionQuery
{
    public List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, (string Name, object? Value) parameter)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // 只有投影讀取中的常數 SQL，值一律以參數傳遞
        command.CommandText = sql;
#pragma warning restore CA2100
        command.Parameters.AddWithValue(parameter.Name, parameter.Value ?? DBNull.Value);
        using SqliteDataReader reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
        {
            rows.Add(map(reader));
        }

        return rows;
    }
}
