using System.Globalization;
using System.Text.Json;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Storage.Lists;

/// <summary>
/// 清單的排序鍵：討論串在集合中的最後時間（Unix 毫秒）與討論串識別碼。清單依它由大到小排列，
/// 所以排在前面的項目鍵比較大。
/// </summary>
internal readonly record struct ThreadSortKey(long LastMessageAt, long Thread)
{
    /// <summary>比任何實際的鍵都大：以它為界讀取「界線之後」就是清單的開頭。</summary>
    public static readonly ThreadSortKey Top = new(long.MaxValue, long.MaxValue);

    /// <summary>依清單順序比較：<paramref name="x"/> 排在 <paramref name="y"/> 之前時為負。</summary>
    public static int InListOrder(ThreadSortKey x, ThreadSortKey y)
    {
        int byTime = y.LastMessageAt.CompareTo(x.LastMessageAt);
        return byTime != 0 ? byTime : y.Thread.CompareTo(x.Thread);
    }

    public static ThreadSortKey Of(ThreadSummary summary) => new(summary.LastActivity.ToUnixTimeMilliseconds(), summary.Id.Value);
}

/// <summary>一次讀取的結果：解析出的集合、依清單順序排列的討論串，以及讀到的範圍之後是否還有討論串。</summary>
internal sealed record ThreadListRead(IReadOnlySet<long> Collections, List<ThreadSummary> Items, bool HasMore)
{
    /// <summary>
    /// 讀取沒有完成（搜尋的第一頁超過時間預算）：沒有任何項目，也不算已經載入，之後的載入仍從清單的開頭開始。
    /// 一般的檢視永遠為否。
    /// </summary>
    public bool Incomplete { get; init; }
}

/// <summary>
/// 討論串清單的查詢：把檢視描述解析為集合、以鍵集分頁讀取成員關係，再一次讀出這些討論串的顯示欄位。
/// 每個方法都在呼叫端的讀取交易中執行，結果是同一份快照。
/// </summary>
/// <remarks>
/// 每個集合各自以清單排序的索引做鍵集查詢，再在程式中合併：多個集合以 <c>IN</c> 一次查詢時，
/// SQLite 無法沿著索引的順序讀取，只能把所有符合的列取出後整體排序。
/// 檢視的各個集合不會有相同的討論串（討論串只屬於一個帳號，每個帳號同一個角色最多一個集合），所以合併不必去重。
/// </remarks>
internal static class ThreadListReader
{
    // 篩選套用在成員關係列上；以參數開關，查詢只有一種文字，查詢計畫也只有一種。搜尋的範圍沿用同一個條件
    internal const string FilterSql =
        " AND (@unread = 0 OR unread_count > 0) AND (@starred = 0 OR is_starred = 1) AND (@attachments = 0 OR has_attachments = 1)";

    // 收件匣的集合（@inbox = 1）排除稍後處理中的討論串，以及已喚回或提醒已觸發、使用者還沒開啟而以排序時間排序的討論串
    // （後者由 WokenBeyondSql 與 WokenWithinSql 以排序時間另外讀取）；其他集合不受稍後處理與提醒影響。同樣以參數開關
    internal const string SnoozeSql =
        " AND (@inbox = 0 OR (NOT EXISTS (SELECT 1 FROM snooze s WHERE s.thread_id = thread_folder.thread_id"
        + " AND (s.state = 'snoozed' OR s.sort_at IS NOT NULL))"
        + " AND NOT EXISTS (SELECT 1 FROM reminder r WHERE r.thread_id = thread_folder.thread_id AND r.sort_at IS NOT NULL)))";

    /// <summary>一個集合中排在界線之後的成員關係，依清單順序，最多 <c>@limit</c> 列。</summary>
    internal const string BeyondSql =
        "SELECT thread_id, last_message_at, unread_count FROM thread_folder"
        + " WHERE folder_id = @folder AND (last_message_at, thread_id) < (@last, @thread)" + FilterSql + SnoozeSql
        + " ORDER BY last_message_at DESC, thread_id DESC LIMIT @limit";

