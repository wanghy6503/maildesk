using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Storage.Mail;

/// <summary>本機封存帳號與它的第一個資料夾。</summary>
/// <param name="Account">帳號。</param>
/// <param name="Folder">建立帳號時一併建立的資料夾；帳號原本就存在時為 <see langword="null"/>。</param>
/// <param name="Created">這次建立了帳號；否則帳號原本就存在，沒有任何改變。</param>
public sealed record LocalArchiveAccount(AccountId Account, FolderId? Folder, bool Created);

/// <summary>寫入一封本機封存郵件的結果。</summary>
/// <param name="Message">郵件。</param>
/// <param name="Thread">所屬的討論串。</param>
/// <param name="Folder">郵件的本機副本所在的資料夾。</param>
/// <param name="Created">這次建立了郵件；否則本機封存中已有原始內容相同的郵件，它的資料與位置都沒有改變。</param>
public readonly record struct ArchivedMessage(MessageId Message, ThreadId Thread, FolderId Folder, bool Created);

/// <summary>
/// 本機封存的寫入：帳號、資料夾、匯入的郵件與本機副本，以及只改本機資料的已讀、星號、搬移與永久刪除。
/// </summary>
/// <remarks>
/// <para>
/// 本機封存是一種沒有伺服器的帳號（<c>account.kind = 'local_archive'</c>）：沒有供應者、位址、連線設定與寄件身分，
/// 每個設定檔最多一個。它的郵件以原始內容的 SHA-256 為識別鍵（<see cref="LocalArchiveKeyPrefix"/>），所以同一份原始內容只有一封；
/// 每封郵件恰好有一份本機副本，副本沒有世代與 UID，以郵件識別。
/// </para>
/// <para>
/// 同步、對帳與快取回收碰不到這些資料：同步只為有伺服器的帳號啟動，同步的寫入方法拒絕本機封存的帳號，
/// 以世代與 UID 指認副本的寫入比對不到沒有世代的本機副本，快取回收略過本機封存的郵件。
/// </para>
/// </remarks>
public sealed partial class MailStore
{
    /// <summary>本機封存郵件識別鍵的前置字串，後面接原始內容的 SHA-256（64 個小寫十六進位字元）；同步的識別鍵不會以它開頭。</summary>
    internal const string LocalArchiveKeyPrefix = "a:";

    /// <summary>資料庫中本機封存帳號的種類名稱。</summary>
    internal const string LocalArchiveKind = "local_archive";

    /// <summary>本機封存的郵件只有已讀與星號兩個旗標可以改變。</summary>
    private const PlacementFlagSet ArchiveFlags = PlacementFlagSet.Seen | PlacementFlagSet.Flagged;

    /// <summary>本機封存帳號；還沒有建立時為 <see langword="null"/>。</summary>
    public static AccountId? FindLocalArchive(IWriteTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        return transaction.Int64OrNull($"SELECT id FROM account WHERE kind = '{LocalArchiveKind}'") is { } id ? new AccountId(id) : null;
    }

