using System.Globalization;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Reading;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Storage.Reading;

/// <summary>
/// 資料夾窗格：帳號順序、資料夾樹、同一層的排列、計數與跨帳號計數，以及資料變更後的通知與去抖動。
/// 寫入與讀取都同步執行，通知的計時器只在測試推進時間時到期。
/// </summary>
public sealed class MailboxDirectoryTests : IDisposable
{
    private static readonly TimeSpan Quiet = StorageMailboxDirectory.Quiet;
    private static readonly TimeSpan MaxDelay = StorageMailboxDirectory.MaxDelay;

    private readonly MailFixture _mail = new();
    private readonly ManualTimeProvider _time = new(MailFixture.Start);
    private readonly StorageMailboxDirectory _directory;
    private readonly CultureInfo _originalCulture = CultureInfo.CurrentCulture;
    private int _notifications;
    private long _uid;

    public MailboxDirectoryTests()
    {
        _directory = new StorageMailboxDirectory(_mail.Storage, _mail.Storage, _time, NullLogger<StorageMailboxDirectory>.Instance);
        _directory.Changed += (_, _) => _notifications++;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
    }

    private MailStore Store => _mail.Store;

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _originalCulture;
        _directory.Dispose();
        _mail.Dispose();
    }

    [Fact]
    public async Task Without_accounts_the_snapshot_is_empty_and_every_cross_account_count_is_zero()
    {
        MailboxDirectory snapshot = await GetAsync();

        Assert.Empty(snapshot.Accounts);
        Assert.All(snapshot.CrossAccountCounts.Values, counts => Assert.Equal(default, counts));
    }

    [Fact]
    public async Task Accounts_follow_their_sort_order_and_keep_the_order_they_were_added_in_until_sorted()
    {
        AccountId first = await _mail.AddAccountAsync("first@example.com");
        AccountId second = await _mail.AddAccountAsync("second@example.com");
        AccountId third = await _mail.AddAccountAsync("third@example.com");
        Assert.Equal([first, second, third], (await GetAsync()).Accounts.Select(a => a.Account.Id));

        // 使用者把第三個帳號排到最前面
        Execute("UPDATE account SET sort_order = -1 WHERE id = @id", ("@id", third.Value));

        MailboxDirectory snapshot = await GetAsync();
        Assert.Equal([third, first, second], snapshot.Accounts.Select(a => a.Account.Id));
        Account account = snapshot.Accounts[0].Account;
        Assert.Equal("third@example.com", account.Address);
        Assert.Equal("Me", account.Name);
    }

    [Fact]
    public async Task Folders_form_a_tree_by_path_and_delimiter_and_each_level_is_ordered_by_role_then_name()
    {
        AccountId account = await _mail.AddAccountAsync();
        Dictionary<string, FolderId> ids = [];
        foreach ((string path, CollectionRole role) in new[]
        {
            ("Zeta", CollectionRole.General),
            ("Trash", CollectionRole.Trash),
            ("Projects/Web/Bugs", CollectionRole.General),
            ("alpha", CollectionRole.General),
            ("Projects", CollectionRole.General),
            ("Junk", CollectionRole.Junk),
            ("Archive", CollectionRole.Archive),
            ("Projects/Web", CollectionRole.General),
            ("Sent Items", CollectionRole.Sent),
            ("Drafts", CollectionRole.Drafts),
            ("INBOX", CollectionRole.Inbox),
            ("Lost/Child", CollectionRole.General),
            ("Projects/App", CollectionRole.General),
        })
        {
            ids[path] = await _mail.CollectionAsync(account, path, role);
        }

        AccountFolders folders = Assert.Single((await GetAsync()).Accounts);

        // 檢視集合（星號、所有郵件）不出現在樹中；找不到上層的一般項目在最上層，以完整路徑為名稱
        Assert.Equal(
            ["INBOX", "Drafts", "Sent Items", "Archive", "Junk", "Trash", "alpha", "Lost/Child", "Projects", "Zeta"],
            folders.Folders.Select(f => f.Name));
        Assert.Equal(
            [FolderRole.Inbox, FolderRole.Drafts, FolderRole.Sent, FolderRole.Archive, FolderRole.Junk, FolderRole.Trash],
            folders.Folders.Take(6).Select(f => f.Role));
        Assert.All(folders.Folders.Skip(6), f => Assert.Equal(FolderRole.General, f.Role));
        Assert.Equal(ids["Lost/Child"], folders.Folders[7].Id);

        MailFolder projects = folders.Folders[8];
        Assert.Equal(["App", "Web"], projects.Children.Select(f => f.Name));
        MailFolder web = projects.Children[1];
        Assert.Equal(ids["Projects/Web"], web.Id);
        MailFolder bugs = Assert.Single(web.Children);
        Assert.Equal(("Bugs", ids["Projects/Web/Bugs"]), (bugs.Name, bugs.Id));
        Assert.Empty(bugs.Children);
        Assert.All(folders.Folders, f => Assert.False(f.IsLabel));
    }

    [Fact]
    public async Task An_account_that_uses_labels_shows_its_folders_and_labels_together_with_all_mail_as_archive()
    {
        AccountId account = await _mail.AddAccountAsync("me@gmail.example", usesLabels: true);
        await _mail.CollectionAsync(account, "Work/Q1", kind: CollectionKind.Label);
        await _mail.CollectionAsync(account, "[Gmail]/Trash", CollectionRole.Trash);
        await _mail.CollectionAsync(account, "Work", kind: CollectionKind.Label);
        await _mail.CollectionAsync(account, "[Gmail]/All Mail", CollectionRole.All);
        await _mail.CollectionAsync(account, "[Gmail]/Sent Mail", CollectionRole.Sent, CollectionKind.Label);
        await _mail.CollectionAsync(account, "INBOX", CollectionRole.Inbox, CollectionKind.Label);
        // Gmail 在 IMAP 中隱藏了上層標籤：與最上層同名的標籤要能分辨
        await _mail.CollectionAsync(account, "[Imap]/Trash", kind: CollectionKind.Label);
        await _mail.CollectionAsync(account, "Trash", kind: CollectionKind.Label);

        AccountFolders folders = Assert.Single((await GetAsync()).Accounts);

        Assert.Equal(["INBOX", "Sent Mail", "All Mail", "Trash", "[Imap]/Trash", "Trash", "Work"], folders.Folders.Select(f => f.Name));
        Assert.Equal(
            [FolderRole.Inbox, FolderRole.Sent, FolderRole.Archive, FolderRole.Trash, FolderRole.General, FolderRole.General, FolderRole.General],
            folders.Folders.Select(f => f.Role));
        Assert.Equal([true, true, false, false, true, true, true], folders.Folders.Select(f => f.IsLabel));
        Assert.Equal("Q1", Assert.Single(folders.Folders[6].Children).Name);
    }

    [Theory]
    [InlineData("en-US", new[] { "alpha", "Beta", "gamma" })]
    [InlineData("zh-TW", new[] { "一", "二", "三" })]
    public async Task General_folders_are_ordered_by_name_with_the_rules_of_the_current_culture(string culture, string[] expected)
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        AccountId account = await _mail.AddAccountAsync();
        foreach (string name in expected.Reverse())
        {
            await _mail.CollectionAsync(account, name);
        }

        // 序數比較會得到不同的順序：大寫排在小寫之前，「三」（U+4E09）排在「二」（U+4E8C）之前
        Assert.NotEqual(expected, expected.Order(StringComparer.Ordinal));
        Assert.Equal(expected, Assert.Single((await GetAsync()).Accounts).Folders.Select(f => f.Name));
    }

    [Fact]
    public async Task Counts_come_from_the_collections_and_cross_account_counts_add_up_the_collections_with_the_same_role()
    {
        AccountId a = await _mail.AddAccountAsync("a@example.com");
        AccountId b = await _mail.AddAccountAsync("b@example.com");
        FolderId inboxA = await _mail.CollectionAsync(a, "INBOX", CollectionRole.Inbox);
        FolderId sentA = await _mail.CollectionAsync(a, "Sent", CollectionRole.Sent);
        FolderId inboxB = await _mail.CollectionAsync(b, "INBOX", CollectionRole.Inbox);
        FolderId draftsB = await _mail.CollectionAsync(b, "Drafts", CollectionRole.Drafts);

        await DeliverAsync(a, inboxA, "a1", PlacementFlagSet.None);
        await DeliverAsync(a, inboxA, "a2", PlacementFlagSet.Seen | PlacementFlagSet.Flagged);
        await DeliverAsync(a, sentA, "a3", PlacementFlagSet.Seen);
        await DeliverAsync(b, inboxB, "b1", PlacementFlagSet.Flagged);
        await DeliverAsync(b, draftsB, "b2", PlacementFlagSet.Draft);

        MailboxDirectory snapshot = await GetAsync();

        foreach (FolderId folder in new[] { inboxA, sentA, inboxB, draftsB })
        {
            (long threads, long unread) = _mail.Counts(folder);
            MailFolder shown = snapshot.Accounts.SelectMany(account => account.Folders).Single(f => f.Id == folder);
            Assert.Equal(new FolderCounts((int)unread, (int)threads), shown.Counts);
        }

        Assert.Equal(new FolderCounts(Unread: 2, Total: 3), snapshot.CrossAccountCounts[MailboxViewKind.UnifiedInbox]);
        Assert.Equal(new FolderCounts(0, 1), snapshot.CrossAccountCounts[MailboxViewKind.Sent]);
        Assert.Equal(new FolderCounts(0, 1), snapshot.CrossAccountCounts[MailboxViewKind.Drafts]);
        Assert.Equal(new FolderCounts(1, 2), snapshot.CrossAccountCounts[MailboxViewKind.Starred]);
        Assert.Equal(new FolderCounts(2, 5), snapshot.CrossAccountCounts[MailboxViewKind.AllMail]);
    }

    [Fact]
    public async Task New_mail_raises_changed_after_the_quiet_period_and_the_new_snapshot_has_the_new_counts()
    {
        AccountId account = await _mail.AddAccountAsync();
        FolderId inbox = await _mail.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        Settle();
        _notifications = 0;

        await DeliverAsync(account, inbox, "new", PlacementFlagSet.None);
        _time.Advance(Quiet - TimeSpan.FromMilliseconds(1));
        Assert.Equal(0, _notifications);
        _time.Advance(TimeSpan.FromMilliseconds(1));

        Assert.Equal(1, _notifications);
        MailboxDirectory snapshot = await GetAsync();
        Assert.Equal(new FolderCounts(1, 1), Single(snapshot).Counts);
        Assert.Equal(new FolderCounts(1, 1), snapshot.CrossAccountCounts[MailboxViewKind.UnifiedInbox]);
    }

    [Fact]
    public async Task A_flag_change_that_changes_the_unread_count_raises_changed()
    {
        AccountId account = await _mail.AddAccountAsync();
        FolderId inbox = await _mail.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        long uid = await DeliverAsync(account, inbox, "m", PlacementFlagSet.None);
        Settle();
        _notifications = 0;

        await _mail.WriteAsync(t => Store.SetPlacementFlags(t, inbox, 1, uid, PlacementFlagSet.Seen));
        Settle();

        Assert.Equal(1, _notifications);
        Assert.Equal(new FolderCounts(0, 1), Single(await GetAsync()).Counts);
    }

    [Fact]
    public async Task A_new_or_renamed_collection_raises_changed_and_appears_in_the_new_snapshot()
    {
        AccountId account = await _mail.AddAccountAsync();
        await _mail.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        Settle();
        _notifications = 0;

        FolderId reports = await _mail.CollectionAsync(account, "Reports");
        Settle();
        Assert.Equal(1, _notifications);
        Assert.Equal(["INBOX", "Reports"], Assert.Single((await GetAsync()).Accounts).Folders.Select(f => f.Name));

        // 改名在同步中以結構變更表達：路徑改變，集合的識別碼不變
        await _mail.WriteAsync(t =>
        {
            Execute(t, "UPDATE folder SET path = 'Old Reports' WHERE id = @id", ("@id", reports.Value));
            t.Changes.FolderChanged(reports, account, FolderChangeKind.Structure);
        });
        Settle();
        Assert.Equal(2, _notifications);
        MailFolder renamed = Assert.Single((await GetAsync()).Accounts).Folders[1];
        Assert.Equal((reports, "Old Reports"), (renamed.Id, renamed.Name));
    }

    [Fact]
    public async Task A_new_account_raises_changed_and_appears_in_the_new_snapshot()
    {
        await _mail.AddAccountAsync("first@example.com");
        Settle();
        _notifications = 0;

        AccountId second = await _mail.AddAccountAsync("second@example.com");
        Settle();

        Assert.Equal(1, _notifications);
        Assert.Equal(second, (await GetAsync()).Accounts[^1].Account.Id);
    }

    [Fact]
    public async Task Changes_that_leave_accounts_and_collections_alone_do_not_raise_changed()
    {
        AccountId account = await _mail.AddAccountAsync();
        FolderId inbox = await _mail.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        StoredMessage message = await _mail.WriteAsync(t =>
        {
            StoredMessage stored = Store.WriteMessage(t, account, TestMail.Message("<m@test>"));
            Store.UpsertPlacement(t, stored.Id, inbox, 1, ++_uid, PlacementFlagSet.Seen);
            return stored;
        });
        Settle();
        _notifications = 0;

        // 摘要只改變討論串的內容，不改變任何集合的計數
        await _mail.WriteAsync(t => Store.SetSnippet(t, message.Id, "Hello"));
        Settle();

        Assert.True(_mail.LastChanges.Threads.Count > 0);
        Assert.Empty(_mail.LastChanges.Folders);
        Assert.Equal(0, _notifications);
    }

    [Fact]
    public async Task A_burst_of_changes_raises_changed_once_after_the_last_and_continuous_changes_at_the_latest_after_the_first()
    {
        AccountId account = await _mail.AddAccountAsync();
        FolderId inbox = await _mail.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        Settle();
        _notifications = 0;

        // 間隔小於安靜期的連續變更：只在最後一個之後通知一次
        await DeliverAsync(account, inbox, "b1", PlacementFlagSet.None);
        _time.Advance(Quiet / 2);
        await DeliverAsync(account, inbox, "b2", PlacementFlagSet.None);
        _time.Advance(Quiet / 2);
        Assert.Equal(0, _notifications);
        _time.Advance(Quiet / 2);
        Assert.Equal(1, _notifications);

        // 一直有變更時，最遲在第一個之後的上限時間通知
        _notifications = 0;
        TimeSpan elapsed = TimeSpan.Zero;
        int index = 0;
        while (elapsed < MaxDelay)
        {
            await DeliverAsync(account, inbox, $"c{index++}", PlacementFlagSet.None);
            _time.Advance(Quiet - TimeSpan.FromMilliseconds(10));
            elapsed += Quiet - TimeSpan.FromMilliseconds(10);
            Assert.True(_notifications == (elapsed >= MaxDelay ? 1 : 0), $"Unexpected notification count {_notifications} after {elapsed.TotalMilliseconds} ms of continuous changes.");
        }
    }

    [Fact]
    public async Task After_dispose_changes_no_longer_raise_changed()
    {
        AccountId account = await _mail.AddAccountAsync();
        Settle();
        _notifications = 0;

        _directory.Dispose();
        await _mail.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        Settle();

        Assert.Equal(0, _notifications);
    }

    [Fact]
    public async Task Gmails_important_mailbox_is_the_only_system_mailbox_without_a_role_and_is_not_shown()
    {
        AccountId account = await _mail.AddAccountAsync(usesLabels: true);
        await _mail.CollectionAsync(account, "INBOX", CollectionRole.Inbox, CollectionKind.Label);
        await _mail.CollectionAsync(account, "[Gmail]/All Mail", CollectionRole.All);
        await _mail.CollectionAsync(account, "[Gmail]/Sent Mail", CollectionRole.Sent, CollectionKind.Label);
        await _mail.CollectionAsync(account, "[Gmail]/Spam", CollectionRole.Junk);
        await _mail.CollectionAsync(account, "[Gmail]/Trash", CollectionRole.Trash);
        await _mail.CollectionAsync(account, "[Gmail]/Important", CollectionRole.General, CollectionKind.Label);
        await _mail.CollectionAsync(account, "Receipts", CollectionRole.General, CollectionKind.Label);

        MailboxDirectory snapshot = await GetAsync();

        string[] names = [.. Assert.Single(snapshot.Accounts).Folders.Select(folder => folder.Name)];
        Assert.DoesNotContain("Important", names);
        Assert.Contains("Receipts", names);
        Assert.Contains("All Mail", names);
        Assert.Contains("Sent Mail", names);
    }

    [Fact]
    public async Task The_same_rule_applies_to_the_google_mail_container()
    {
        AccountId account = await _mail.AddAccountAsync(usesLabels: true);
        await _mail.CollectionAsync(account, "[Google Mail]/All Mail", CollectionRole.All);
        await _mail.CollectionAsync(account, "[Google Mail]/Important", CollectionRole.General, CollectionKind.Label);

        MailboxDirectory snapshot = await GetAsync();

        Assert.Equal(["All Mail"], Assert.Single(snapshot.Accounts).Folders.Select(folder => folder.Name));
    }

    [Fact]
    public async Task Several_system_mailboxes_without_a_role_are_all_kept()
    {
        AccountId account = await _mail.AddAccountAsync(usesLabels: true);
        await _mail.CollectionAsync(account, "[Gmail]/All Mail", CollectionRole.All);
        await _mail.CollectionAsync(account, "[Gmail]/Important", CollectionRole.General, CollectionKind.Label);
        await _mail.CollectionAsync(account, "[Gmail]/Unknown", CollectionRole.General, CollectionKind.Label);

        MailboxDirectory snapshot = await GetAsync();

        Assert.Equal(
            ["All Mail", "Important", "Unknown"],
            Assert.Single(snapshot.Accounts).Folders.Select(folder => folder.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task An_account_that_is_not_gmail_keeps_every_folder_without_a_role()
    {
        AccountId account = await _mail.AddAccountAsync();
        await _mail.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        await _mail.CollectionAsync(account, "Projects");
        await _mail.CollectionAsync(account, "Projects/Website");

        MailboxDirectory snapshot = await GetAsync();

        Assert.Equal(["INBOX", "Projects"], Assert.Single(snapshot.Accounts).Folders.Select(folder => folder.Name));
    }

    private static MailFolder Single(MailboxDirectory snapshot) => Assert.Single(Assert.Single(snapshot.Accounts).Folders);

    private ValueTask<MailboxDirectory> GetAsync() => _directory.GetAsync(TestContext.Current.CancellationToken);

    private void Settle() => _time.Advance(MaxDelay);

    /// <summary>寫入一封郵件（主旨與 Message-ID 都是 <paramref name="name"/>）並放入資料夾，回傳副本的 UID。</summary>
    private async Task<long> DeliverAsync(AccountId account, FolderId folder, string name, PlacementFlagSet flags)
    {
        long uid = ++_uid;
        await _mail.DeliverAsync(account, folder, TestMail.Message($"<{name}@test>", subject: name), uid, flags);
        return uid;
    }

    private void Execute(string sql, params (string Name, object Value)[] parameters)
    {
        using SqliteCommand command = _mail.Connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        command.ExecuteNonQuery();
    }

    private static void Execute(IWriteTransaction transaction, string sql, params (string Name, object Value)[] parameters)
    {
        using SqliteCommand command = transaction.Connection.CreateCommand();
        command.Transaction = transaction.Transaction;
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        command.ExecuteNonQuery();
    }
}