    /// <summary>一個集合中排在界線之前或正在界線上的成員關係，依清單順序。</summary>
    internal const string WithinSql =
        "SELECT thread_id, last_message_at, unread_count FROM thread_folder"
        + " WHERE folder_id = @folder AND (last_message_at, thread_id) >= (@last, @thread)" + FilterSql + SnoozeSql
        + " ORDER BY last_message_at DESC, thread_id DESC";

    // 收件匣中已喚回或提醒已觸發、使用者還沒開啟的討論串：排序鍵是喚回或觸發的時刻（兩者都有時取較晚的）與集合內最後時間中
    // 較晚的一個，所以排在那個時刻的位置；稍後處理中的討論串仍然隱藏。這種討論串很少，不需要沿著索引讀取；篩選一樣套用在成員關係列上
    private const string WokenSql =
        "SELECT tf.thread_id, max(tf.last_message_at, o.sort_at), tf.unread_count FROM ("
        + "SELECT thread_id, max(sort_at) AS sort_at FROM ("
        + "SELECT thread_id, sort_at FROM snooze WHERE state = 'woken' AND sort_at IS NOT NULL"
        + " UNION ALL SELECT thread_id, sort_at FROM reminder WHERE sort_at IS NOT NULL) GROUP BY thread_id) o"
        + " JOIN thread_folder tf ON tf.thread_id = o.thread_id AND tf.folder_id = @folder"
        + " WHERE NOT EXISTS (SELECT 1 FROM snooze s WHERE s.thread_id = o.thread_id AND s.state = 'snoozed')" + FilterSql;

    /// <summary>一個收件匣集合中已喚回或提醒已觸發而以排序時間排列、排在界線之後的討論串，依清單順序，最多 <c>@limit</c> 列。</summary>
    private const string WokenBeyondSql =
        WokenSql + " AND (max(tf.last_message_at, o.sort_at), tf.thread_id) < (@last, @thread) ORDER BY 2 DESC, 1 DESC LIMIT @limit";

    /// <summary>一個收件匣集合中已喚回或提醒已觸發而以排序時間排列、排在界線之前或正在界線上的討論串，依清單順序。</summary>
    private const string WokenWithinSql =
        WokenSql + " AND (max(tf.last_message_at, o.sort_at), tf.thread_id) >= (@last, @thread) ORDER BY 2 DESC, 1 DESC";

    // 稍後處理中的討論串的喚回時間；清單列（例如搜尋結果）以它標示
    private const string SnoozedUntilSql =
        "SELECT thread_id, wake_at FROM snooze WHERE thread_id IN (SELECT value FROM json_each(@ids)) AND state = 'snoozed'";

    private const string InboxRoleSql =
        "SELECT id FROM folder WHERE id IN (SELECT value FROM json_each(@ids)) AND role = 'inbox'";

    private const string SummarySql =
        "SELECT id, account_id, subject, snippet, senders, recipients, message_count, starred_count, draft_count, has_attachments"
        + " FROM thread WHERE id IN (SELECT value FROM json_each(@ids))";

    // 待同步：討論串中有郵件是未結束操作的目標；需要處理：有郵件是失敗操作的目標。兩者在讀取時計算，不存在討論串的欄位
    private const string OperationStateSql =
        "SELECT m.thread_id,"
        + " max(CASE WHEN o.state = 'failed' THEN 0 ELSE 1 END),"
        + " max(CASE WHEN o.state = 'failed' THEN 1 ELSE 0 END)"
        + " FROM operation_target t JOIN operation o ON o.id = t.operation_id JOIN message m ON m.id = t.message_id"
        + " WHERE m.thread_id IN (SELECT value FROM json_each(@ids))"
        + " AND o.state IN ('pending', 'sending', 'awaiting_destination', 'failed')"
        + " GROUP BY m.thread_id";

    // 衝突的版本：討論串中有編輯中的衝突副本。草稿不多，讀取時計算，不存在討論串的欄位
    private const string ConflictDraftSql =
        "SELECT DISTINCT thread_id FROM draft"
        + " WHERE thread_id IN (SELECT value FROM json_each(@ids)) AND state = 'editing' AND conflict_of IS NOT NULL";

    private const string FolderSql = "SELECT id FROM folder WHERE id = @folder AND account_id = @account";

    private const string RoleSql = "SELECT id FROM folder WHERE role = @role AND (@account IS NULL OR account_id = @account)";