    /// <summary>
    /// 取得本機封存帳號，沒有時建立它：帳號（名稱是 <paramref name="name"/>，沒有位址與供應者）、它的星號與所有郵件兩個檢視集合，
    /// 以及名稱是 <paramref name="folderName"/> 的第一個資料夾。本機封存沒有寄件身分。識別色與排列順序的規則與新增帳號相同。
    /// </summary>
    /// <param name="transaction">寫入交易。</param>
    /// <param name="name">建立時的帳號名稱；前後的空白會修剪掉。</param>
    /// <param name="folderName">建立時的第一個資料夾的名稱；前後的空白會修剪掉。</param>
    /// <exception cref="ArgumentException">名稱是空的或只有空白。</exception>
    public LocalArchiveAccount EnsureLocalArchive(IWriteTransaction transaction, string name, string folderName)
    {
        MailTransactionState state = Begin(transaction);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(folderName);
        if (FindLocalArchive(transaction) is { } existing)
        {
            return new LocalArchiveAccount(existing, null, Created: false);
        }

        Dictionary<long, long> used = transaction.Query(
                "SELECT identity_color, count(*) FROM account GROUP BY identity_color",
                r => (Color: r.GetInt64(0), Count: r.GetInt64(1)))
            .ToDictionary(r => r.Color, r => r.Count);
        long color = Enumerable.Range(1, IdentityColorCount).Select(c => (long)c).MinBy(c => used.GetValueOrDefault(c));
        long id = transaction.Int64(
            $"""
            INSERT INTO account (address, display_name, identity_color, provider, kind, sort_order, created_at)
            VALUES ('', @name, @color, NULL, '{LocalArchiveKind}', (SELECT coalesce(max(sort_order) + 1, 0) FROM account), @now)
            RETURNING id
            """,
            ("@name", name.Trim()),
            ("@color", color),
            ("@now", Now(state)));
        long starred = InsertView(transaction, id, MailSql.StarredViewRole);
        long allMail = InsertView(transaction, id, MailSql.AllMailViewRole);
        state.Accounts[id] = new AccountFacts(string.Empty, UsesLabels: false, IsLocalArchive: true);
        state.Views[id] = new AccountViews(starred, allMail);

        var account = new AccountId(id);
        transaction.Changes.AccountChanged(account);
        transaction.Changes.FolderChanged(new FolderId(starred), account, FolderChangeKind.Structure);
        transaction.Changes.FolderChanged(new FolderId(allMail), account, FolderChangeKind.Structure);
        FolderId folder = AddArchiveFolder(transaction, account, folderName);
        return new LocalArchiveAccount(account, folder, Created: true);
    }

    /// <summary>改變本機封存帳號的名稱。</summary>
    /// <exception cref="ArgumentException">名稱是空的或只有空白。</exception>
    /// <exception cref="InvalidOperationException">帳號不存在或不是本機封存。</exception>
    public void RenameLocalArchive(IWriteTransaction transaction, AccountId account, string name)
    {
        _ = Begin(transaction);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        RequireLocalArchive(transaction, account);
        if (transaction.Execute("UPDATE account SET display_name = @name WHERE id = @id AND display_name <> @name", ("@name", name.Trim()), ("@id", account.Value)) > 0)
        {
            transaction.Changes.AccountChanged(account);
        }
    }

    /// <summary>
    /// 在本機封存中新增一個資料夾。本機封存的資料夾沒有階層與角色；名稱不分大小寫不得與其他資料夾相同。
    /// </summary>
    /// <exception cref="ArgumentException">名稱是空的或只有空白。</exception>
    /// <exception cref="InvalidOperationException">帳號不存在或不是本機封存，或已有同名的資料夾。</exception>
    public FolderId AddArchiveFolder(IWriteTransaction transaction, AccountId account, string name)
    {
        _ = Begin(transaction);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        RequireLocalArchive(transaction, account);
        string trimmed = name.Trim();
        RequireUniqueFolderName(transaction, account, trimmed, except: null);
        long id = transaction.Int64(
            "INSERT INTO folder (account_id, kind, path) VALUES (@account, 'folder', @path) RETURNING id",
            ("@account", account.Value),
            ("@path", trimmed));
        transaction.Changes.FolderChanged(new FolderId(id), account, FolderChangeKind.Structure);
        return new FolderId(id);
    }

    /// <summary>改變本機封存一個資料夾的名稱；識別碼不變。</summary>
    /// <exception cref="ArgumentException">名稱是空的或只有空白。</exception>
    /// <exception cref="InvalidOperationException">資料夾不是本機封存的資料夾，或已有同名的資料夾。</exception>
    public void RenameArchiveFolder(IWriteTransaction transaction, FolderId folder, string name)
    {
        _ = Begin(transaction);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        CollectionRow row = RequireArchiveFolder(transaction, folder);
        string trimmed = name.Trim();
        RequireUniqueFolderName(transaction, new AccountId(row.Account), trimmed, except: row.Id);
        if (transaction.Execute("UPDATE folder SET path = @path WHERE id = @id AND path <> @path", ("@path", trimmed), ("@id", row.Id)) > 0)
        {
            transaction.Changes.FolderChanged(folder, new AccountId(row.Account), FolderChangeKind.Structure);
        }
    }

