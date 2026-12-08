using System.Globalization;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Contacts.Sync;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Contacts.Storage;

/// <summary>原文的格式在資料庫中的名稱。</summary>
internal static class RawFormats
{
    public const string VCard21 = "vcard21";
    public const string VCard30 = "vcard30";
    public const string VCard40 = "vcard40";
    public const string Google = "google";
    public const string Microsoft = "microsoft";

    public static string Name(ContactRawFormat format) => format switch
    {
        ContactRawFormat.VCard21 => VCard21,
        ContactRawFormat.VCard30 => VCard30,
        ContactRawFormat.VCard40 => VCard40,
        ContactRawFormat.GooglePerson => Google,
        ContactRawFormat.MicrosoftContact => Microsoft,
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
    };

    public static ContactRawFormat? Parse(string? name) => name switch
    {
        VCard21 => ContactRawFormat.VCard21,
        VCard30 => ContactRawFormat.VCard30,
        VCard40 => ContactRawFormat.VCard40,
        Google => ContactRawFormat.GooglePerson,
        Microsoft => ContactRawFormat.MicrosoftContact,
        _ => null,
    };
}

/// <summary>通訊錄的來源在資料庫中的名稱。</summary>
internal static class BookSources
{
    public const string Local = "local";

    public static string Name(AddressBookSource source) => source switch
    {
        AddressBookSource.ThisComputer => Local,
        AddressBookSource.CardDav => "carddav",
        AddressBookSource.Google => "google",
        AddressBookSource.Microsoft => "microsoft",
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, null),
    };

    public static AddressBookSource Parse(string name) => name switch
    {
        Local => AddressBookSource.ThisComputer,
        "carddav" => AddressBookSource.CardDav,
        "google" => AddressBookSource.Google,
        "microsoft" => AddressBookSource.Microsoft,
        _ => throw new InvalidOperationException("Unknown address book source."),
    };
}

/// <summary>一本通訊錄的列，加上帳號是否啟用與帳號的排列（「這台電腦」視為啟用、排在最前面）。</summary>
internal sealed record BookRow(
    long Id,
    long? Account,
    AddressBookSource Source,
    string? RemoteId,
    string Name,
    string Description,
    bool ServerReadOnly,
    AddressBookCapabilities Capabilities,
    string? SyncToken,
    string? CTag,
    long? LastSyncedAt,
    long CreatedAt,
    bool AccountEnabled,
    long AccountOrder)
{
    public bool IsLocal => Source == AddressBookSource.ThisComputer;

    public AddressBookReadOnlyReason ReadOnly =>
        !AccountEnabled ? AddressBookReadOnlyReason.AccountDisabled
        : ServerReadOnly || !Capabilities.CanWrite ? AddressBookReadOnlyReason.ServerReadOnly
        : AddressBookReadOnlyReason.None;

    public AddressBook ToAddressBook() => new(
        new AddressBookId(Id),
        Account is { } account ? new AccountId(account) : null,
        Source,
        Name,
        Description,
        Capabilities,
        LastSyncedAt is { } synced ? DateTimeOffset.FromUnixTimeMilliseconds(synced) : null)
    {
        ReadOnly = ReadOnly,
    };
}

/// <summary>一位聯絡人的列。</summary>
internal sealed record ContactRow(
    long Id,
    long Book,
    string? RemoteId,
    string? ETag,
    string? Raw,
    ContactRawFormat? RawFormat,
    bool Unreadable,
    string? Uid,
    ContactCard Card,
    bool PendingDelete,
    long CreatedAt,
    long ModifiedAt)
{
    /// <summary>無法解讀或 vCard 2.1：只能刪除。</summary>
    public ContactReadOnlyReason OwnReadOnly =>
        Unreadable ? ContactReadOnlyReason.Unreadable
        : RawFormat == ContactRawFormat.VCard21 ? ContactReadOnlyReason.UnsupportedVersion
        : ContactReadOnlyReason.None;
}

/// <summary>一個群組的列。</summary>
internal sealed record GroupRow(
    long Id,
    long Book,
    string? RemoteId,
    string? ETag,
    string? Raw,
    ContactRawFormat? RawFormat,
    string? Uid,
    string Name,
    bool PendingDelete,
    long CreatedAt,
    long ModifiedAt);

