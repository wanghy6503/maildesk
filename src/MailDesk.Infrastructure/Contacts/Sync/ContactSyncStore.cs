using System.Globalization;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Contacts.Storage;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Contacts.Sync;

/// <summary>帳號中同步需要的欄位。</summary>
internal sealed record ContactAccountRow(long Id, string Address, string? Provider, string Kind, bool Enabled, ContactSyncSettings Settings);

/// <summary>
/// 同步在資料庫中的讀寫：帳號的通訊錄設定、通訊錄的建立與比對、待送出的變更、伺服器版本的寫入與投影、成員關係的重建。
/// 每個方法是一個交易；寫入一本通訊錄的方法在交易中先確認通訊錄還在（帳號可能在這一輪之中被移除或關閉同步）。
/// </summary>
internal sealed class ContactSyncStore
{
    private readonly IStorageReader _reader;
    private readonly IStorageWriter _writer;
    private readonly TimeProvider _time;
    private readonly CultureInfo _culture;

    public ContactSyncStore(IStorageReader reader, IStorageWriter writer, TimeProvider time, CultureInfo culture)
    {
        _reader = reader;
        _writer = writer;
        _time = time;
        _culture = culture;
    }

    public CultureInfo Culture => _culture;

    public long Now() => _time.GetUtcNow().ToUnixTimeMilliseconds();

    public Task<T> ReadAsync<T>(Func<SqliteConnection, SqliteTransaction, T> query, CancellationToken cancellationToken) =>
        _reader.ReadAsync(query, cancellationToken);