    /// <summary>刪除本機封存中一個空的資料夾。</summary>
    /// <exception cref="InvalidOperationException">資料夾不是本機封存的資料夾，或其中還有郵件。</exception>
    public void DeleteArchiveFolder(IWriteTransaction transaction, FolderId folder)
    {
        _ = Begin(transaction);
        CollectionRow row = RequireArchiveFolder(transaction, folder);
        if (transaction.Int64("SELECT EXISTS (SELECT 1 FROM placement WHERE folder_id = @id)", ("@id", row.Id)) != 0)
        {
            throw new InvalidOperationException("Only an empty local archive folder can be deleted.");
        }

        transaction.Execute("DELETE FROM folder WHERE id = @id", ("@id", row.Id));
        transaction.Changes.FolderChanged(folder, new AccountId(row.Account), FolderChangeKind.Structure);
    }

    /// <summary>
    /// 寫入一封匯入的郵件與它的本機副本。識別鍵是 <see cref="LocalArchiveKeyPrefix"/> 加上原始內容的雜湊：
    /// 本機封存中已有原始內容相同的郵件時傳回它（與它所在的資料夾），不改變它的任何資料。
    /// 否則以收信時間（沒有時是 Date 標頭）產生識別碼、在本機封存之內歸入討論串，寫入標頭、MIME 結構、完整原始內容的參照與本機副本；
    /// 下載完整性因此是完整原始內容。MIME 部分的內容與摘要由呼叫端在同一個交易中以 <see cref="WritePartContent"/> 與 <see cref="SetSnippet"/> 寫入。
    /// 原始內容的檔案必須已經完整存在於內容檔案區。
    /// </summary>
    /// <param name="transaction">寫入交易。</param>
    /// <param name="folder">本機封存的資料夾。</param>
    /// <param name="message">由原始內容解析的郵件；<see cref="IncomingMessage.ProviderMessageId"/> 與 <see cref="IncomingMessage.ProviderThreadId"/> 不使用。</param>
    /// <param name="rawContentHash">原始內容的 SHA-256（64 個小寫十六進位字元）。</param>
    /// <param name="flags">本機副本的旗標；只能是已讀與星號。</param>
    /// <exception cref="InvalidOperationException">資料夾不是本機封存的資料夾。</exception>
    /// <exception cref="ArgumentException">雜湊的格式不對，或旗標不只已讀與星號。</exception>
    public ArchivedMessage WriteArchiveMessage(IWriteTransaction transaction, FolderId folder, IncomingMessage message, string rawContentHash, PlacementFlagSet flags)
    {
        MailTransactionState state = Begin(transaction);
        ArgumentNullException.ThrowIfNull(message);
        ValidateHash(rawContentHash);
        if ((flags & ~ArchiveFlags) != 0)
        {
            throw new ArgumentException("A local archive copy is only read or starred.", nameof(flags));
        }

        CollectionRow row = RequireArchiveFolder(transaction, folder);
        var account = new AccountId(row.Account);
        string key = LocalArchiveKeyPrefix + rawContentHash;
        List<(long Id, long Thread, long Folder)> existing = transaction.Query(
            """
            SELECT m.id, m.thread_id, coalesce(p.folder_id, @folder) FROM message m LEFT JOIN placement p ON p.message_id = m.id AND p.uid IS NULL
            WHERE m.account_id = @account AND m.identity_key = @key
            """,
            r => (r.GetInt64(0), r.GetInt64(1), r.GetInt64(2)),
            ("@account", account.Value),
            ("@key", key),
            ("@folder", row.Id));
        if (existing.Count > 0)
        {
            return new ArchivedMessage(new MessageId(existing[0].Id), new ThreadId(existing[0].Thread), new FolderId(existing[0].Folder), Created: false);
        }

        // 本機封存的郵件不以提供者的識別歸入討論串：只以參照歸入同一個本機封存之內的討論串
        IncomingMessage local = message with { ProviderMessageId = null, ProviderThreadId = null };
        StoredMessage stored = InsertMessage(transaction, state, account, Account(transaction, state, account.Value), key, local);
        transaction.Execute(
            "UPDATE message SET raw_content_hash = @hash, raw_fetched_at = @now, download_state = 2 WHERE id = @id",
            ("@hash", rawContentHash),
            ("@now", Now(state)),
            ("@id", stored.Id.Value));
        transaction.Execute(
            "INSERT INTO placement (message_id, folder_id, flags) VALUES (@message, @folder, @flags)",
            ("@message", stored.Id.Value),
            ("@folder", row.Id),
            ("@flags", (long)flags));
        return new ArchivedMessage(stored.Id, stored.Thread, folder, Created: true);
    }

