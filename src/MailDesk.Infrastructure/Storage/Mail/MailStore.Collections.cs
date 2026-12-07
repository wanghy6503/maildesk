using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Operations;

namespace MailDesk.Infrastructure.Storage.Mail;

public sealed partial class MailStore
{
    /// <summary>
    /// 新增或更新伺服器上的資料夾或標籤（以帳號、種類與路徑識別），並套用偵測到的角色。
    /// </summary>
    /// <remarks>
    /// 使用者指定的角色不被偵測覆蓋。偵測到的角色已屬於同一帳號的另一個集合時，這個集合改為一般：
    /// 既有的角色不被搶走，伺服器真的改了角色時，原來的集合在之後的同步中變成一般，下一次同步這個集合才拿到角色。
    /// 偵測到所有郵件角色、而帳號不使用標籤（或它是標籤）時也視為一般，因為只有使用標籤的帳號的資料夾有這個角色。
    /// </remarks>
    /// <exception cref="InvalidOperationException">帳號不使用標籤卻寫入標籤，或角色的改變會讓使用標籤的帳號的副本落在不允許的資料夾。</exception>
    public FolderId UpsertCollection(IWriteTransaction transaction, AccountId account, CollectionKind kind, string path, string? delimiter, CollectionRole detectedRole)
    {
        MailTransactionState state = Begin(transaction);
        ArgumentException.ThrowIfNullOrEmpty(path);
        AccountFacts facts = Account(transaction, state, account.Value);
        RequireServerAccount(facts);
        if (kind == CollectionKind.Label && !facts.UsesLabels)
        {
            throw new InvalidOperationException("Only accounts that use labels have labels.");
        }

        string kindName = MailSql.Name(kind);
        string role = IsRoleAllowed(kind, facts.UsesLabels, detectedRole) ? MailSql.Name(detectedRole) : MailSql.GeneralRole;
        List<(long Id, string? Delimiter, string Role, string RoleSource)> rows = transaction.Query(
            "SELECT id, delimiter, role, role_source FROM folder WHERE account_id = @account AND kind = @kind AND path = @path",
            r => (r.GetInt64(0), r.StringOrNull(1), r.GetString(2), r.GetString(3)),
            ("@account", account.Value),
            ("@kind", kindName),
            ("@path", path));

        if (rows.Count == 0)
        {
            if (role != MailSql.GeneralRole && RoleHolder(transaction, account.Value, role, except: null) is not null)
            {
                role = MailSql.GeneralRole;
            }

            long id = transaction.Int64(
                "INSERT INTO folder (account_id, kind, path, delimiter, role) VALUES (@account, @kind, @path, @delimiter, @role) RETURNING id",
                ("@account", account.Value),
                ("@kind", kindName),
                ("@path", path),
                ("@delimiter", delimiter),
                ("@role", role));
            if (role == MailSql.DraftsRole)
            {
                TouchLocalDrafts(transaction, state, account.Value);
            }

            transaction.Changes.FolderChanged(new FolderId(id), account, FolderChangeKind.Structure);
            return new FolderId(id);
        }

        (long existing, string? oldDelimiter, string oldRole, string roleSource) = rows[0];
        bool changed = false;
        if (!string.Equals(delimiter, oldDelimiter, StringComparison.Ordinal))
        {
            transaction.Execute("UPDATE folder SET delimiter = @delimiter WHERE id = @id", ("@delimiter", delimiter), ("@id", existing));
            changed = true;
        }

        if (roleSource == MailSql.DetectedSource && role != oldRole)
        {
            if (role != MailSql.GeneralRole && RoleHolder(transaction, account.Value, role, except: existing) is not null)
            {
                role = MailSql.GeneralRole;
            }

            if (role != oldRole)
            {
                ChangeRole(transaction, state, facts, new CollectionRow(existing, account.Value, kindName, oldRole, roleSource), role, MailSql.DetectedSource);
                changed = true;
            }
        }

        if (changed)
        {
            transaction.Changes.FolderChanged(new FolderId(existing), account, FolderChangeKind.Structure);
        }

        return new FolderId(existing);
    }