    /// <summary>
    /// 檢視中的集合要依角色重新解析：除了資料夾與標籤以外的檢視都由帳號範圍內各帳號的某個角色決定，
    /// 集合的結構或帳號改變時，同一個檢視可能對應到不同的集合。
    /// </summary>
    public static bool ResolvesByRole(MailboxView view) => view.Kind is not (MailboxViewKind.Folder or MailboxViewKind.Label);

    /// <summary>讀取排在 <paramref name="after"/> 之後的最多 <paramref name="count"/> 個討論串。</summary>
    public static ThreadListRead ReadPage(SqliteConnection connection, SqliteTransaction transaction, MailboxView view, ThreadSortKey after, int count)
    {
        HashSet<long> collections = Resolve(connection, transaction, view);
        HashSet<long> inboxes = InboxCollections(connection, transaction, view, collections);
        var rows = new List<Membership>();
        using (SqliteCommand beyond = Command(connection, transaction, BeyondSql, view.Filter))
        using (SqliteCommand woken = Command(connection, transaction, WokenBeyondSql, view.Filter))
        {
            foreach (long folder in collections)
            {
                bool inbox = inboxes.Contains(folder);
                Bind(beyond, folder, after, (long)count + 1, inbox);
                ReadMemberships(beyond, rows);
                if (inbox)
                {
                    Bind(woken, folder, after, (long)count + 1, inbox);
                    ReadMemberships(woken, rows);
                }
            }
        }

        rows.Sort(static (x, y) => ThreadSortKey.InListOrder(x.Key, y.Key));
        bool hasMore = rows.Count > count;
        if (hasMore)
        {
            rows.RemoveRange(count, rows.Count - count);
        }

        return new ThreadListRead(collections, Summaries(connection, transaction, rows), hasMore);
    }

    /// <summary>讀取排在 <paramref name="boundary"/> 之前與正在界線上的所有討論串，以及界線之後是否還有討論串。</summary>
    public static ThreadListRead ReadRange(SqliteConnection connection, SqliteTransaction transaction, MailboxView view, ThreadSortKey boundary)
    {
        HashSet<long> collections = Resolve(connection, transaction, view);
        HashSet<long> inboxes = InboxCollections(connection, transaction, view, collections);
        var rows = new List<Membership>();
        bool hasMore = false;
        using (SqliteCommand within = Command(connection, transaction, WithinSql, view.Filter))
        using (SqliteCommand beyond = Command(connection, transaction, BeyondSql, view.Filter))
        using (SqliteCommand wokenWithin = Command(connection, transaction, WokenWithinSql, view.Filter))
        using (SqliteCommand wokenBeyond = Command(connection, transaction, WokenBeyondSql, view.Filter))
        {
            foreach (long folder in collections)
            {
                bool inbox = inboxes.Contains(folder);
                Bind(within, folder, boundary, limit: null, inbox);
                ReadMemberships(within, rows);
                if (!hasMore)
                {
                    Bind(beyond, folder, boundary, limit: 1, inbox);
                    hasMore = beyond.ExecuteScalar() is not null;
                }

                if (inbox)
                {
                    Bind(wokenWithin, folder, boundary, limit: null, inbox);
                    ReadMemberships(wokenWithin, rows);
                    if (!hasMore)
                    {
                        Bind(wokenBeyond, folder, boundary, limit: 1, inbox);
                        hasMore = wokenBeyond.ExecuteScalar() is not null;
                    }
                }
            }
        }

        rows.Sort(static (x, y) => ThreadSortKey.InListOrder(x.Key, y.Key));
        return new ThreadListRead(collections, Summaries(connection, transaction, rows), hasMore);
    }

    /// <summary>把檢視描述解析為集合。有搜尋文字的檢視由搜尋提供結果，這裡的讀取沒有集合。</summary>
    private static HashSet<long> Resolve(SqliteConnection connection, SqliteTransaction transaction, MailboxView view) =>
        view.IsSearch ? [] : ResolveCollections(connection, transaction, view);