    /// <summary>
    /// 設定本機封存一封郵件的已讀或星號旗標，只改本機資料。
    /// </summary>
    /// <param name="transaction">寫入交易。</param>
    /// <param name="message">本機封存的郵件。</param>
    /// <param name="flag">已讀或星號。</param>
    /// <param name="value">目標值。</param>
    /// <returns>改變之前的值；郵件不是本機封存的郵件或已不存在時為 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentException">旗標不是已讀或星號其中之一。</exception>
    public bool? SetArchiveFlag(IWriteTransaction transaction, MessageId message, PlacementFlagSet flag, bool value)
    {
        MailTransactionState state = Begin(transaction);
        if (flag is not (PlacementFlagSet.Seen or PlacementFlagSet.Flagged))
        {
            throw new ArgumentException("Only the read and starred flags of a local archive copy change.", nameof(flag));
        }

        if (ArchiveCopy(transaction, message) is not { } copy)
        {
            return null;
        }

        bool previous = (copy.Flags & (long)flag) != 0;
        if (previous != value)
        {
            transaction.Execute(
                value ? "UPDATE placement SET flags = flags | @bit WHERE id = @id" : "UPDATE placement SET flags = flags & ~@bit WHERE id = @id",
                ("@bit", (long)flag),
                ("@id", copy.Placement));
            Touch(transaction, state, copy.Row, thread: false);
        }

        return previous;
    }

    /// <summary>把本機封存一封郵件的本機副本移到同一個本機封存的另一個資料夾，只改本機資料。</summary>
    /// <returns>原本所在的資料夾；郵件不是本機封存的郵件或已不存在時為 <see langword="null"/>。</returns>
    /// <exception cref="InvalidOperationException">目的地不是同一個本機封存的資料夾。</exception>
    public FolderId? MoveArchiveCopy(IWriteTransaction transaction, MessageId message, FolderId destination)
    {
        MailTransactionState state = Begin(transaction);
        if (ArchiveCopy(transaction, message) is not { } copy)
        {
            return null;
        }

        CollectionRow target = RequireArchiveFolder(transaction, destination);
        if (target.Account != copy.Row.Account)
        {
            throw new InvalidOperationException("A local archive copy only moves between folders of its own archive.");
        }

        if (copy.Folder != target.Id)
        {
            transaction.Execute("UPDATE placement SET folder_id = @folder WHERE id = @id", ("@folder", target.Id), ("@id", copy.Placement));
            Touch(transaction, state, copy.Row, thread: true);
        }

        return new FolderId(copy.Folder);
    }

    /// <summary>
    /// 永久刪除本機封存的郵件：郵件、它的副本、MIME 部分與參照一併刪除，討論串的最後一封郵件被刪除時連同討論串刪除。
    /// 不是本機封存的郵件或已不存在的郵件略過。
    /// </summary>
    /// <returns>刪除之後不再被任何郵件參照的內容雜湊；內容檔案區刪除它們之前仍要確認沒有其他來源參照。</returns>
    public IReadOnlyList<string> DeleteArchiveMessages(IWriteTransaction transaction, IReadOnlyCollection<MessageId> messages)
    {
        MailTransactionState state = Begin(transaction);
        ArgumentNullException.ThrowIfNull(messages);
        List<MessageRow> rows = transaction.Query(
            $"""
            SELECT m.id, m.account_id, m.thread_id FROM message m JOIN account a ON a.id = m.account_id
            WHERE m.id IN (SELECT value FROM json_each(@ids)) AND a.kind = '{LocalArchiveKind}'
            """,
            r => new MessageRow(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2)),
            ("@ids", MailSql.JsonArray(messages.Select(m => m.Value).Distinct())));
        if (rows.Count == 0)
        {
            return [];
        }

        string ids = MailSql.JsonArray(rows.Select(r => r.Id));
        List<string> hashes = ReferencedHashes(transaction, ids);
        transaction.Execute("DELETE FROM message WHERE id IN (SELECT value FROM json_each(@ids))", ("@ids", ids));
        MailWriteLog log = transaction.State<MailWriteLog>();
        foreach (MessageRow row in rows)
        {
            state.Messages.Remove(row.Id);
            state.Threads.Add(row.Thread);
            log.MessageDeleted(row.Id);
            transaction.Changes.MessageChanged(new MessageId(row.Id), new ThreadId(row.Thread), new AccountId(row.Account));
        }

