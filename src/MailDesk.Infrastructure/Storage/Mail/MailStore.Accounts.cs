using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Storage.Mail;

public sealed partial class MailStore
{
    /// <summary>識別色的數量，編號 1 到 8。</summary>
    private const int IdentityColorCount = 8;

    /// <summary>
    /// 新增帳號，同時建立它的星號與所有郵件兩個檢視集合。識別色是目前使用的帳號最少的顏色中編號最小的一個；
    /// 排列順序接在所有帳號之後。是否使用標籤在第一次連線時以 <see cref="SetUsesLabels"/> 寫入。
    /// </summary>
    public AccountId AddAccount(IWriteTransaction transaction, NewAccount account)
    {
        MailTransactionState state = Begin(transaction);
        ArgumentNullException.ThrowIfNull(account);
        ArgumentException.ThrowIfNullOrWhiteSpace(account.Address);

        Dictionary<long, long> used = transaction.Query(
                "SELECT identity_color, count(*) FROM account GROUP BY identity_color",
                r => (Color: r.GetInt64(0), Count: r.GetInt64(1)))
            .ToDictionary(r => r.Color, r => r.Count);
        long color = Enumerable.Range(1, IdentityColorCount).Select(c => (long)c).MinBy(c => used.GetValueOrDefault(c));
        long sortOrder = transaction.Int64("SELECT coalesce(max(sort_order) + 1, 0) FROM account");

        long id = transaction.Int64(
            """
            INSERT INTO account (address, display_name, identity_color, provider, sort_order, created_at)
            VALUES (@address, @displayName, @color, @provider, @sortOrder, @now)
            RETURNING id
            """,
            ("@address", account.Address),
            ("@displayName", account.DisplayName),
            ("@color", color),
            ("@provider", MailSql.Name(account.Provider)),
            ("@sortOrder", sortOrder),
            ("@now", Now(state)));
        long starred = InsertView(transaction, id, MailSql.StarredViewRole);
        long allMail = InsertView(transaction, id, MailSql.AllMailViewRole);

        // 每個帳號恰好有一個帳號身分，位址就是登入的信箱；寄件與「我的位址」都從身分開始
        transaction.Execute(
            """
            INSERT INTO identity (account_id, address, display_name, is_account, sort_order, created_at)
            VALUES (@account, @address, @displayName, 1, 0, @now)
            """,
            ("@account", id),
            ("@address", account.Address),
            ("@displayName", account.DisplayName),
            ("@now", Now(state)));
        state.Accounts[id] = new AccountFacts(account.Address, UsesLabels: false);
        state.Views[id] = new AccountViews(starred, allMail);

        var accountId = new AccountId(id);
        transaction.Changes.AccountChanged(accountId);
        transaction.Changes.FolderChanged(new FolderId(starred), accountId, FolderChangeKind.Structure);
        transaction.Changes.FolderChanged(new FolderId(allMail), accountId, FolderChangeKind.Structure);
        return accountId;
    }

    /// <summary>
    /// 寫入帳號是否使用標籤。它決定識別鍵、歸入討論串與副本的規則，所以只能在帳號還沒有任何資料夾或標籤時改變。
    /// </summary>
    /// <exception cref="InvalidOperationException">帳號已經有資料夾或標籤，而且值不同。</exception>
    public void SetUsesLabels(IWriteTransaction transaction, AccountId account, bool usesLabels)
    {
        MailTransactionState state = Begin(transaction);
        AccountFacts facts = Account(transaction, state, account.Value);
        if (facts.UsesLabels == usesLabels)
        {
            return;
        }

        if (transaction.Int64("SELECT count(*) FROM folder WHERE account_id = @account AND kind <> 'view'", ("@account", account.Value)) > 0)
        {
            throw new InvalidOperationException("Whether an account uses labels can only change before it has any folder or label.");
        }

        transaction.Execute("UPDATE account SET uses_labels = @value WHERE id = @account", ("@value", usesLabels), ("@account", account.Value));
        state.Accounts[account.Value] = facts with { UsesLabels = usesLabels };
        transaction.Changes.AccountChanged(account);
    }

