using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Sync;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Folders;

/// <summary>資料夾與標籤管理的查詢與寫入：可用性的事實、名稱規則、未讀的討論串與清空資料夾的操作。</summary>
internal static class FolderQueries
{
    private const string CollectionSql =
        "SELECT f.account_id AS Account, f.kind AS Kind, f.role AS Role, f.path AS Path, a.uses_labels AS UsesLabels, a.enabled AS Enabled,"
        + " a.kind = 'local_archive' AS IsLocalArchive"
        + " FROM folder f JOIN account a ON a.id = f.account_id WHERE f.id = @Id";

    private const string SiblingSql = "SELECT id AS Id, path AS Path, delimiter AS Delimiter FROM folder WHERE account_id = @Account AND kind = @Kind";

    private const string OpenOperationSql =
        "SELECT EXISTS (SELECT 1 FROM operation WHERE state IN " + OperationSql.UnfinishedOrFailed
        + " AND (folder_id = @Id OR destination_id = @Id OR label_id = @Id))";

    /// <summary>命令的可用性需要的事實；集合或帳號已不存在時為 <see langword="null"/>。</summary>
    public static FolderCommandFacts? ReadFacts(
        SqliteConnection connection,
        SqliteTransaction transaction,
        FolderTarget target,
        Func<AccountId, bool> isConnected)
    {
        switch (target.Kind)
        {
            case FolderTargetKind.CrossAccountView:
                return new FolderCommandFacts
                {
                    Target = FolderTargetKind.CrossAccountView,
                    CanOperate = connection.ExecuteScalar<long>("SELECT EXISTS (SELECT 1 FROM account WHERE enabled = 1)", transaction: transaction) != 0,

                    // 全部標為已讀只寫進日誌，跨帳號檢視不需要任何一個帳號連上伺服器
                    IsConnected = true,
                    HasOperationLog = true,
                };

            case FolderTargetKind.Account:
                {
                    AccountId account = target.Account!.Value;
                    long? enabled = connection.ExecuteScalar<long?>(
                        "SELECT enabled FROM account WHERE id = @Id",
                        new { Id = account.Value },
                        transaction);
                    bool local = IsLocalArchive(connection, transaction, account);
                    return enabled is null
                        ? null
                        : new FolderCommandFacts
                        {
                            Target = FolderTargetKind.Account,
                            CanOperate = enabled != 0,

                            // 本機封存沒有伺服器：資料夾的命令立即在本機完成，不需要連線
                            IsConnected = local || isConnected(account),
                            HasOperationLog = true,
                            UsesLabels = connection.ExecuteScalar<long>(
                                "SELECT uses_labels FROM account WHERE id = @Id",
                                new { Id = account.Value },
                                transaction) != 0,
                            IsLocalArchive = local,
                        };
                }

            default:
                return ReadCollectionFacts(connection, transaction, target.Id!.Value, isConnected);
        }
    }

    /// <summary>集合執行命令需要的基本資料；已不存在時為 <see langword="null"/>。</summary>
    public static CollectionDetails? ReadDetails(SqliteConnection connection, SqliteTransaction transaction, FolderId collection)
    {
        if (Row(connection, transaction, collection) is not { } row)
        {
            return null;
        }

        List<SiblingRow> siblings = Siblings(connection, transaction, row.Account, row.Kind);
        char? delimiter = DelimiterOf(siblings);
        return new CollectionDetails(
            new AccountId(row.Account),
            row.Path,
            ParentOf(siblings, row.Path, delimiter),
            RoleOf(row.Role),
            row.Kind == MailSql.LabelKind,
            row.UsesLabels != 0)
        {
            IsLocalArchive = row.IsLocalArchive != 0,
        };
    }