        // 先依剩下的郵件重算討論串的成員關係與計數，再刪除已經沒有任何郵件的討論串
        Recompute(transaction, state);
        HashSet<FolderId> none = [];
        foreach ((long thread, long account) in transaction.Query(
            """
            DELETE FROM thread
            WHERE id IN (SELECT value FROM json_each(@threads)) AND NOT EXISTS (SELECT 1 FROM message WHERE message.thread_id = thread.id)
            RETURNING id, account_id
            """,
            r => (r.GetInt64(0), r.GetInt64(1)),
            ("@threads", MailSql.JsonArray(rows.Select(r => r.Thread).Distinct()))))
        {
            state.Threads.Remove(thread);
            transaction.Changes.ThreadChanged(new ThreadId(thread), new AccountId(account), none, none);
        }

        return Unreferenced(transaction, hashes);
    }

    /// <summary>同步的寫入（資料夾的列出、新郵件與副本）只屬於有伺服器的帳號。</summary>
    /// <exception cref="InvalidOperationException">帳號是本機封存。</exception>
    private static void RequireServerAccount(AccountFacts facts)
    {
        if (facts.IsLocalArchive)
        {
            throw new InvalidOperationException("The local archive has no server; synchronization never writes into it.");
        }
    }

    private static void RequireLocalArchive(IWriteTransaction transaction, AccountId account)
    {
        if (transaction.Int64OrNull($"SELECT 1 FROM account WHERE id = @id AND kind = '{LocalArchiveKind}'", ("@id", account.Value)) is null)
        {
            throw new InvalidOperationException($"Account {account.Value} is not the local archive.");
        }
    }

    private static CollectionRow RequireArchiveFolder(IWriteTransaction transaction, FolderId folder)
    {
        List<CollectionRow> rows = transaction.Query(
            $"""
            SELECT f.id, f.account_id, f.kind, f.role, f.role_source FROM folder f JOIN account a ON a.id = f.account_id
            WHERE f.id = @id AND f.kind = 'folder' AND a.kind = '{LocalArchiveKind}'
            """,
            r => new CollectionRow(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4)),
            ("@id", folder.Value));
        return rows.Count > 0 ? rows[0] : throw new InvalidOperationException($"Collection {folder.Value} is not a local archive folder.");
    }

    /// <summary>名稱與同一個本機封存的其他資料夾不分大小寫（序數比較）都不相同。</summary>
    private static void RequireUniqueFolderName(IWriteTransaction transaction, AccountId account, string name, long? except)
    {
        bool taken = transaction.Query(
                "SELECT id, path FROM folder WHERE account_id = @account AND kind = 'folder'",
                r => (Id: r.GetInt64(0), Path: r.GetString(1)),
                ("@account", account.Value))
            .Exists(row => row.Id != except && string.Equals(row.Path, name, StringComparison.OrdinalIgnoreCase));
        if (taken)
        {
            throw new InvalidOperationException("The local archive already has a folder with this name.");
        }
    }

    /// <summary>本機封存郵件的本機副本；郵件不是本機封存的郵件或已不存在時為 <see langword="null"/>。</summary>
    private static ArchiveCopyRow? ArchiveCopy(IWriteTransaction transaction, MessageId message)
    {
        List<ArchiveCopyRow> rows = transaction.Query(
            $"""
            SELECT p.id, p.folder_id, p.flags, m.id, m.account_id, m.thread_id
            FROM placement p JOIN message m ON m.id = p.message_id JOIN account a ON a.id = m.account_id
            WHERE p.message_id = @id AND p.uid IS NULL AND a.kind = '{LocalArchiveKind}'
            """,
            r => new ArchiveCopyRow(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), new MessageRow(r.GetInt64(3), r.GetInt64(4), r.GetInt64(5))),
            ("@id", message.Value));
        return rows.Count > 0 ? rows[0] : null;
    }

    private readonly record struct ArchiveCopyRow(long Placement, long Folder, long Flags, MessageRow Row);
}