/// <summary>一筆待送出變更的列。</summary>
internal sealed record ChangeRow(
    long Id,
    long Book,
    long? Contact,
    long? Group,
    string Kind,
    string Payload,
    string? BaseETag,
    string Title,
    string State,
    string? AttentionReason,
    int Attempts,
    string? LastError,
    long CreatedAt)
{
    /// <summary>還有效的意圖：等待、送出中，或連續版本衝突而需要處理（使用者可以再試）。投影到顯示的欄位。</summary>
    public bool IsLive => AttentionReason is null or ChangeStates.Conflict;
}

/// <summary>變更的種類、狀態與需要處理的原因在資料庫中的名稱。</summary>
internal static class ChangeStates
{
    public const string Create = "create";
    public const string Update = "update";
    public const string Delete = "delete";
    public const string GroupCreate = "group_create";
    public const string GroupRename = "group_rename";
    public const string GroupDelete = "group_delete";
    public const string GroupMembers = "group_members";

    public const string Pending = "pending";
    public const string Sending = "sending";
    public const string Attention = "attention";

    public const string Conflict = "conflict";
    public const string NotFound = "not_found";
    public const string Rejected = "rejected";
}

/// <summary>聯絡人、群組與待送出變更的 SQL。在呼叫端的交易中執行（讀取交易或寫入交易都可以）。</summary>
internal static class ContactRows
{
    private const string BookColumns =
        """
        b.id, b.account_id, b.source, b.remote_id, b.name, b.description, b.read_only, b.capabilities, b.sync_token, b.ctag,
        b.last_synced_at, b.created_at, coalesce(a.enabled, 1), coalesce(a.sort_order, -1)
        """;

    private const string ContactColumns =
        "id, address_book_id, remote_id, etag, raw, raw_format, parse_state, uid, fields, pending_delete, created_at, modified_at";

    private const string GroupColumns =
        "id, address_book_id, remote_id, etag, raw, raw_format, uid, name, pending_delete, created_at, modified_at";

    private const string ChangeColumns =
        "id, address_book_id, contact_id, group_id, kind, payload, base_etag, title, state, attention_reason, attempts, last_error, created_at";

    /// <summary>通訊錄：「這台電腦」第一，其餘依帳號的排列、同一個帳號內依名稱（<paramref name="culture"/>、不分大小寫）。</summary>
    public static List<BookRow> Books(SqliteConnection connection, SqliteTransaction transaction, CultureInfo culture, long? account = null)
    {
        List<BookRow> rows = Query(
            connection,
            transaction,
            account is null
                ? $"SELECT {BookColumns} FROM address_book b LEFT JOIN account a ON a.id = b.account_id"
                : $"SELECT {BookColumns} FROM address_book b LEFT JOIN account a ON a.id = b.account_id WHERE b.account_id = @account",
            ReadBook,
            ("@account", account));
        StringComparer names = StringComparer.Create(culture, ignoreCase: true);
        return [.. rows
            .OrderBy(row => row.IsLocal ? 0 : 1)
            .ThenBy(row => row.AccountOrder)
            .ThenBy(row => row.Account ?? 0)
            .ThenBy(row => row.Name, names)
            .ThenBy(row => row.Id)];
    }

    public static BookRow? Book(SqliteConnection connection, SqliteTransaction transaction, long id) =>
        Query(connection, transaction, $"SELECT {BookColumns} FROM address_book b LEFT JOIN account a ON a.id = b.account_id WHERE b.id = @id", ReadBook, ("@id", id))
            .FirstOrDefault();

    /// <summary>通訊錄的聯絡人（<paramref name="book"/> 為 <see langword="null"/> 時所有通訊錄的），依識別碼。</summary>
    public static List<ContactRow> Contacts(SqliteConnection connection, SqliteTransaction transaction, long? book, bool includePendingDelete = false)
    {
        string where = (book, includePendingDelete) switch
        {
            (null, true) => string.Empty,
            (null, false) => " WHERE pending_delete = 0",
            (_, true) => " WHERE address_book_id = @book",
            (_, false) => " WHERE address_book_id = @book AND pending_delete = 0",
        };
        return Query(connection, transaction, $"SELECT {ContactColumns} FROM contact{where} ORDER BY id", ReadContact, ("@book", book));
    }