    /// <summary>檢視描述的位置（種類、帳號範圍、資料夾或標籤）解析出的集合，不論有沒有搜尋文字；搜尋以它為範圍。</summary>
    internal static HashSet<long> ResolveCollections(SqliteConnection connection, SqliteTransaction transaction, MailboxView view)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("@account", view.Account is { } account ? account.Value : DBNull.Value);
        if (ResolvesByRole(view))
        {
            command.CommandText = RoleSql;
            command.Parameters.AddWithValue("@role", view.Kind switch
            {
                MailboxViewKind.UnifiedInbox => MailSql.Name(CollectionRole.Inbox),
                MailboxViewKind.Drafts => MailSql.Name(CollectionRole.Drafts),
                MailboxViewKind.Sent => MailSql.Name(CollectionRole.Sent),
                MailboxViewKind.Starred => MailSql.StarredViewRole,
                MailboxViewKind.AllMail => MailSql.AllMailViewRole,

                // 稍後處理與提醒不是集合：它們的清單由另外的查詢從所有郵件檢視集合中讀取，搜尋以它們為範圍時就是所有郵件
                MailboxViewKind.Snoozed or MailboxViewKind.Reminders => MailSql.AllMailViewRole,
                _ => throw new ArgumentOutOfRangeException(nameof(view), view.Kind, null),
            });
        }
        else
        {
            command.CommandText = FolderSql;
            command.Parameters.AddWithValue("@folder", view.Folder!.Value.Value);
        }