    /// <summary>某一層的名稱規則；帳號或上層的集合已不存在時為 <see langword="null"/>。</summary>
    public static FolderNamingRules? ReadNamingRules(
        SqliteConnection connection,
        SqliteTransaction transaction,
        AccountId account,
        FolderId? parent)
    {
        long? usesLabels = connection.ExecuteScalar<long?>(
            "SELECT uses_labels FROM account WHERE id = @Id",
            new { Id = account.Value },
            transaction);
        if (usesLabels is null)
        {
            return null;
        }

        // 使用標籤的帳號建立的是標籤，所以同一層的鄰居也是標籤
        string kind = usesLabels != 0 ? MailSql.LabelKind : MailSql.FolderKind;
        List<SiblingRow> siblings = Siblings(connection, transaction, account.Value, kind);
        char? delimiter = DelimiterOf(siblings);
        string? parentPath = null;
        if (parent is { } id)
        {
            parentPath = siblings.FirstOrDefault(sibling => sibling.Id == id.Value)?.Path;
            if (parentPath is null)
            {
                return null;
            }
        }

        return new FolderNamingRules(delimiter, SameLevel(siblings, parentPath, delimiter), parentPath);
    }

    /// <summary>
    /// 檢視中還有未讀郵件的討論串，依清單順序。與清單一致：收件匣不含稍後處理中的討論串，
    /// 「稍後處理」是所有郵件檢視集合中稍後處理中的討論串，「提醒」是其中有等待中或已觸發的提醒的討論串。
    /// </summary>
    public static IReadOnlyList<ThreadId> ReadUnreadThreads(SqliteConnection connection, SqliteTransaction transaction, MailboxView view)
    {
        List<long> collections = ResolveCollections(connection, transaction, view);
        HashSet<long> inboxes =
        [
            .. connection.Query<long>("SELECT id FROM folder WHERE id IN @Ids AND role = 'inbox'", new { Ids = collections }, transaction),
        ];
        var threads = new List<(long Thread, long LastMessageAt)>();
        foreach (long folder in collections)
        {
            threads.AddRange(connection.Query<(long, long)>(
                "SELECT thread_id, last_message_at FROM thread_folder WHERE folder_id = @Folder AND unread_count > 0"
                + " AND (@Snoozed = 0 OR thread_id IN (SELECT thread_id FROM snooze WHERE state = 'snoozed'))"
                + " AND (@Inbox = 0 OR thread_id NOT IN (SELECT thread_id FROM snooze WHERE state = 'snoozed'))"
                + " AND (@Reminders = 0 OR thread_id IN (SELECT thread_id FROM reminder WHERE state IN ('pending', 'fired')))",
                new { Folder = folder, Snoozed = view.Kind == MailboxViewKind.Snoozed, Inbox = inboxes.Contains(folder), Reminders = view.Kind == MailboxViewKind.Reminders },
                transaction));
        }

        return
        [
            .. threads
                .Distinct()
                .OrderByDescending(entry => entry.LastMessageAt)
                .ThenByDescending(entry => entry.Thread)
                .Select(entry => new ThreadId(entry.Thread)),
        ];
    }

    /// <summary>
    /// 寫入清空資料夾的操作：一個批次、一個操作，目標是上界以內的已確認副本。
    /// 上界是檢查點的下一個 UID 減一，所以之後才到達的郵件不受影響。
    /// </summary>
    public static OperationOutcome WriteEmptyFolder(IWriteTransaction transaction, OperationLog log, FolderId collection)
    {
        CollectionRowValues row = Row(transaction.Connection, transaction.Transaction, collection)
            ?? throw new InvalidOperationException("The collection does not exist.");
        if (RoleOf(row.Role) is not (FolderRole.Trash or FolderRole.Junk))
        {
            throw new InvalidOperationException("Only trash and junk can be emptied.");
        }

        SyncCheckpoint checkpoint = SyncCheckpointStore.Read(transaction, collection)
            ?? throw new InvalidOperationException("The folder has no sync checkpoint, so the bound is unknown.");
        if (checkpoint.UidNext <= 1)
        {
            return new OperationOutcome(null, [], [], [], CanUndo: false);
        }

        uint bound = checkpoint.UidNext - 1;
        List<(long Message, long Thread, long Uid)> copies = transaction.Query(
            "SELECT p.message_id, m.thread_id, p.uid FROM placement p JOIN message m ON m.id = p.message_id"
            + " WHERE p.folder_id = @folder AND p.uid_validity = @epoch AND p.uid <= @bound ORDER BY p.uid",
            r => (r.GetInt64(0), r.GetInt64(1), r.GetInt64(2)),
            ("@folder", collection.Value),
            ("@epoch", (long)checkpoint.UidValidity),
            ("@bound", (long)bound));
        if (copies.Count == 0)
        {
            return new OperationOutcome(null, [], [], [], CanUndo: false);
        }

        OperationTarget[] targets =
        [
            .. copies.Select(copy => new OperationTarget(
                new MessageId(copy.Message),
                new ConfirmedCopy(collection, checkpoint.UidValidity, (uint)copy.Uid))),
        ];
        ThreadId[] changed = [.. copies.Select(copy => new ThreadId(copy.Thread)).Distinct()];
        // 批次的動作名稱與活動明細約定：清空資料夾是 EmptyFolder
        long batch = log.CreateBatch(transaction, "EmptyFolder", changed.Length, OperationSource.User);
        log.Append(
            transaction,
            batch,
            new PlannedOperation(new AccountId(row.Account), collection, new EmptyFolderIntent(bound), targets));

        // 清空不能復原：伺服器上的郵件真的消失了
        return new OperationOutcome(batch, changed, [], [], CanUndo: false) { Action = MailActionKind.DeletePermanently };
    }