    /// <summary>
    /// 刪除帳號與它的所有資料：集合、討論串、參照、郵件、副本、標籤指派與 MIME 部分都由資料庫串聯刪除。
    /// </summary>
    /// <returns>刪除之後不再被任何郵件參照的內容雜湊。</returns>
    public IReadOnlyList<string> DeleteAccount(IWriteTransaction transaction, AccountId account)
    {
        MailTransactionState state = Begin(transaction);
        long id = account.Value;
        Account(transaction, state, id);

        // 成員關係列只由重算寫入，表中的值就是這些討論串在這個交易開始時（或上一次重算後）所屬的集合
        var before = new Dictionary<long, HashSet<FolderId>>();
        foreach (long thread in transaction.Query("SELECT id FROM thread WHERE account_id = @id", r => r.GetInt64(0), ("@id", id)))
        {
            before[thread] = [];
        }

        foreach ((long thread, long folder) in transaction.Query(
            "SELECT tf.thread_id, tf.folder_id FROM thread_folder tf JOIN thread t ON t.id = tf.thread_id WHERE t.account_id = @id",
            r => (r.GetInt64(0), r.GetInt64(1)),
            ("@id", id)))
        {
            before[thread].Add(new FolderId(folder));
        }

        List<long> folders = transaction.Query("SELECT id FROM folder WHERE account_id = @id", r => r.GetInt64(0), ("@id", id));
        List<long> messages = transaction.Query("SELECT id FROM message WHERE account_id = @id", r => r.GetInt64(0), ("@id", id));
        List<string> hashes = transaction.Query(
            """
            SELECT p.content_hash FROM message_part p JOIN message m ON m.id = p.message_id
            WHERE m.account_id = @id AND p.content_hash IS NOT NULL
            UNION
            SELECT raw_content_hash FROM message WHERE account_id = @id AND raw_content_hash IS NOT NULL
            """,
            r => r.GetString(0),
            ("@id", id));

        // 郵件的 thread_id 沒有串聯刪除，但郵件與討論串都由帳號串聯刪除；外鍵在敘述結束時才檢查，所以一個敘述就能刪除全部
        transaction.Execute("DELETE FROM account WHERE id = @id", ("@id", id));

        state.Accounts.Remove(id);
        state.Views.Remove(id);
        MailWriteLog log = transaction.State<MailWriteLog>();
        foreach (long message in messages)
        {
            state.Messages.Remove(message);
            log.MessageDeleted(message);
        }

        HashSet<FolderId> none = [];
        foreach ((long thread, HashSet<FolderId> collections) in before)
        {
            state.Threads.Remove(thread);
            transaction.Changes.ThreadChanged(new ThreadId(thread), account, collections, none);
        }

        foreach (long folder in folders)
        {
            transaction.Changes.FolderChanged(new FolderId(folder), account, FolderChangeKind.Structure);
        }

        transaction.Changes.AccountChanged(account);
        return Unreferenced(transaction, hashes);
    }

    private static long InsertView(IWriteTransaction transaction, long account, string role) =>
        transaction.Int64(
            "INSERT INTO folder (account_id, kind, path, role) VALUES (@account, 'view', @role, @role) RETURNING id",
            ("@account", account),
            ("@role", role));

    private static AccountViews Views(IWriteTransaction transaction, MailTransactionState state, long account)
    {
        if (!state.Views.TryGetValue(account, out AccountViews views))
        {
            long starred = 0;
            long allMail = 0;
            foreach ((long id, string role) in transaction.Query(
                "SELECT id, role FROM folder WHERE account_id = @account AND kind = 'view'",
                r => (r.GetInt64(0), r.GetString(1)),
                ("@account", account)))
            {
                if (role == MailSql.StarredViewRole)
                {
                    starred = id;
                }
                else if (role == MailSql.AllMailViewRole)
                {
                    allMail = id;
                }
            }

            views = new AccountViews(starred, allMail);
            state.Views[account] = views;
        }

        return views;
    }
}