        var collections = new HashSet<long>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            collections.Add(reader.GetInt64(0));
        }

        return collections;
    }

    /// <summary>
    /// 集合中角色為收件匣的：統一收件匣的集合都是；資料夾與標籤的檢視看它的角色；其他檢視沒有收件匣。
    /// 收件匣的清單排除稍後處理中的討論串，並把已喚回的討論串排在喚回時刻的位置。
    /// </summary>
    private static HashSet<long> InboxCollections(SqliteConnection connection, SqliteTransaction transaction, MailboxView view, HashSet<long> collections)
    {
        if (view.Kind == MailboxViewKind.UnifiedInbox)
        {
            return collections;
        }

        if (view.Kind is not (MailboxViewKind.Folder or MailboxViewKind.Label) || collections.Count == 0)
        {
            return [];
        }

        var inboxes = new HashSet<long>();
        string ids = "[" + string.Join(',', collections.Select(c => c.ToString(CultureInfo.InvariantCulture))) + "]";
        using SqliteCommand command = Ids(connection, transaction, InboxRoleSql, ids);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            inboxes.Add(reader.GetInt64(0));
        }

        return inboxes;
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
        command.Parameters.Add("@last", SqliteType.Integer);
        command.Parameters.Add("@thread", SqliteType.Integer);

        // 界線以內的查詢沒有筆數上限；敘述中沒有用到的參數不會被繫結
        command.Parameters.Add("@limit", SqliteType.Integer);
        command.Parameters.Add("@inbox", SqliteType.Integer);
        return command;
    }

    private static void Bind(SqliteCommand command, long folder, ThreadSortKey boundary, long? limit, bool inbox)
    {
        command.Parameters["@inbox"].Value = inbox ? 1L : 0L;
        command.Parameters["@folder"].Value = folder;
        command.Parameters["@last"].Value = boundary.LastMessageAt;
        command.Parameters["@thread"].Value = boundary.Thread;
        if (limit is { } value)
        {
            command.Parameters["@limit"].Value = value;
        }
    }

    private static void ReadMemberships(SqliteCommand command, List<Membership> rows)
    {
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new Membership(new ThreadSortKey(reader.GetInt64(1), reader.GetInt64(0)), reader.GetInt64(2)));
        }
    }

    /// <summary>
    /// 依成員關係的順序組成清單項目：最後時間與未讀來自成員關係，其餘來自討論串，
    /// 待同步與需要處理由討論串中郵件的未結束與失敗操作計算（寄送的部分之後加入）。
    /// </summary>
    /// <param name="connection">讀取連線。</param>
    /// <param name="transaction">讀取交易。</param>
    /// <param name="rows">依清單順序的成員關係。</param>
    /// <param name="snippets">取代討論串摘要的摘要（搜尋結果使用最新一封符合的郵件的摘要）；沒有時使用討論串的摘要。</param>
    internal static List<ThreadSummary> Summaries(SqliteConnection connection, SqliteTransaction transaction, List<Membership> rows, IReadOnlyDictionary<long, string?>? snippets = null)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        string ids = "[" + string.Join(',', rows.Select(r => r.Key.Thread.ToString(CultureInfo.InvariantCulture))) + "]";
        var threads = new Dictionary<long, ThreadRow>(rows.Count);
        using (SqliteCommand command = Ids(connection, transaction, SummarySql, ids))
        using (SqliteDataReader reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                threads[reader.GetInt64(0)] = new ThreadRow(
                    new AccountId(reader.GetInt64(1)),
                    reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    Addresses(reader.GetString(4)),
                    Addresses(reader.GetString(5)),
                    reader.GetInt32(6),
                    reader.GetInt64(7) > 0,
                    reader.GetInt64(8) > 0,
                    reader.GetInt64(9) != 0);
            }
        }

        var operations = new Dictionary<long, (bool Pending, bool Attention)>();
        using (SqliteCommand command = Ids(connection, transaction, OperationStateSql, ids))
        using (SqliteDataReader reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                operations[reader.GetInt64(0)] = (reader.GetInt64(1) != 0, reader.GetInt64(2) != 0);
            }
        }

        var snoozedUntil = new Dictionary<long, long>();
        using (SqliteCommand command = Ids(connection, transaction, SnoozedUntilSql, ids))
        using (SqliteDataReader reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                snoozedUntil[reader.GetInt64(0)] = reader.GetInt64(1);
            }
        }

        var conflicts = new HashSet<long>();
        using (SqliteCommand command = Ids(connection, transaction, ConflictDraftSql, ids))
        using (SqliteDataReader reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                conflicts.Add(reader.GetInt64(0));
            }
        }

        var items = new List<ThreadSummary>(rows.Count);
        foreach (Membership row in rows)
        {
            ThreadRow thread = threads[row.Key.Thread];
            (bool pending, bool attention) = operations.GetValueOrDefault(row.Key.Thread);
            items.Add(new ThreadSummary(
                new ThreadId(row.Key.Thread),
                thread.Account,
                thread.Senders,
                thread.Recipients,
                thread.Subject,
                snippets is null ? thread.Snippet : snippets.GetValueOrDefault(row.Key.Thread),
                DateTimeOffset.FromUnixTimeMilliseconds(row.Key.LastMessageAt),
                thread.MessageCount,
                IsUnread: row.UnreadCount > 0,
                thread.IsStarred,
                thread.HasAttachments,
                thread.HasDraft,
                pending,
                attention)
            {
                HasConflictDraft = conflicts.Contains(row.Key.Thread),
                SnoozedUntil = snoozedUntil.TryGetValue(row.Key.Thread, out long wake) ? DateTimeOffset.FromUnixTimeMilliseconds(wake) : null,
            });
        }

        return items;
    }

    private static SqliteCommand Ids(SqliteConnection connection, SqliteTransaction transaction, string sql, string ids)
    {
        SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // 只有這個類別中的常數 SQL，值一律以參數傳遞
        command.CommandText = sql;
#pragma warning restore CA2100
        command.Parameters.AddWithValue("@ids", ids);
        return command;
    }

    /// <summary>討論串的寄件者或收件者：<c>[{"name": 顯示名稱或 null, "address": 位址}]</c>。</summary>
    private static List<EmailAddress> Addresses(string json)
    {
        var addresses = new List<EmailAddress>();
        if (json == "[]")
        {
            return addresses;
        }

        using var document = JsonDocument.Parse(json);
        foreach (JsonElement item in document.RootElement.EnumerateArray())
        {
            string? name = item.TryGetProperty("name", out JsonElement n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            string address = item.TryGetProperty("address", out JsonElement a) && a.ValueKind == JsonValueKind.String ? a.GetString()! : string.Empty;
            addresses.Add(new EmailAddress(name, address));
        }

        return addresses;
    }

    /// <summary>清單中的一列：排序鍵與檢視範圍內的未讀數。</summary>
    internal readonly record struct Membership(ThreadSortKey Key, long UnreadCount);

    private sealed record ThreadRow(
        AccountId Account,
        string Subject,
        string? Snippet,
        IReadOnlyList<EmailAddress> Senders,
        IReadOnlyList<EmailAddress> Recipients,
        int MessageCount,
        bool IsStarred,
        bool HasDraft,
        bool HasAttachments);
}
