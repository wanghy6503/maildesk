using System.Globalization;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Storage.Reading;

/// <summary>一次讀取的帳號與集合；在讀取交易中取得，之後在記憶體中組成資料夾窗格的快照。</summary>
/// <param name="Accounts">帳號。</param>
/// <param name="Collections">集合；收件匣的計數已不含稍後處理中的討論串。</param>
/// <param name="Snoozed">「稍後處理」的計數：各帳號所有郵件檢視集合中稍後處理中的討論串。</param>
/// <param name="Reminders">「提醒」的計數：各帳號所有郵件檢視集合中有等待中或已觸發的提醒的討論串。</param>
internal sealed record DirectoryRows(List<AccountRow> Accounts, List<CollectionRow> Collections, FolderCounts Snoozed = default, FolderCounts Reminders = default);

internal sealed record AccountRow(long Id, string Name, string Address, int IdentityColor, bool IsLocalArchive = false);

internal sealed record CollectionRow(long Id, long Account, string Kind, string Path, string? Delimiter, string Role, int Threads, int UnreadThreads);

/// <summary>
/// 資料夾窗格的查詢：帳號依排列順序；每個帳號的資料夾與標籤各自依路徑與分隔字元組成樹，
/// 名稱是路徑的最後一段；同一層依角色、再依名稱排列。檢視集合不出現在樹中，只參與跨帳號檢視的計數。
/// </summary>
internal static class MailboxDirectoryReader
{
    // 尚未排列的帳號排列順序依加入的順序遞增，所以只依排列順序（相同時依識別碼）排序就同時涵蓋兩種情形
    private const string AccountSql =
        "SELECT id, display_name, address, identity_color, kind = '" + MailStore.LocalArchiveKind + "' FROM account ORDER BY sort_order, id";

    private const string CollectionSql =
        "SELECT id, account_id, kind, path, delimiter, role, thread_count, unread_thread_count FROM folder";

    // 稍後處理中的討論串不計入收件匣（成員關係不變，所以從集合的計數中扣除）：每個收件匣集合中的這種討論串數與其中未讀的數
    private const string SnoozedInInboxSql =
        "SELECT tf.folder_id, count(*), sum(tf.unread_count > 0) FROM snooze s"
        + " JOIN thread_folder tf ON tf.thread_id = s.thread_id JOIN folder f ON f.id = tf.folder_id"
        + " WHERE s.state = 'snoozed' AND f.role = 'inbox' GROUP BY tf.folder_id";

    // 「稍後處理」的計數：與它的清單相同，只算在帳號的所有郵件檢視集合中（可見）的稍後處理中的討論串
    private const string SnoozedSql =
        "SELECT count(*), coalesce(sum(tf.unread_count > 0), 0) FROM snooze s"
        + " JOIN thread_folder tf ON tf.thread_id = s.thread_id JOIN folder f ON f.id = tf.folder_id"
        + " WHERE s.state = 'snoozed' AND f.role = '" + MailSql.AllMailViewRole + "'";

    // 「提醒」的計數：與它的清單相同，只算在帳號的所有郵件檢視集合中（可見）的有效提醒
    private const string RemindersSql =
        "SELECT count(*), coalesce(sum(tf.unread_count > 0), 0) FROM reminder r"
        + " JOIN thread_folder tf ON tf.thread_id = r.thread_id JOIN folder f ON f.id = tf.folder_id"
        + " WHERE r.state IN ('pending', 'fired') AND f.role = '" + MailSql.AllMailViewRole + "'";

    /// <summary>Gmail 把系統信箱放在這個容器之下；容器本身不能選取，不會被建立成集合。</summary>
    private static readonly string[] SystemContainers = ["[Gmail]", "[Google Mail]"];

    /// <summary>同一層中有角色的項目依這個順序排在一般項目之前。</summary>
    private static readonly string[] RoleOrder =
    [
        "inbox", MailSql.DraftsRole, "sent", "archive", MailSql.AllRole, MailSql.JunkRole, MailSql.TrashRole,
    ];