    public static ContactRow? Contact(SqliteConnection connection, SqliteTransaction transaction, long id) =>
        Query(connection, transaction, $"SELECT {ContactColumns} FROM contact WHERE id = @id", ReadContact, ("@id", id)).FirstOrDefault();

    public static List<GroupRow> Groups(SqliteConnection connection, SqliteTransaction transaction, long? book, bool includePendingDelete = false)
    {
        string where = (book, includePendingDelete) switch
        {
            (null, true) => string.Empty,
            (null, false) => " WHERE pending_delete = 0",
            (_, true) => " WHERE address_book_id = @book",
            (_, false) => " WHERE address_book_id = @book AND pending_delete = 0",
        };
        return Query(connection, transaction, $"SELECT {GroupColumns} FROM contact_group{where} ORDER BY id", ReadGroup, ("@book", book));
    }

    public static GroupRow? Group(SqliteConnection connection, SqliteTransaction transaction, long id) =>
        Query(connection, transaction, $"SELECT {GroupColumns} FROM contact_group WHERE id = @id", ReadGroup, ("@id", id)).FirstOrDefault();

    /// <summary>顯示的成員關係（群組, 聯絡人）；<paramref name="book"/> 指定時只有那一本的。</summary>
    public static List<(long Group, long Contact)> Members(SqliteConnection connection, SqliteTransaction transaction, long? book) =>
        Query(
            connection,
            transaction,
            book is null
                ? "SELECT group_id, contact_id FROM contact_group_member"
                : "SELECT m.group_id, m.contact_id FROM contact_group_member m JOIN contact_group g ON g.id = m.group_id WHERE g.address_book_id = @book",
            reader => (reader.GetInt64(0), reader.GetInt64(1)),
            ("@book", book));

    /// <summary>有還有效的變更（投影到顯示的變更）的聯絡人與群組。</summary>
    public static (HashSet<long> Contacts, HashSet<long> Groups) WithLiveChanges(SqliteConnection connection, SqliteTransaction transaction)
    {
        var contacts = new HashSet<long>();
        var groups = new HashSet<long>();
        foreach ((long? contact, long? group) in Query(
            connection,
            transaction,
            $"SELECT contact_id, group_id FROM contact_change WHERE attention_reason IS NULL OR attention_reason = '{ChangeStates.Conflict}'",
            reader => (reader.Int64OrNull(0), reader.Int64OrNull(1))))
        {
            if (contact is { } c)
            {
                contacts.Add(c);
            }

            if (group is { } g)
            {
                groups.Add(g);
            }
        }

        return (contacts, groups);
    }

    /// <summary>一位聯絡人或一個群組的變更，依建立的順序；<paramref name="liveOnly"/> 時只有還有效的。</summary>
    public static List<ChangeRow> ChangesOf(SqliteConnection connection, SqliteTransaction transaction, long? contact, long? group, bool liveOnly = true) =>
        Query(
            connection,
            transaction,
            contact is not null
                ? $"SELECT {ChangeColumns} FROM contact_change WHERE contact_id = @contact ORDER BY id"
                : $"SELECT {ChangeColumns} FROM contact_change WHERE group_id = @group ORDER BY id",
            ReadChange,
            ("@contact", contact),
            ("@group", group))
        .Where(change => !liveOnly || change.IsLive)
        .ToList();

    /// <summary>一本通訊錄的變更，依建立的順序。</summary>
    public static List<ChangeRow> ChangesOfBook(SqliteConnection connection, SqliteTransaction transaction, long book) =>
        Query(connection, transaction, $"SELECT {ChangeColumns} FROM contact_change WHERE address_book_id = @book ORDER BY id", ReadChange, ("@book", book));

    public static ChangeRow? Change(SqliteConnection connection, SqliteTransaction transaction, long id) =>
        Query(connection, transaction, $"SELECT {ChangeColumns} FROM contact_change WHERE id = @id", ReadChange, ("@id", id)).FirstOrDefault();