    /// <summary>資料夾窗格的角色名稱轉成儲存的角色。</summary>
    public static CollectionRole ToCollectionRole(FolderRole role) => role switch
    {
        FolderRole.General => CollectionRole.General,
        FolderRole.Inbox => CollectionRole.Inbox,
        FolderRole.Sent => CollectionRole.Sent,
        FolderRole.Drafts => CollectionRole.Drafts,
        FolderRole.Trash => CollectionRole.Trash,
        FolderRole.Archive => CollectionRole.Archive,
        FolderRole.Junk => CollectionRole.Junk,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, null),
    };

    private static FolderCommandFacts? ReadCollectionFacts(
        SqliteConnection connection,
        SqliteTransaction transaction,
        FolderId collection,
        Func<AccountId, bool> isConnected)
    {
        if (Row(connection, transaction, collection) is not { } row)
        {
            return null;
        }

        bool isLabel = row.Kind == MailSql.LabelKind;
        List<SiblingRow> siblings = Siblings(connection, transaction, row.Account, row.Kind);
        char? delimiter = DelimiterOf(siblings);
        string prefix = row.Path + delimiter;
        return new FolderCommandFacts
        {
            Target = FolderTargetKind.Collection,
            CanOperate = row.Enabled != 0,
            IsConnected = row.IsLocalArchive != 0 || isConnected(new AccountId(row.Account)),
            IsLocalArchive = row.IsLocalArchive != 0,
            HasOperationLog = true,
            UsesLabels = row.UsesLabels != 0,
            Role = RoleOf(row.Role),
            IsLabel = isLabel,
            HasChildren = delimiter is not null
                && siblings.Exists(sibling => sibling.Id != collection.Value && sibling.Path.StartsWith(prefix, StringComparison.Ordinal)),
            UsedByOpenOperation = connection.ExecuteScalar<long>(OpenOperationSql, new { Id = collection.Value }, transaction) != 0,
            HasCheckpoint = connection.ExecuteScalar<long>(
                "SELECT EXISTS (SELECT 1 FROM folder_sync WHERE folder_id = @Id)",
                new { Id = collection.Value },
                transaction) != 0,
            HasMessages = connection.ExecuteScalar<long>(
                isLabel
                    ? "SELECT EXISTS (SELECT 1 FROM message_label WHERE label_id = @Id)"
                    : "SELECT EXISTS (SELECT 1 FROM placement WHERE folder_id = @Id)",
                new { Id = collection.Value },
                transaction) != 0,
        };
    }

    /// <summary>檢視對應的集合；資料夾與標籤是它自己，其他檢視是帳號範圍內各帳號的某個角色。</summary>
    private static List<long> ResolveCollections(SqliteConnection connection, SqliteTransaction transaction, MailboxView view)
    {
        if (view.Kind is MailboxViewKind.Folder or MailboxViewKind.Label)
        {
            return [view.Folder!.Value.Value];
        }

        string role = view.Kind switch
        {
            MailboxViewKind.UnifiedInbox => MailSql.Name(CollectionRole.Inbox),
            MailboxViewKind.Drafts => MailSql.Name(CollectionRole.Drafts),
            MailboxViewKind.Sent => MailSql.Name(CollectionRole.Sent),
            MailboxViewKind.Starred => MailSql.StarredViewRole,
            MailboxViewKind.AllMail => MailSql.AllMailViewRole,

            // 稍後處理與提醒不是集合：它們的討論串都在所有郵件檢視集合中，由呼叫端再以稍後處理或提醒的狀態篩選
            MailboxViewKind.Snoozed or MailboxViewKind.Reminders => MailSql.AllMailViewRole,
            _ => throw new ArgumentOutOfRangeException(nameof(view), view.Kind, null),
        };
        return
        [
            .. connection.Query<long>(
                "SELECT id FROM folder WHERE role = @Role AND (@Account IS NULL OR account_id = @Account)",
                new { Role = role, Account = view.Account?.Value },
                transaction),
        ];
    }

    /// <summary>帳號是本機封存。</summary>
    public static bool IsLocalArchive(SqliteConnection connection, SqliteTransaction transaction, AccountId account) =>
        connection.ExecuteScalar<long>("SELECT EXISTS (SELECT 1 FROM account WHERE id = @Id AND kind = 'local_archive')", new { Id = account.Value }, transaction) != 0;

    private static CollectionRowValues? Row(SqliteConnection connection, SqliteTransaction transaction, FolderId collection) =>
        connection.QuerySingleOrDefault<CollectionRowValues>(CollectionSql, new { Id = collection.Value }, transaction);

    private static List<SiblingRow> Siblings(SqliteConnection connection, SqliteTransaction transaction, long account, string kind) =>
        [.. connection.Query<SiblingRow>(SiblingSql, new { Account = account, Kind = kind }, transaction)];

    private static char? DelimiterOf(List<SiblingRow> siblings) =>
        siblings.Select(sibling => sibling.Delimiter).FirstOrDefault(value => value is { Length: > 0 }) is { } delimiter
            ? delimiter[0]
            : null;

    /// <summary>路徑的上層集合；在最上層或找不到時為 <see langword="null"/>。</summary>
    private static FolderId? ParentOf(List<SiblingRow> siblings, string path, char? delimiter)
    {
        if (delimiter is not { } character)
        {
            return null;
        }

        int index = path.LastIndexOf(character);
        if (index < 0)
        {
            return null;
        }

        string parent = path[..index];
        return siblings.Find(sibling => string.Equals(sibling.Path, parent, StringComparison.Ordinal)) is { } found
            ? new FolderId(found.Id)
            : null;
    }

    /// <summary>
    /// 與指定那一層相同層級的項目名稱。有上層時是它的直接子項；最上層時是深度最淺的那些項目，
    /// 所以個人命名空間的前綴（例如每個路徑都以 <c>INBOX.</c> 開頭）不會把最上層誤判成第二層。
    /// </summary>
    private static IReadOnlyList<string> SameLevel(List<SiblingRow> siblings, string? parentPath, char? delimiter)
    {
        if (delimiter is not { } character)
        {
            return parentPath is null ? [.. siblings.Select(sibling => sibling.Path)] : [];
        }

        if (parentPath is not null)
        {
            string prefix = parentPath + character;
            return
            [
                .. siblings
                    .Where(sibling => sibling.Path.StartsWith(prefix, StringComparison.Ordinal) && !sibling.Path[prefix.Length..].Contains(character))
                    .Select(sibling => sibling.Path[prefix.Length..]),
            ];
        }

        if (siblings.Count == 0)
        {
            return [];
        }

        int top = siblings.Min(sibling => sibling.Path.Count(c => c == character));
        return
        [
            .. siblings
                .Where(sibling => sibling.Path.Count(c => c == character) == top)
                .Select(sibling => FolderNames.LastSegment(sibling.Path, character)),
        ];
    }

    private static FolderRole RoleOf(string role) => role switch
    {
        MailSql.GeneralRole => FolderRole.General,
        "inbox" => FolderRole.Inbox,
        MailSql.DraftsRole => FolderRole.Drafts,
        "sent" => FolderRole.Sent,
        "archive" or MailSql.AllRole => FolderRole.Archive,
        MailSql.JunkRole => FolderRole.Junk,
        MailSql.TrashRole => FolderRole.Trash,
        _ => FolderRole.General,
    };

    private sealed record CollectionRowValues(long Account, string Kind, string Role, string Path, long UsesLabels, long Enabled, long IsLocalArchive);

    private sealed record SiblingRow(long Id, string Path, string? Delimiter);
}
