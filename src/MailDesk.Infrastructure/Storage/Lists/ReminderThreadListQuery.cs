using MailDesk.Core.Mailbox;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Storage.Lists;

/// <summary>
/// 「提醒」檢視的即時查詢：帳號範圍內有等待中或已觸發的提醒、而且可見（在帳號的所有郵件檢視集合中）的討論串，
/// 依期限由早到晚、相同時依討論串識別碼由小到大排列；已觸發的提醒期限都已過去，因此排在最上方。
/// 清單項目的時間（<see cref="ThreadSummary.LastActivity"/>）是期限，未讀與篩選取自所有郵件檢視集合中的成員關係。
/// </summary>
/// <remarks>
/// 解析出的集合是範圍內各帳號的所有郵件檢視集合：提醒改變時寫入的變更集帶有討論串所屬的集合，
/// 所以一般檢視的相關判斷與重新查詢照樣適用。界線是最後載入之項目的（喚回時間、識別碼）；因為順序是由小到大，
/// 「界線之後」是比界線大的鍵，<see cref="ThreadSortKey.Top"/> 表示從清單的開頭讀取。
/// </remarks>
internal sealed class ReminderThreadListQuery : ThreadListQuery
{
    private const string Select =
        "SELECT tf.thread_id, r.due_at, tf.unread_count FROM reminder r"
        + " JOIN thread_folder tf ON tf.thread_id = r.thread_id AND tf.folder_id = @folder"
        + " WHERE r.state IN ('pending', 'fired')" + ThreadListReader.FilterSql;

    /// <summary>一個所有郵件檢視集合中排在界線之後的討論串（<c>@top</c> 為 1 時從開頭），依清單順序，最多 <c>@limit</c> 列。</summary>
    private const string AfterSql =
        Select + " AND (@top = 1 OR (r.due_at, r.thread_id) > (@due, @thread)) ORDER BY r.due_at, r.thread_id LIMIT @limit";

    /// <summary>一個所有郵件檢視集合中排在界線之前或正在界線上的討論串，依清單順序。</summary>
    private const string UpToSql =
        Select + " AND (r.due_at, r.thread_id) <= (@due, @thread) ORDER BY r.due_at, r.thread_id";

    private readonly IStorageReader _reader;

    public ReminderThreadListQuery(IStorageReader reader, IChangeSetFeed changes, TimeProvider timeProvider, ILogger logger, MailboxView view, long generation)
        : base(reader, changes, timeProvider, logger, view, generation)
    {
        _reader = reader;
    }

    private protected override Task<ThreadListRead> ReadPageAsync(ThreadSortKey after, int count, bool first, CancellationToken cancellationToken) =>
        _reader.ReadAsync((connection, transaction) => ReadPage(connection, transaction, View, after, count), cancellationToken);

    private protected override Task<ThreadListRead> ReadRangeAsync(ThreadSortKey? boundary, int count) =>
        _reader.ReadAsync((connection, transaction) => boundary is { } key
            ? ReadRange(connection, transaction, View, key)
            : ReadPage(connection, transaction, View, ThreadSortKey.Top, count));

    private static ThreadListRead ReadPage(SqliteConnection connection, SqliteTransaction transaction, MailboxView view, ThreadSortKey after, int count)
    {
        HashSet<long> collections = ThreadListReader.ResolveCollections(connection, transaction, view);
        var rows = new List<ThreadListReader.Membership>();
        using (SqliteCommand command = Command(connection, transaction, AfterSql, view.Filter))
        {
            foreach (long folder in collections)
            {
                Bind(command, folder, after, count + 1L);
                Read(command, rows);
            }
        }

        rows.Sort(InOrder);
        bool hasMore = rows.Count > count;
        if (hasMore)
        {
            rows.RemoveRange(count, rows.Count - count);
        }

        return new ThreadListRead(collections, ThreadListReader.Summaries(connection, transaction, rows), hasMore);
    }

    private static ThreadListRead ReadRange(SqliteConnection connection, SqliteTransaction transaction, MailboxView view, ThreadSortKey boundary)
    {
        HashSet<long> collections = ThreadListReader.ResolveCollections(connection, transaction, view);
        var rows = new List<ThreadListReader.Membership>();
        bool hasMore = false;
        using (SqliteCommand upTo = Command(connection, transaction, UpToSql, view.Filter))
        using (SqliteCommand after = Command(connection, transaction, AfterSql, view.Filter))
        {
            foreach (long folder in collections)
            {
                Bind(upTo, folder, boundary, limit: null);
                Read(upTo, rows);
                if (!hasMore)
                {
                    Bind(after, folder, boundary, limit: 1);
                    hasMore = after.ExecuteScalar() is not null;
                }
            }
        }

        rows.Sort(InOrder);
        return new ThreadListRead(collections, ThreadListReader.Summaries(connection, transaction, rows), hasMore);
    }

    /// <summary>依期限由早到晚、相同時依識別碼由小到大。</summary>
    private static int InOrder(ThreadListReader.Membership x, ThreadListReader.Membership y)
    {
        int byDue = x.Key.LastMessageAt.CompareTo(y.Key.LastMessageAt);
        return byDue != 0 ? byDue : x.Key.Thread.CompareTo(y.Key.Thread);
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction transaction, string sql, ThreadFilter filter)
    {
        SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // 只有這個類別中的常數 SQL，值一律以參數傳遞
        command.CommandText = sql;
#pragma warning restore CA2100
        command.Parameters.AddWithValue("@unread", filter == ThreadFilter.Unread ? 1L : 0L);
        command.Parameters.AddWithValue("@starred", filter == ThreadFilter.Starred ? 1L : 0L);
        command.Parameters.AddWithValue("@attachments", filter == ThreadFilter.HasAttachments ? 1L : 0L);
        command.Parameters.Add("@folder", SqliteType.Integer);
        command.Parameters.Add("@top", SqliteType.Integer);
        command.Parameters.Add("@due", SqliteType.Integer);
        command.Parameters.Add("@thread", SqliteType.Integer);

        // 界線以內的查詢沒有筆數上限；敘述中沒有用到的參數不會被繫結
        command.Parameters.Add("@limit", SqliteType.Integer);
        return command;
    }

    private static void Bind(SqliteCommand command, long folder, ThreadSortKey boundary, long? limit)
    {
        command.Parameters["@folder"].Value = folder;
        command.Parameters["@top"].Value = boundary == ThreadSortKey.Top ? 1L : 0L;
        command.Parameters["@due"].Value = boundary.LastMessageAt;
        command.Parameters["@thread"].Value = boundary.Thread;
        if (limit is { } value)
        {
            command.Parameters["@limit"].Value = value;
        }
    }

    private static void Read(SqliteCommand command, List<ThreadListReader.Membership> rows)
    {
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new ThreadListReader.Membership(new ThreadSortKey(reader.GetInt64(1), reader.GetInt64(0)), reader.GetInt64(2)));
        }
    }
}