    /// <summary>需要處理的變更與它們的帳號，依識別碼由新到舊。</summary>
    public static List<(ChangeRow Change, long Account)> Attention(SqliteConnection connection, SqliteTransaction transaction) =>
        Query(
            connection,
            transaction,
            $"""
            SELECT c.id, c.address_book_id, c.contact_id, c.group_id, c.kind, c.payload, c.base_etag, c.title, c.state,
                c.attention_reason, c.attempts, c.last_error, c.created_at, b.account_id
            FROM contact_change c JOIN address_book b ON b.id = c.address_book_id
            WHERE c.state = '{ChangeStates.Attention}' ORDER BY c.id DESC
            """,
            reader => (ReadChange(reader), reader.GetInt64(13)));

    /// <summary>新增一位聯絡人並傳回識別碼。</summary>
    public static long InsertContact(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long book,
        ContactCard card,
        CultureInfo culture,
        long now,
        string? uid = null,
        string? remoteId = null,
        string? etag = null,
        string? raw = null,
        ContactRawFormat? format = null,
        bool unreadable = false) =>
        Scalar(
            connection,
            transaction,
            """
            INSERT INTO contact (address_book_id, remote_id, etag, raw, raw_format, parse_state, uid, fields, display_name, emails, created_at, modified_at)
            VALUES (@book, @remote, @etag, @raw, @format, @state, @uid, @fields, @name, @emails, @now, @now)
            RETURNING id
            """,
            ("@book", book),
            ("@remote", remoteId),
            ("@etag", etag),
            ("@raw", raw),
            ("@format", format is { } f ? RawFormats.Name(f) : null),
            ("@state", unreadable ? "unreadable" : "parsed"),
            ("@uid", uid),
            ("@fields", ContactJson.Write(card)),
            ("@name", NameOf(card, culture)),
            ("@emails", EmailsJson(card)),
            ("@now", now)) ?? throw new InvalidOperationException("The contact was not inserted.");

    /// <summary>以新的顯示欄位取代聯絡人的欄位。</summary>
    public static void SetCard(SqliteConnection connection, SqliteTransaction transaction, long id, ContactCard card, CultureInfo culture, long now) =>
        Execute(
            connection,
            transaction,
            "UPDATE contact SET fields = @fields, display_name = @name, emails = @emails, modified_at = @now WHERE id = @id",
            ("@fields", ContactJson.Write(card)),
            ("@name", NameOf(card, culture)),
            ("@emails", EmailsJson(card)),
            ("@now", now),
            ("@id", id));

    /// <summary>以伺服器的新版本取代聯絡人的原文、ETag 與顯示的欄位。</summary>
    public static void SetServerVersion(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long id,
        string remoteId,
        string? etag,
        string? raw,
        ContactRawFormat? format,
        bool unreadable,
        string? uid,
        ContactCard card,
        CultureInfo culture,
        long now) =>
        Execute(
            connection,
            transaction,
            """
            UPDATE contact SET remote_id = @remote, etag = @etag, raw = @raw, raw_format = @format, parse_state = @state, uid = @uid,
                fields = @fields, display_name = @name, emails = @emails, modified_at = @now
            WHERE id = @id
            """,
            ("@remote", remoteId),
            ("@etag", etag),
            ("@raw", raw),
            ("@format", format is { } f ? RawFormats.Name(f) : null),
            ("@state", unreadable ? "unreadable" : "parsed"),
            ("@uid", uid),
            ("@fields", ContactJson.Write(card)),
            ("@name", NameOf(card, culture)),
            ("@emails", EmailsJson(card)),
            ("@now", now),
            ("@id", id));

    /// <summary>
    /// 清單與自動完成的名稱：顯示名稱；空的時以結構化姓名依介面語言組成；都沒有時是空字串（不以暱稱、公司或位址代替，
    /// 自動完成在沒有名稱時顯示位址本身）。
    /// </summary>
    public static string NameOf(ContactCard card, CultureInfo culture)
    {
        string name = card.DisplayName.Trim();
        return name.Length > 0 ? name : new ContactCard { Name = card.Name }.ResolveDisplayName(culture);
    }