    public static DirectoryRows Read(SqliteConnection connection, SqliteTransaction transaction)
    {
        var accounts = new List<AccountRow>();
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = AccountSql;
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                accounts.Add(new AccountRow(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3), reader.GetInt64(4) != 0));
            }
        }

        var collections = new List<CollectionRow>();
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = CollectionSql;
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                collections.Add(new CollectionRow(
                    reader.GetInt64(0),
                    reader.GetInt64(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.StringOrNull(4),
                    reader.GetString(5),
                    reader.GetInt32(6),
                    reader.GetInt32(7)));
            }
        }

        var hidden = new Dictionary<long, (int Threads, int Unread)>();
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = SnoozedInInboxSql;
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                hidden[reader.GetInt64(0)] = (reader.GetInt32(1), reader.GetInt32(2));
            }
        }

        FolderCounts snoozed;
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = SnoozedSql;
            using SqliteDataReader reader = command.ExecuteReader();
            reader.Read();
            snoozed = new FolderCounts(reader.GetInt32(1), reader.GetInt32(0));
        }

        FolderCounts reminders;
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = RemindersSql;
            using SqliteDataReader reader = command.ExecuteReader();
            reader.Read();
            reminders = new FolderCounts(reader.GetInt32(1), reader.GetInt32(0));
        }

        for (int i = 0; i < collections.Count; i++)
        {
            if (hidden.TryGetValue(collections[i].Id, out (int Threads, int Unread) less))
            {
                CollectionRow row = collections[i];
                collections[i] = row with
                {
                    Threads = Math.Max(0, row.Threads - less.Threads),
                    UnreadThreads = Math.Max(0, row.UnreadThreads - less.Unread),
                };
            }
        }

        return new DirectoryRows(accounts, collections, snoozed, reminders);
    }

    /// <summary>組成快照；一般項目的名稱依 <paramref name="culture"/> 的規則排列。</summary>
    public static MailboxDirectory Build(DirectoryRows rows, CultureInfo culture)
    {
        var order = new SiblingOrder(culture);
        ILookup<long, CollectionRow> byAccount = rows.Collections.Where(row => row.Kind != MailSql.ViewKind).ToLookup(row => row.Account);
        var accounts = new List<AccountFolders>(rows.Accounts.Count);
        foreach (AccountRow account in rows.Accounts)
        {
            accounts.Add(new AccountFolders(
                new Account(new AccountId(account.Id), account.Name, account.Address, account.IdentityColor) { IsLocalArchive = account.IsLocalArchive },
                Tree(WithoutGmailImportant([.. byAccount[account.Id]]), order)));
        }

        Dictionary<MailboxViewKind, FolderCounts> crossAccount = CrossAccountCounts(rows.Collections);
        crossAccount[MailboxViewKind.Snoozed] = rows.Snoozed;
        crossAccount[MailboxViewKind.Reminders] = rows.Reminders;
        return new MailboxDirectory(accounts, crossAccount);
    }

    /// <summary>
    /// 跨帳號檢視的計數是各帳號對應集合的計數總和：一個帳號同一個角色最多一個集合，
    /// 討論串又只屬於一個帳號，所以相加不會重複計算。
    /// </summary>
    private static Dictionary<MailboxViewKind, FolderCounts> CrossAccountCounts(List<CollectionRow> collections)
    {
        var totals = new Dictionary<MailboxViewKind, FolderCounts>
        {
            [MailboxViewKind.UnifiedInbox] = default,
            [MailboxViewKind.Starred] = default,
            [MailboxViewKind.Drafts] = default,
            [MailboxViewKind.Sent] = default,
            [MailboxViewKind.AllMail] = default,
        };
        foreach (CollectionRow row in collections)
        {
            MailboxViewKind? kind = row.Role switch
            {
                "inbox" => MailboxViewKind.UnifiedInbox,
                MailSql.DraftsRole => MailboxViewKind.Drafts,
                "sent" => MailboxViewKind.Sent,
                MailSql.StarredViewRole => MailboxViewKind.Starred,
                MailSql.AllMailViewRole => MailboxViewKind.AllMail,
                _ => null,
            };
            if (kind is { } view)
            {
                FolderCounts sum = totals[view];
                totals[view] = new FolderCounts(sum.Unread + row.UnreadThreads, sum.Total + row.Threads);
            }
        }

        return totals;
    }

    /// <summary>
    /// Gmail 的「重要郵件」不顯示在資料夾窗格：它是伺服器自動維護的信箱，而且資料夾清單不回報它的特殊用途屬性，
    /// 只能從位置與缺少角色認出來——系統信箱的容器之下唯一沒有角色的那一個。超過一個時無法確定是哪一個，全部保留。
    /// </summary>
    private static List<CollectionRow> WithoutGmailImportant(List<CollectionRow> rows)
    {
        List<CollectionRow> candidates = [.. rows.Where(IsSystemContainerChildWithoutRole)];
        return candidates.Count == 1 ? [.. rows.Where(row => row.Id != candidates[0].Id)] : rows;
    }

    private static bool IsSystemContainerChildWithoutRole(CollectionRow row) =>
        row.Role == MailSql.GeneralRole
        && !string.IsNullOrEmpty(row.Delimiter)
        && Array.Exists(SystemContainers, container => row.Path.StartsWith(container + row.Delimiter, StringComparison.Ordinal));

    /// <summary>
    /// 一個帳號的資料夾樹。路徑等於另一個同種類項目的路徑加上分隔字元再加上一段名稱者是它的子項目；
    /// 找不到上層的項目在最上層。資料夾與標籤各自成樹，最上層合在一起排列。
    /// </summary>
    private static List<MailFolder> Tree(List<CollectionRow> collections, SiblingOrder order)
    {
        Dictionary<(string Kind, string Path), CollectionRow> byPath = collections.ToDictionary(row => (row.Kind, row.Path));
        var children = new Dictionary<long, List<CollectionRow>>();
        var top = new List<CollectionRow>();
        foreach (CollectionRow row in collections)
        {
            if (ParentPath(row) is { } parentPath && byPath.TryGetValue((row.Kind, parentPath), out CollectionRow? parent))
            {
                if (!children.TryGetValue(parent.Id, out List<CollectionRow>? siblings))
                {
                    siblings = [];
                    children[parent.Id] = siblings;
                }

                siblings.Add(row);
            }
            else
            {
                // 有上層路徑、上層卻不在清單中的一般項目（例如 Gmail 在 IMAP 中隱藏了上層標籤）以完整路徑顯示與排序，
                // 否則它與最上層同名的項目無法分辨。有角色的項目在介面上以角色名稱顯示；系統信箱的容器本來就不是信箱，
                // 其下的信箱只顯示最後一段
                bool hiddenParent = ParentPath(row) is not null && row.Role == MailSql.GeneralRole && !IsSystemContainerChildWithoutRole(row);
                top.Add(hiddenParent ? row with { Delimiter = null } : row);
            }
        }

        return Level(top, children, order);
    }

    private static List<MailFolder> Level(List<CollectionRow> rows, Dictionary<long, List<CollectionRow>> children, SiblingOrder order)
    {
        rows.Sort(order.Compare);
        var folders = new List<MailFolder>(rows.Count);
        foreach (CollectionRow row in rows)
        {
            List<MailFolder> nested = children.TryGetValue(row.Id, out List<CollectionRow>? below) ? Level(below, children, order) : [];
            folders.Add(new MailFolder(
                new FolderId(row.Id),
                Name(row),
                Role(row.Role),
                IsLabel: row.Kind == MailSql.LabelKind,
                new FolderCounts(row.UnreadThreads, row.Threads),
                nested));
        }

        return folders;
    }

    /// <summary>路徑去掉最後一段之後的部分；沒有分隔字元或路徑只有一段時沒有上層。</summary>
    private static string? ParentPath(CollectionRow row)
    {
        if (string.IsNullOrEmpty(row.Delimiter))
        {
            return null;
        }

        int index = row.Path.LastIndexOf(row.Delimiter, StringComparison.Ordinal);
        return index > 0 ? row.Path[..index] : null;
    }

    private static string Name(CollectionRow row) => NameOf(row.Path, row.Delimiter);

    /// <summary>路徑的最後一段；以分隔字元結尾的路徑沒有最後一段可取，保留完整路徑。</summary>
    internal static string NameOf(string path, string? delimiter)
    {
        if (string.IsNullOrEmpty(delimiter))
        {
            return path;
        }

        int index = path.LastIndexOf(delimiter, StringComparison.Ordinal);
        string last = index >= 0 ? path[(index + delimiter.Length)..] : path;
        return last.Length > 0 ? last : path;
    }

    /// <summary>資料庫的角色對應到讀取契約；使用標籤的帳號的所有郵件資料夾以封存呈現。</summary>
    internal static FolderRole Role(string role) => role switch
    {
        "inbox" => FolderRole.Inbox,
        MailSql.DraftsRole => FolderRole.Drafts,
        "sent" => FolderRole.Sent,
        "archive" or MailSql.AllRole => FolderRole.Archive,
        MailSql.JunkRole => FolderRole.Junk,
        MailSql.TrashRole => FolderRole.Trash,
        _ => FolderRole.General,
    };

    /// <summary>
    /// 同一層的順序：收件匣、草稿、寄件備份、封存、所有郵件、垃圾郵件、垃圾桶，其後是一般項目依名稱以語系的規則排列。
    /// 名稱依語系相同時再以序數比較與識別碼決定，順序因此是全序，重新讀取時不會跳動。
    /// </summary>
    private sealed class SiblingOrder(CultureInfo culture)
    {
        private readonly StringComparer _names = StringComparer.Create(culture, ignoreCase: true);

        public int Compare(CollectionRow x, CollectionRow y)
        {
            int byRole = Rank(x.Role).CompareTo(Rank(y.Role));
            if (byRole != 0)
            {
                return byRole;
            }

            string xName = Name(x);
            string yName = Name(y);
            int byName = _names.Compare(xName, yName);
            if (byName != 0)
            {
                return byName;
            }

            int ordinal = string.CompareOrdinal(xName, yName);
            return ordinal != 0 ? ordinal : x.Id.CompareTo(y.Id);
        }

        private static int Rank(string role)
        {
            int index = Array.IndexOf(RoleOrder, role);
            return index >= 0 ? index : RoleOrder.Length;
        }
    }
}