    /// <summary>
    /// 伺服器上的資料夾或標籤改名之後，更新它與所有下層同種類集合的路徑。識別碼不變，
    /// 所以日誌中以它為資料夾、目的地或標籤的操作不受影響。
    /// </summary>
    /// <remarks>
    /// 下層以「目前的路徑加分隔字元」為前綴找出；伺服器沒有分隔字元（沒有階層）時只有這個集合本身。
    /// 分隔字元取自這個集合，沒有記錄時取同帳號同種類中有記錄的那一個。
    /// </remarks>
    /// <param name="transaction">寫入交易。</param>
    /// <param name="collection">更名的集合。</param>
    /// <param name="path">更名後的完整路徑。</param>
    /// <exception cref="InvalidOperationException">集合是檢視集合，或新的路徑已經屬於同帳號同種類的另一個集合。</exception>
    /// <exception cref="ArgumentException">新的路徑是空的。</exception>
    public void RenameCollection(IWriteTransaction transaction, FolderId collection, string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        // 與其他寫入一樣先取得交易狀態，同一個交易中的時間戳記才一致
        _ = Begin(transaction);
        CollectionRow row = LoadCollection(transaction, collection);
        if (row.Kind == MailSql.ViewKind)
        {
            throw new InvalidOperationException("View collections do not live on the server and cannot be renamed.");
        }

        List<(long Id, string Path, string? Delimiter)> siblings = transaction.Query(
            "SELECT id, path, delimiter FROM folder WHERE account_id = @account AND kind = @kind",
            r => (r.GetInt64(0), r.GetString(1), r.StringOrNull(2)),
            ("@account", row.Account),
            ("@kind", row.Kind));
        (long Id, string Path, string? Delimiter) current = siblings.Single(entry => entry.Id == row.Id);
        if (string.Equals(current.Path, path, StringComparison.Ordinal))
        {
            return;
        }

        if (siblings.Any(entry => entry.Id != row.Id && string.Equals(entry.Path, path, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException("Another collection of this account already has that path.");
        }

        string? delimiter = current.Delimiter ?? siblings.Select(entry => entry.Delimiter).FirstOrDefault(value => value is not null);
        Rename(transaction, row, current.Id, path);
        if (delimiter is not { Length: > 0 })
        {
            return;
        }

        string prefix = current.Path + delimiter;
        foreach ((long id, string childPath, _) in siblings.Where(entry => entry.Path.StartsWith(prefix, StringComparison.Ordinal)))
        {
            Rename(transaction, row, id, path + delimiter + childPath[prefix.Length..]);
        }
    }

    /// <summary>
    /// 使用者指定資料夾或標籤的角色，之後的偵測不再覆蓋它。指定一般以外的角色時，
    /// 同一帳號中原本有這個角色的集合改為一般。
    /// </summary>
    /// <exception cref="InvalidOperationException">集合是檢視集合，或角色的改變會讓使用標籤的帳號的副本落在不允許的資料夾。</exception>
    /// <exception cref="ArgumentException">所有郵件角色只能指定給使用標籤的帳號的資料夾。</exception>
    public void AssignRole(IWriteTransaction transaction, FolderId collection, CollectionRole role)
    {
        MailTransactionState state = Begin(transaction);
        CollectionRow row = LoadCollection(transaction, collection);
        if (row.Kind == MailSql.ViewKind)
        {
            throw new InvalidOperationException("View collections have fixed roles.");
        }

        AccountFacts facts = Account(transaction, state, row.Account);
        CollectionKind kind = row.Kind == MailSql.LabelKind ? CollectionKind.Label : CollectionKind.Folder;
        if (!IsRoleAllowed(kind, facts.UsesLabels, role))
        {
            throw new ArgumentException("Only folders of accounts that use labels can have the all mail role.", nameof(role));
        }

        string name = MailSql.Name(role);
        if (name != MailSql.GeneralRole && RoleHolder(transaction, row.Account, name, except: row.Id) is { } holder)
        {
            // 先讓出角色，唯一索引才允許指定給這個集合
            ChangeRole(transaction, state, facts, holder, MailSql.GeneralRole, holder.RoleSource);
            transaction.Changes.FolderChanged(new FolderId(holder.Id), new AccountId(row.Account), FolderChangeKind.Structure);
        }

        if (name != row.Role)
        {
            ChangeRole(transaction, state, facts, row, name, MailSql.UserSource);
            transaction.Changes.FolderChanged(collection, new AccountId(row.Account), FolderChangeKind.Structure);
        }
        else if (row.RoleSource != MailSql.UserSource)
        {
            transaction.Execute("UPDATE folder SET role_source = 'user' WHERE id = @id", ("@id", row.Id));
        }
    }

    /// <summary>
    /// 刪除資料夾或標籤。先讓以它為資料夾、目的地或標籤的未結束操作失敗（它們的來源或目的地已經不存在），
    /// 再移除其中的副本與標籤指派並重算，讓孤兒、成員關係與計數正確，最後刪除集合本身。
    /// </summary>
    /// <exception cref="InvalidOperationException">集合是檢視集合。</exception>
    public void DeleteCollection(IWriteTransaction transaction, FolderId collection)
    {
        MailTransactionState state = Begin(transaction);
        CollectionRow row = LoadCollection(transaction, collection);
        if (row.Kind == MailSql.ViewKind)
        {
            throw new InvalidOperationException("View collections are removed only with their account.");
        }

        // 本機封存的資料夾只能在空的時候刪除（DeleteArchiveFolder）；這裡會移除其中的副本，郵件因此成為孤兒
        RequireServerAccount(Account(transaction, state, row.Account));
        OperationWrites.FailUsingCollection(transaction, row.Id, Now(state));
        List<long> messages = transaction.Query("DELETE FROM placement WHERE folder_id = @id RETURNING message_id", r => r.GetInt64(0), ("@id", row.Id));
        messages.AddRange(transaction.Query("DELETE FROM message_label WHERE label_id = @id RETURNING message_id", r => r.GetInt64(0), ("@id", row.Id)));
        Touch(transaction, state, messages, threads: true, changed: true);

        // 草稿的集合被刪除時，本機副本要在同一次重算中離開它（改到所有郵件檢視集合），變更集才帶得出討論串離開這個集合
        if (row.Role == MailSql.DraftsRole)
        {
            ChangeRole(transaction, state, Account(transaction, state, row.Account), row, MailSql.GeneralRole, row.RoleSource);
        }

        Recompute(transaction, state);

        transaction.Execute("DELETE FROM folder WHERE id = @id", ("@id", row.Id));
        transaction.Changes.FolderChanged(collection, new AccountId(row.Account), FolderChangeKind.Structure);
    }

    private static void Rename(IWriteTransaction transaction, CollectionRow owner, long collection, string path)
    {
        transaction.Execute("UPDATE folder SET path = @path WHERE id = @id", ("@path", path), ("@id", collection));
        transaction.Changes.FolderChanged(new FolderId(collection), new AccountId(owner.Account), FolderChangeKind.Structure);
    }

    /// <summary>所有郵件角色只屬於使用標籤的帳號的資料夾。</summary>
    private static bool IsRoleAllowed(CollectionKind kind, bool usesLabels, CollectionRole role) =>
        role != CollectionRole.All || (usesLabels && kind == CollectionKind.Folder);

    /// <summary>使用標籤的帳號中，副本只能在這些角色的資料夾。</summary>
    private static bool IsPlacementRole(string role) =>
        role is MailSql.AllRole or MailSql.JunkRole or MailSql.TrashRole;

    private static CollectionRow? RoleHolder(IWriteTransaction transaction, long account, string role, long? except)
    {
        List<CollectionRow> rows = transaction.Query(
            "SELECT id, kind, role_source FROM folder WHERE account_id = @account AND role = @role",
            r => new CollectionRow(r.GetInt64(0), account, r.GetString(1), role, r.GetString(2)),
            ("@account", account),
            ("@role", role));
        return rows.Where(r => r.Id != except).Select(r => (CollectionRow?)r).FirstOrDefault();
    }

    /// <summary>
    /// 改變集合的角色。角色決定郵件的旗標與標籤的成員關係，所以其中的郵件與它們的討論串都要重算；
    /// 未結束的操作要在這裡搬進來或加上標籤的郵件也一樣，它們的待定副本與待定標籤就在這個集合。
    /// </summary>
    private static void ChangeRole(IWriteTransaction transaction, MailTransactionState state, AccountFacts facts, CollectionRow collection, string role, string source)
    {
        if (facts.UsesLabels && collection.Kind == MailSql.FolderKind && !IsPlacementRole(role)
            && transaction.Int64("SELECT EXISTS (SELECT 1 FROM placement WHERE folder_id = @id)", ("@id", collection.Id)) != 0)
        {
            throw new InvalidOperationException("In an account that uses labels, a folder with messages must keep the all mail, junk or trash role.");
        }

        transaction.Execute("UPDATE folder SET role = @role, role_source = @source WHERE id = @id", ("@role", role), ("@source", source), ("@id", collection.Id));
        if (collection.Role == MailSql.DraftsRole || role == MailSql.DraftsRole)
        {
            TouchLocalDrafts(transaction, state, collection.Account);
        }

        Touch(
            transaction,
            state,
            transaction.Query(
                $"""
                SELECT message_id FROM placement WHERE folder_id = @id
                UNION SELECT message_id FROM message_label WHERE label_id = @id
                UNION SELECT t.message_id FROM operation_target t JOIN operation o ON o.id = t.operation_id
                      WHERE o.state IN {OperationSql.Unfinished} AND (o.destination_id = @id OR o.label_id = @id)
                """,
                r => r.GetInt64(0),
                ("@id", collection.Id)),
            threads: true,
            changed: false);
    }
}