    /// <summary>位址的比對形式（<see cref="ContactAddresses.Normalize"/>）的 JSON 陣列，依欄位的順序。</summary>
    public static string EmailsJson(ContactCard card) =>
        MailSql.JsonArray(card.Emails.Select(email => ContactAddresses.Normalize(email.Address)).Where(address => address.Length > 0));

    /// <summary>電話的比對形式：只留數字與開頭的 <c>+</c>，所以 <c>02-1234 5678</c> 與 <c>0212345678</c> 是同一支電話。</summary>
    public static string PhoneKey(string phone)
    {
        string digits = new([.. phone.Where(c => char.IsAsciiDigit(c) || c == '+')]);
        return digits.Length > 0 ? digits : phone;
    }

    public static List<T> Query<T>(SqliteConnection connection, SqliteTransaction transaction, string sql, Func<SqliteDataReader, T> map, params (string Name, object? Value)[] parameters)
    {
        using SqliteCommand command = Command(connection, transaction, sql, parameters);
        using SqliteDataReader reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
        {
            rows.Add(map(reader));
        }

        return rows;
    }

    public static int Execute(SqliteConnection connection, SqliteTransaction transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        using SqliteCommand command = Command(connection, transaction, sql, parameters);
        return command.ExecuteNonQuery();
    }

    public static long? Scalar(SqliteConnection connection, SqliteTransaction transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        using SqliteCommand command = Command(connection, transaction, sql, parameters);
        return command.ExecuteScalar() is long value ? value : null;
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction transaction, string sql, (string Name, object? Value)[] parameters)
    {
        SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // 只有這個資料夾中的常數 SQL，值一律以參數傳遞
        command.CommandText = sql;
#pragma warning restore CA2100
        foreach ((string name, object? value) in parameters)
        {
            if (sql.Contains(name, StringComparison.Ordinal))
            {
                command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            }
        }

        return command;
    }

    private static BookRow ReadBook(SqliteDataReader reader) => new(
        reader.GetInt64(0),
        reader.Int64OrNull(1),
        BookSources.Parse(reader.GetString(2)),
        reader.StringOrNull(3),
        reader.GetString(4),
        reader.GetString(5),
        reader.Boolean(6),
        reader.GetString(2) == BookSources.Local ? AddressBookCapabilities.ThisComputer : ContactJson.ReadCapabilities(reader.GetString(7)),
        reader.StringOrNull(8),
        reader.StringOrNull(9),
        reader.Int64OrNull(10),
        reader.GetInt64(11),
        reader.Boolean(12),
        reader.GetInt64(13));

    private static ContactRow ReadContact(SqliteDataReader reader) => new(
        reader.GetInt64(0),
        reader.GetInt64(1),
        reader.StringOrNull(2),
        reader.StringOrNull(3),
        reader.StringOrNull(4),
        RawFormats.Parse(reader.StringOrNull(5)),
        reader.GetString(6) == "unreadable",
        reader.StringOrNull(7),
        ContactJson.ReadCard(reader.GetString(8)),
        reader.Boolean(9),
        reader.GetInt64(10),
        reader.GetInt64(11));

    private static GroupRow ReadGroup(SqliteDataReader reader) => new(
        reader.GetInt64(0),
        reader.GetInt64(1),
        reader.StringOrNull(2),
        reader.StringOrNull(3),
        reader.StringOrNull(4),
        RawFormats.Parse(reader.StringOrNull(5)),
        reader.StringOrNull(6),
        reader.GetString(7),
        reader.Boolean(8),
        reader.GetInt64(9),
        reader.GetInt64(10));

    private static ChangeRow ReadChange(SqliteDataReader reader) => new(
        reader.GetInt64(0),
        reader.GetInt64(1),
        reader.Int64OrNull(2),
        reader.Int64OrNull(3),
        reader.GetString(4),
        reader.GetString(5),
        reader.StringOrNull(6),
        reader.GetString(7),
        reader.GetString(8),
        reader.StringOrNull(9),
        checked((int)reader.GetInt64(10)),
        reader.StringOrNull(11),
        reader.GetInt64(12));
}