    public Task<T> WriteAsync<T>(Func<SqliteConnection, SqliteTransaction, T> work, CancellationToken cancellationToken) =>
        _writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, t => work(t.Connection, t.Transaction), cancellationToken);

    public Task<ContactAccountRow?> AccountAsync(AccountId account, CancellationToken cancellationToken) =>
        _reader.ReadAsync((connection, transaction) => Account(connection, transaction, account.Value), cancellationToken);

    /// <summary>開啟了通訊錄同步的帳號（有伺服器的帳號）。</summary>
    public Task<List<ContactAccountRow>> SyncedAccountsAsync(CancellationToken cancellationToken) =>
        _reader.ReadAsync(
            (connection, transaction) => ContactRows.Query(
                connection,
                transaction,
                "SELECT id, address, provider, kind, enabled, contacts_settings FROM account WHERE contacts_settings IS NOT NULL ORDER BY id",
                ReadAccount)
                .Where(account => account.Settings.Enabled && account.Kind == "server")
                .ToList(),
            cancellationToken);

    public static ContactAccountRow? Account(SqliteConnection connection, SqliteTransaction transaction, long account) =>
        ContactRows.Query(
            connection,
            transaction,
            "SELECT id, address, provider, kind, enabled, contacts_settings FROM account WHERE id = @id",
            ReadAccount,
            ("@id", account)).FirstOrDefault();

    public static void SaveSettings(SqliteConnection connection, SqliteTransaction transaction, long account, ContactSyncSettings settings) =>
        ContactRows.Execute(connection, transaction, "UPDATE account SET contacts_settings = @settings WHERE id = @id", ("@settings", ContactJson.Write(settings)), ("@id", account));

    /// <summary>
    /// 依伺服器目前的通訊錄更新本機：新的建立、既有的更新名稱、說明與能力（群組的形式保留已觀察到的）、消失的刪除（連同聯絡人、群組與變更）。
    /// </summary>
    /// <returns>消失而且有被捨棄的變更的通訊錄。</returns>
    public List<RemovedAddressBook> Reconcile(SqliteConnection connection, SqliteTransaction transaction, long account, IReadOnlyList<RemoteAddressBook> remote, AddressBookSource source)
    {
        long now = Now();
        List<BookRow> local = ContactRows.Books(connection, transaction, _culture, account);
        var removed = new List<RemovedAddressBook>();
        foreach (BookRow book in local.Where(book => !remote.Any(r => r.Id == book.RemoteId)))
        {
            int discarded = (int)(ContactRows.Scalar(
                connection,
                transaction,
                $"SELECT count(*) FROM contact_change WHERE address_book_id = @book AND (attention_reason IS NULL OR attention_reason = '{ChangeStates.Conflict}')",
                ("@book", book.Id)) ?? 0);
            ContactRows.Execute(connection, transaction, "DELETE FROM address_book WHERE id = @id", ("@id", book.Id));
            if (discarded > 0)
            {
                removed.Add(new RemovedAddressBook(book.Name, discarded, DateTimeOffset.FromUnixTimeMilliseconds(now)));
            }
        }

        foreach (RemoteAddressBook book in remote.DistinctBy(book => book.Id))
        {
            if (local.FirstOrDefault(row => row.RemoteId == book.Id) is { } existing)
            {
                AddressBookCapabilities capabilities = ObservedGroupForm(connection, transaction, existing.Id) is { } form ? book.Capabilities with { Groups = form } : book.Capabilities;
                ContactRows.Execute(
                    connection,
                    transaction,
                    "UPDATE address_book SET name = @name, description = @description, read_only = @readOnly, capabilities = @capabilities WHERE id = @id",
                    ("@name", book.Name),
                    ("@description", book.Description),
                    ("@readOnly", book.Capabilities.CanWrite ? 0 : 1),
                    ("@capabilities", ContactJson.Write(capabilities)),
                    ("@id", existing.Id));
            }
            else
            {
                ContactRows.Execute(
                    connection,
                    transaction,
                    """
                    INSERT INTO address_book (account_id, source, remote_id, name, description, read_only, capabilities, created_at)
                    VALUES (@account, @source, @remote, @name, @description, @readOnly, @capabilities, @now)
                    """,
                    ("@account", account),
                    ("@source", BookSources.Name(source)),
                    ("@remote", book.Id),
                    ("@name", book.Name),
                    ("@description", book.Description),
                    ("@readOnly", book.Capabilities.CanWrite ? 0 : 1),
                    ("@capabilities", ContactJson.Write(book.Capabilities)),
                    ("@now", now));
            }
        }

        return removed;
    }

    /// <summary>通訊錄中第一個有原文的群組使用的形式；沒有時為 <see langword="null"/>（依版本決定）。</summary>
    private static ContactGroupForm? ObservedGroupForm(SqliteConnection connection, SqliteTransaction transaction, long book) =>
        ContactRows.Query(
            connection,
            transaction,
            "SELECT raw FROM contact_group WHERE address_book_id = @book AND raw IS NOT NULL ORDER BY id LIMIT 1",
            reader => reader.GetString(0),
            ("@book", book)).FirstOrDefault() is { } raw
            ? raw.Contains("X-ADDRESSBOOKSERVER-KIND", StringComparison.OrdinalIgnoreCase) ? ContactGroupForm.AddressBookServer : ContactGroupForm.VCardKind
            : null;

    /// <summary>上一次執行中斷時留下的送出中變更回到等待（送出是冪等的：新增以同一個穩定識別重送，其他帶版本的條件）。</summary>
    public Task ResetSendingAsync(long account, CancellationToken cancellationToken) =>
        WriteAsync(
            (connection, transaction) => ContactRows.Execute(
                connection,
                transaction,
                $"UPDATE contact_change SET state = '{ChangeStates.Pending}' WHERE state = '{ChangeStates.Sending}' AND address_book_id IN (SELECT id FROM address_book WHERE account_id = @account)",
                ("@account", account)),
            cancellationToken);

    /// <summary>已知的項目與版本（不含還沒送出的新項目）；版本不明的以空字串表示，伺服器有版本時一定會被列為改變。</summary>
    public static Dictionary<string, string> KnownVersions(SqliteConnection connection, SqliteTransaction transaction, long book)
    {
        var known = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string id, string? etag) in ContactRows.Query(
            connection,
            transaction,
            """
            SELECT remote_id, etag FROM contact WHERE address_book_id = @book AND remote_id IS NOT NULL
            UNION ALL
            SELECT remote_id, etag FROM contact_group WHERE address_book_id = @book AND remote_id IS NOT NULL
            """,
            reader => (reader.GetString(0), reader.StringOrNull(1)),
            ("@book", book)))
        {
            known[id] = etag ?? string.Empty;
        }

        return known;
    }

    /// <summary>
    /// 寫入伺服器的一個版本（新增或改變的項目）：聯絡人的顯示是原文的欄位加上還有效的修改的投影，群組的名稱加上還沒送出的改名；
    /// 等待刪除的標示保留。項目從聯絡人變成群組（或反過來）時刪除舊的列。
    /// </summary>
    public void WriteServerVersion(SqliteConnection connection, SqliteTransaction transaction, long book, RemoteItem item, ParsedRemoteItem parsed)
    {
        long now = Now();
        ContactRow? contact = ContactRows.Query(connection, transaction, "SELECT id FROM contact WHERE address_book_id = @book AND remote_id = @remote", reader => reader.GetInt64(0), ("@book", book), ("@remote", item.Id))
            .Select(id => ContactRows.Contact(connection, transaction, id)).FirstOrDefault();
        GroupRow? group = ContactRows.Query(connection, transaction, "SELECT id FROM contact_group WHERE address_book_id = @book AND remote_id = @remote", reader => reader.GetInt64(0), ("@book", book), ("@remote", item.Id))
            .Select(id => ContactRows.Group(connection, transaction, id)).FirstOrDefault();
        if (parsed.IsGroup)
        {
            if (contact is not null)
            {
                RemoveContact(connection, transaction, contact);
            }

            string name = group is null ? parsed.Card.DisplayName : ProjectName(connection, transaction, group.Id, parsed.Card.DisplayName);
            if (group is null)
            {
                ContactRows.Execute(
                    connection,
                    transaction,
                    """
                    INSERT INTO contact_group (address_book_id, remote_id, etag, raw, raw_format, uid, name, created_at, modified_at)
                    VALUES (@book, @remote, @etag, @raw, @format, @uid, @name, @now, @now)
                    """,
                    ("@book", book),
                    ("@remote", item.Id),
                    ("@etag", item.Version),
                    ("@raw", item.Content),
                    ("@format", item.Content is null ? null : RawFormats.Name(parsed.Format)),
                    ("@uid", parsed.Uid),
                    ("@name", name),
                    ("@now", now));
            }
            else
            {
                ContactRows.Execute(
                    connection,
                    transaction,
                    "UPDATE contact_group SET etag = @etag, raw = @raw, raw_format = @format, uid = @uid, name = @name, modified_at = @now WHERE id = @id",
                    ("@etag", item.Version),
                    ("@raw", item.Content),
                    ("@format", item.Content is null ? null : RawFormats.Name(parsed.Format)),
                    ("@uid", parsed.Uid),
                    ("@name", name),
                    ("@now", now),
                    ("@id", group.Id));
            }

            return;
        }

        if (group is not null)
        {
            RemoveGroup(connection, transaction, group);
        }

        // 自己先前送出的新增已在伺服器上、但回應遺失而沒有記下：以 UID 認回還沒送出的那一位，不建立重複
        if (contact is null && parsed.Uid is { } uid
            && ContactRows.Query(
                connection,
                transaction,
                $"""
                SELECT c.id FROM contact c JOIN contact_change ch ON ch.contact_id = c.id AND ch.kind = '{ChangeStates.Create}'
                WHERE c.address_book_id = @book AND c.remote_id IS NULL AND c.uid = @uid COLLATE NOCASE
                """,
                reader => reader.GetInt64(0),
                ("@book", book),
                ("@uid", uid)).FirstOrDefault() is long adopted and > 0)
        {
            ContactRows.Execute(connection, transaction, $"DELETE FROM contact_change WHERE contact_id = @id AND kind = '{ChangeStates.Create}'", ("@id", adopted));
            contact = ContactRows.Contact(connection, transaction, adopted)!;

            // 送出之後本機又改過的欄位（併入了還沒送出的新增）改記成一筆修改
            if (parsed.Readable)
            {
                ContactChangeQueue.ContactUpdated(connection, transaction, contact with { Card = parsed.Card, ETag = item.Version }, contact.Card, contact.Card.ResolveDisplayName(_culture), now);
            }
        }

        ContactCard card = contact is null || !parsed.Readable ? parsed.Card : Project(connection, transaction, contact.Id, parsed.Card);
        ContactRawFormat? format = item.Content is null ? null : parsed.Format;
        if (contact is null)
        {
            ContactRows.InsertContact(connection, transaction, book, card, _culture, now, parsed.Uid, item.Id, item.Version, item.Content, format, unreadable: !parsed.Readable);
        }
        else
        {
            ContactRows.SetServerVersion(connection, transaction, contact.Id, item.Id, item.Version, item.Content, format, !parsed.Readable, parsed.Uid, card, _culture, now);
        }
    }

    /// <summary>
    /// 伺服器上已消失的項目：在本機刪除。還有效的修改（等待中或版本衝突）放棄並列入需要處理（對象已在伺服器刪除），
    /// 刪除的意圖視為完成。
    /// </summary>
    public static void RemoveServerItem(SqliteConnection connection, SqliteTransaction transaction, long book, string id)
    {
        if (ContactRows.Query(connection, transaction, "SELECT id FROM contact WHERE address_book_id = @book AND remote_id = @remote", reader => reader.GetInt64(0), ("@book", book), ("@remote", id))
            .Select(contact => ContactRows.Contact(connection, transaction, contact)).FirstOrDefault() is { } contact)
        {
            RemoveContact(connection, transaction, contact);
        }

        if (ContactRows.Query(connection, transaction, "SELECT id FROM contact_group WHERE address_book_id = @book AND remote_id = @remote", reader => reader.GetInt64(0), ("@book", book), ("@remote", id))
            .Select(group => ContactRows.Group(connection, transaction, group)).FirstOrDefault() is { } group)
        {
            RemoveGroup(connection, transaction, group);
        }
    }

    private static void RemoveContact(SqliteConnection connection, SqliteTransaction transaction, ContactRow contact)
    {
        foreach (ChangeRow change in ContactRows.ChangesOf(connection, transaction, contact.Id, null).Where(change => change.Kind == ChangeStates.Update))
        {
            ContactChangeQueue.Abandon(connection, transaction, change, ChangeStates.NotFound, "404", ChangePayload.Read(change.Payload).AfterCard ?? contact.Card);
        }

        ContactRows.Execute(connection, transaction, "DELETE FROM contact WHERE id = @id", ("@id", contact.Id));
    }

    private static void RemoveGroup(SqliteConnection connection, SqliteTransaction transaction, GroupRow group)
    {
        foreach (ChangeRow change in ContactRows.ChangesOf(connection, transaction, null, group.Id).Where(change => change.Kind is ChangeStates.GroupRename or ChangeStates.GroupMembers))
        {
            ContactChangeQueue.Abandon(connection, transaction, change, ChangeStates.NotFound, "404", null);
        }

        ContactRows.Execute(connection, transaction, "DELETE FROM contact_group WHERE id = @id", ("@id", group.Id));
    }

    /// <summary>原文的欄位加上聯絡人還有效的修改（依建立的順序）。</summary>
    public static ContactCard Project(SqliteConnection connection, SqliteTransaction transaction, long contact, ContactCard confirmed) =>
        ContactRows.ChangesOf(connection, transaction, contact, null)
            .Where(change => change.Kind == ChangeStates.Update)
            .Select(change => ChangePayload.Read(change.Payload))
            .Aggregate(confirmed.Normalize(), (card, payload) => payload.AfterCard is { } after ? card.With(after, payload.ChangedFields) : card);

    /// <summary>原文的名稱加上群組還有效的改名（最後一筆）。</summary>
    public static string ProjectName(SqliteConnection connection, SqliteTransaction transaction, long group, string confirmed) =>
        ContactRows.ChangesOf(connection, transaction, null, group)
            .Where(change => change.Kind == ChangeStates.GroupRename)
            .Select(change => ChangePayload.Read(change.Payload).Name)
            .LastOrDefault(name => name is not null) ?? confirmed;

    /// <summary>
    /// 一輪拉取的最後：依群組的原文重建顯示的成員關係（原文的成員以 <c>UID</c> 對應同一本通訊錄的聯絡人，找不到的不顯示），
    /// 再加上還有效的成員增減；保存群組的形式、同步權杖、<c>getctag</c> 與完成的時間。原文以 <paramref name="parse"/>（供應者）解析。
    /// </summary>
    public void FinishPull(SqliteConnection connection, SqliteTransaction transaction, BookRow book, RemoteChanges changes, Func<string, string?, ParsedRemoteItem> parse)
    {
        Dictionary<string, long> byUid = ContactRows.Query(
            connection,
            transaction,
            "SELECT id, uid FROM contact WHERE address_book_id = @book AND uid IS NOT NULL ORDER BY id",
            reader => (reader.GetInt64(0), reader.GetString(1)),
            ("@book", book.Id))
            .GroupBy(pair => pair.Item2, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Item1, StringComparer.OrdinalIgnoreCase);
        ContactGroupForm? form = null;
        foreach (GroupRow group in ContactRows.Groups(connection, transaction, book.Id, includePendingDelete: true).Where(group => group.Raw is not null))
        {
            ParsedRemoteItem parsed = parse(group.RemoteId ?? string.Empty, group.Raw);
            form ??= parsed.GroupForm;
            var members = new HashSet<long>(parsed.MemberUids.Select(uid => byUid.TryGetValue(uid, out long id) ? id : 0).Where(id => id != 0));
            foreach (ChangeRow change in ContactRows.ChangesOf(connection, transaction, null, group.Id).Where(change => change.Kind == ChangeStates.GroupMembers))
            {
                ChangePayload payload = ChangePayload.Read(change.Payload);
                members.UnionWith(payload.Add ?? []);
                members.ExceptWith(payload.Remove ?? []);
            }

            SetMembers(connection, transaction, group.Id, book.Id, members);
        }

        AddressBookCapabilities capabilities = book.Capabilities with
        {
            Groups = form ?? book.Capabilities.Groups,
            IncrementalSync = changes.IncrementalSync,
        };
        ContactRows.Execute(
            connection,
            transaction,
            "UPDATE address_book SET sync_token = @token, ctag = @ctag, last_synced_at = @now, capabilities = @capabilities WHERE id = @id",
            ("@token", changes.SyncToken),
            ("@ctag", changes.CTag),
            ("@now", Now()),
            ("@capabilities", ContactJson.Write(capabilities)),
            ("@id", book.Id));
    }

    /// <summary>群組顯示的成員：原文的成員加上還有效的增減。</summary>
    public static void RebuildMembers(SqliteConnection connection, SqliteTransaction transaction, GroupRow group, ParsedRemoteItem parsed)
    {
        Dictionary<string, long> byUid = ContactRows.Query(
            connection,
            transaction,
            "SELECT id, uid FROM contact WHERE address_book_id = @book AND uid IS NOT NULL ORDER BY id",
            reader => (reader.GetInt64(0), reader.GetString(1)),
            ("@book", group.Book))
            .GroupBy(pair => pair.Item2, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(pairs => pairs.Key, pairs => pairs.First().Item1, StringComparer.OrdinalIgnoreCase);
        var members = new HashSet<long>(parsed.MemberUids.Select(uid => byUid.TryGetValue(uid, out long id) ? id : 0).Where(id => id != 0));
        foreach (ChangeRow change in ContactRows.ChangesOf(connection, transaction, null, group.Id).Where(change => change.Kind == ChangeStates.GroupMembers))
        {
            ChangePayload payload = ChangePayload.Read(change.Payload);
            members.UnionWith(payload.Add ?? []);
            members.ExceptWith(payload.Remove ?? []);
        }

        ContactSyncStore.SetMembers(connection, transaction, group.Id, group.Book, members);
    }

    /// <summary>以 <paramref name="members"/> 取代群組顯示的成員（只取同一本通訊錄中存在的聯絡人）。</summary>
    public static void SetMembers(SqliteConnection connection, SqliteTransaction transaction, long group, long book, IEnumerable<long> members)
    {
        ContactRows.Execute(connection, transaction, "DELETE FROM contact_group_member WHERE group_id = @group", ("@group", group));
        ContactRows.Execute(
            connection,
            transaction,
            """
            INSERT INTO contact_group_member (group_id, contact_id)
            SELECT @group, c.id FROM contact c WHERE c.address_book_id = @book AND c.id IN (SELECT value FROM json_each(@members))
            """,
            ("@group", group),
            ("@book", book),
            ("@members", MailSql.JsonArray(members)));
    }

    public static bool BookExists(SqliteConnection connection, SqliteTransaction transaction, long book) =>
        ContactRows.Scalar(connection, transaction, "SELECT count(*) FROM address_book WHERE id = @id", ("@id", book)) > 0;

    private static ContactAccountRow ReadAccount(SqliteDataReader reader) => new(
        reader.GetInt64(0),
        reader.GetString(1),
        reader.StringOrNull(2),
        reader.GetString(3),
        reader.Boolean(4),
        ContactJson.ReadSettings(reader.StringOrNull(5)));
}
