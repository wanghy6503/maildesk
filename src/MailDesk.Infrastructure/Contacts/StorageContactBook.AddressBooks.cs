using System.Text;
using MailDesk.Core.Compose;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Contacts.Storage;
using MailDesk.Infrastructure.Contacts.Sync;
using MailDesk.Infrastructure.Contacts.VCard;
using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Contacts;

public sealed partial class StorageContactBook
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public Task<IReadOnlyList<AddressBook>> ListAddressBooksAsync(CancellationToken cancellationToken = default) =>
        _reader.ReadAsync<IReadOnlyList<AddressBook>>(
            (connection, transaction) => [.. ContactRows.Books(connection, transaction, _culture).Select(book => book.ToAddressBook())],
            cancellationToken);

    public async Task<IReadOnlyList<ContactEntry>> ListContactsAsync(ContactQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ListSnapshot snapshot = await _reader.ReadAsync(
            (connection, transaction) => ListSnapshot.Read(connection, transaction, _culture, query.AddressBook?.Value),
            cancellationToken).ConfigureAwait(false);
        StringComparer titles = StringComparer.Create(_culture, ignoreCase: true);
        return [.. snapshot.Contacts
            .Where(row => query.Group is not { } group || snapshot.GroupsOf(row.Id).Contains(group.Value))
            .Select(row => (Row: row, Title: row.Card.ResolveDisplayName(_culture)))
            .Where(item => ContactValidation.MatchesCard(item.Row.Card, item.Title, query.Search))
            .OrderBy(item => item.Title, titles)
            .ThenBy(item => item.Row.Card.Emails.Count > 0 ? item.Row.Card.Emails[0].Address : string.Empty, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Row.Id)
            .Select(item => snapshot.Entry(item.Row))];
    }

    public Task<ContactEntry?> GetContactAsync(ContactId contact, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync((connection, transaction) => ReadEntry(connection, transaction, contact.Value), cancellationToken);

    public Task<ContactActivity> GetActivityAsync(IReadOnlyList<string> addresses, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        List<string> normalized = [.. addresses.Select(ContactAddresses.Normalize).Where(address => address.Length > 0).Distinct(StringComparer.Ordinal)];
        return _reader.ReadAsync(
            (connection, transaction) => new ContactActivity(
                normalized.Count == 0 ? [] : ReadInteractions(connection, transaction, normalized),
                RecentThreads(connection, transaction, normalized, cancellationToken)),
            cancellationToken);
    }

    public async Task<ContactEntry> CreateContactAsync(AddressBookId addressBook, ContactCard card, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        ContactCard normalized = card.Normalize() with { HasPhoto = false };
        if (addressBook.IsThisComputer)
        {
            Checked(normalized.ToFields());
        }

        (ContactEntry entry, long? account) = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                BookRow book = WritableBook(t.Connection, t.Transaction, addressBook.Value);
                long id = InsertContact(t.Connection, t.Transaction, book, normalized, Now());
                return (ReadEntry(t.Connection, t.Transaction, id)!, book.Account);
            },
            cancellationToken).ConfigureAwait(false);
        Written(account);
        return entry;
    }

    public async Task<ContactEntry> UpdateContactAsync(ContactId contact, ContactCard card, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        (ContactEntry entry, long? account) = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                ContactRow row = ExistingContact(t.Connection, t.Transaction, contact.Value);
                BookRow book = WritableBook(t.Connection, t.Transaction, row.Book);
                UpdateContact(t.Connection, t.Transaction, book, row, card, Now());
                return (ReadEntry(t.Connection, t.Transaction, row.Id)!, book.Account);
            },
            cancellationToken).ConfigureAwait(false);
        Written(account);
        return entry;
    }

    public async Task<bool> DeleteContactAsync(ContactId contact, CancellationToken cancellationToken = default)
    {
        (bool deleted, long? account) = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                if (ContactRows.Contact(t.Connection, t.Transaction, contact.Value) is not { PendingDelete: false } row)
                {
                    return (false, null);
                }

                BookRow book = WritableBook(t.Connection, t.Transaction, row.Book);
                DeleteContact(t.Connection, t.Transaction, book, row, Now());
                return (true, book.Account);
            },
            cancellationToken).ConfigureAwait(false);
        if (deleted)
        {
            Written(account);
        }

        return deleted;
    }

    public async Task<IReadOnlyList<IReadOnlyList<ContactId>>> FindDuplicatesAsync(AddressBookId addressBook, CancellationToken cancellationToken = default)
    {
        List<ContactRow> contacts = await _reader.ReadAsync(
            (connection, transaction) => ContactRows.Contacts(connection, transaction, addressBook.Value),
            cancellationToken).ConfigureAwait(false);
        List<ContactRow> candidates = [.. contacts.Where(row => row.OwnReadOnly == ContactReadOnlyReason.None)];

        // 以位址與電話把聯絡人連成組：同一個鍵的聯絡人合併到同一組（併查集）
        var parent = candidates.ToDictionary(row => row.Id, row => row.Id);
        long Find(long id)
        {
            while (parent[id] != id)
            {
                parent[id] = parent[parent[id]];
                id = parent[id];
            }

            return id;
        }

        var owners = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (ContactRow row in candidates)
        {
            IEnumerable<string> keys = row.Card.Emails.Select(email => "e:" + ContactAddresses.Normalize(email.Address))
                .Concat(row.Card.Phones.Select(phone => ContactRows.PhoneKey(phone.Number)).Where(key => key.Any(char.IsAsciiDigit)).Select(key => "p:" + key.TrimStart('+')));
            foreach (string key in keys.Where(key => key.Length > 2))
            {
                if (owners.TryGetValue(key, out long other))
                {
                    parent[Find(row.Id)] = Find(other);
                }
                else
                {
                    owners[key] = row.Id;
                }
            }
        }

        return [.. candidates
            .GroupBy(row => Find(row.Id))
            .Where(group => group.Count() > 1)
            .Select(group => (IReadOnlyList<ContactId>)[.. group.Select(row => new ContactId(row.Id)).OrderBy(id => id.Value)])
            .OrderBy(group => group[0].Value)];
    }

    public async Task<ContactEntry> MergeContactsAsync(ContactId keep, IReadOnlyCollection<ContactId> others, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(others);
        (ContactEntry entry, long? account) = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                ContactRow kept = ExistingContact(t.Connection, t.Transaction, keep.Value);
                BookRow book = WritableBook(t.Connection, t.Transaction, kept.Book);
                List<ContactRow> merged = [.. others.Where(id => id != keep).Distinct().Select(id => ExistingContact(t.Connection, t.Transaction, id.Value))];
                if (merged.Any(row => row.Book != kept.Book))
                {
                    throw new ContactWriteException(ContactWriteRejection.DifferentAddressBook);
                }

                if (merged.Any(row => row.OwnReadOnly != ContactReadOnlyReason.None) || kept.OwnReadOnly != ContactReadOnlyReason.None)
                {
                    throw new ContactWriteException(ContactWriteRejection.ContactReadOnly);
                }

                ContactCard card = merged.Aggregate(kept.Card, (current, other) => Union(current, other.Card));
                long now = Now();

                // 先刪除其他人：「這台電腦」的位址唯一性在刪除之後檢查，合併進來的位址不會被當成屬於別人
                foreach (ContactRow row in merged)
                {
                    DeleteContact(t.Connection, t.Transaction, book, row, now);
                }

                UpdateContact(t.Connection, t.Transaction, book, kept, card, now);
                return (ReadEntry(t.Connection, t.Transaction, kept.Id)!, book.Account);
            },
            cancellationToken).ConfigureAwait(false);
        Written(account);
        return entry;
    }

    public async Task<ContactImportResult> ImportAsync(AddressBookId addressBook, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default)
    {
        if (addressBook.IsThisComputer)
        {
            return await ImportVCardAsync(content, cancellationToken).ConfigureAwait(false);
        }

        IReadOnlyList<VCardParseResult> parsed = VCardDocument.ParseAll(content.Span, _fallback);
        (ContactImportResult result, long? account) = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                BookRow book = WritableBook(t.Connection, t.Transaction, addressBook.Value);
                return (ImportToSyncedBook(t.Connection, t.Transaction, book, parsed), book.Account);
            },
            cancellationToken).ConfigureAwait(false);
        if (result.Created + result.Updated > 0)
        {
            Written(account);
        }

        return result;
    }

    public async Task<ContactExport> ExportAsync(IReadOnlyCollection<ContactId> contacts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contacts);
        HashSet<long> wanted = [.. contacts.Select(id => id.Value)];
        IReadOnlyList<ContactEntry> listed = await ListContactsAsync(ContactQuery.All, cancellationToken).ConfigureAwait(false);
        return await ExportRowsAsync([.. listed.Where(entry => wanted.Contains(entry.Id.Value)).Select(entry => entry.Id.Value)], cancellationToken).ConfigureAwait(false);
    }

    public async Task<ContactExport> ExportAsync(AddressBookId? addressBook, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ContactEntry> listed = await ListContactsAsync(new ContactQuery { AddressBook = addressBook }, cancellationToken).ConfigureAwait(false);
        return await ExportRowsAsync([.. listed.Select(entry => entry.Id.Value)], cancellationToken).ConfigureAwait(false);
    }

    public async Task<ContactEntry> CopyToThisComputerAsync(ContactId contact, CancellationToken cancellationToken = default)
    {
        ContactEntry copied = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                ContactRow row = ExistingContact(t.Connection, t.Transaction, contact.Value);
                long id = CopyToThisComputer(t.Connection, t.Transaction, row.Card, Now());
                return ReadEntry(t.Connection, t.Transaction, id)!;
            },
            cancellationToken).ConfigureAwait(false);
        NotifyChanged();
        return copied;
    }

    /// <summary>
    /// 把欄位新增到「這台電腦」，或合併到已有其中一個位址的聯絡人（只補空白的欄位與新的值；屬於其他聯絡人的位址不搬動）。
    /// 只用格式合法的位址，同一個位址只留第一次出現的。
    /// </summary>
    /// <exception cref="ContactValidationException">沒有合法的位址。</exception>
    internal long CopyToThisComputer(SqliteConnection connection, SqliteTransaction transaction, ContactCard card, long now)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        ContactCard usable = card.Normalize() with
        {
            Emails = [.. card.Emails.Where(email => AddressValidation.IsValid(email.Address.Trim()) && seen.Add(ContactAddresses.Normalize(email.Address)))],
            HasPhoto = false,
        };
        if (usable.Emails.Count == 0)
        {
            throw new ContactValidationException([new ContactProblem(ContactProblemKind.NoAddress)]);
        }

        List<ContactRow> local = ContactRows.Contacts(connection, transaction, LocalBook);
        var owners = new Dictionary<string, ContactRow>(StringComparer.Ordinal);
        foreach (ContactRow row in local)
        {
            foreach (ContactEmail email in row.Card.Emails)
            {
                owners.TryAdd(ContactAddresses.Normalize(email.Address), row);
            }
        }

        ContactRow? target = usable.Emails.Select(email => owners.GetValueOrDefault(ContactAddresses.Normalize(email.Address))).FirstOrDefault(row => row is not null);
        if (target is null)
        {
            return ContactRows.InsertContact(connection, transaction, LocalBook, usable, _culture, now);
        }

        ContactCard additions = usable with { Emails = [.. usable.Emails.Where(email => !owners.ContainsKey(ContactAddresses.Normalize(email.Address)))] };
        ContactCard merged = Union(target.Card, additions);
        if (!merged.Equals(target.Card))
        {
            ContactRows.SetCard(connection, transaction, target.Id, merged, _culture, now);
        }

        return target.Id;
    }

    /// <summary>
    /// 欄位的聯集：單值的欄位保留 <paramref name="first"/> 的值，空白時取 <paramref name="second"/> 的；清單在後面補上 <paramref name="second"/>
    /// 中新的值（位址不分大小寫、電話只比較數字、網址不分大小寫、地址整筆比較）。
    /// </summary>
    internal static ContactCard Union(ContactCard first, ContactCard second)
    {
        ContactCard a = first.Normalize();
        ContactCard b = second.Normalize();
        var emails = new HashSet<string>(a.Emails.Select(email => ContactAddresses.Normalize(email.Address)), StringComparer.Ordinal);
        var phones = new HashSet<string>(a.Phones.Select(phone => ContactRows.PhoneKey(phone.Number)), StringComparer.Ordinal);
        var urls = new HashSet<string>(a.Urls, StringComparer.OrdinalIgnoreCase);
        return a with
        {
            DisplayName = Pick(a.DisplayName, b.DisplayName),
            Name = a.Name.IsEmpty ? b.Name : a.Name,
            Nickname = Pick(a.Nickname, b.Nickname),
            Emails = [.. a.Emails, .. b.Emails.Where(email => emails.Add(ContactAddresses.Normalize(email.Address)))],
            Phones = [.. a.Phones, .. b.Phones.Where(phone => phones.Add(ContactRows.PhoneKey(phone.Number)))],
            Addresses = [.. a.Addresses, .. b.Addresses.Where(address => !a.Addresses.Contains(address))],
            Urls = [.. a.Urls, .. b.Urls.Where(urls.Add)],
            Organization = Pick(a.Organization, b.Organization),
            Department = Pick(a.Department, b.Department),
            JobTitle = Pick(a.JobTitle, b.JobTitle),
            Birthday = a.Birthday ?? b.Birthday,
            Note = Pick(a.Note, b.Note),
        };

        static string Pick(string value, string fallback) => value.Length > 0 ? value : fallback;
    }

    /// <summary>新增一位聯絡人：「這台電腦」直接寫入（位址不能已屬於其他人），同步的通訊錄另外記下新增的意圖。</summary>
    private long InsertContact(SqliteConnection connection, SqliteTransaction transaction, BookRow book, ContactCard card, long now)
    {
        if (book.IsLocal)
        {
            ContactFields fields = Checked(card.ToFields());
            ThrowIfInUse(fields, ReadManual(connection, transaction), except: null);
            return ContactRows.InsertContact(connection, transaction, LocalBook, card, _culture, now);
        }

        string key = NewKey();
        long id = ContactRows.InsertContact(connection, transaction, book.Id, card, _culture, now, uid: key);
        ContactChangeQueue.ContactCreated(connection, transaction, book.Id, id, key, card.ResolveDisplayName(_culture), now);
        return id;
    }

    /// <summary>修改顯示的欄位：「這台電腦」直接寫入，同步的通訊錄另外記下改變的欄位。相片不能新增。</summary>
    private void UpdateContact(SqliteConnection connection, SqliteTransaction transaction, BookRow book, ContactRow row, ContactCard card, long now)
    {
        if (row.OwnReadOnly != ContactReadOnlyReason.None)
        {
            throw new ContactWriteException(ContactWriteRejection.ContactReadOnly);
        }

        ContactCard normalized = card.Normalize() with { HasPhoto = row.Card.HasPhoto && card.HasPhoto };
        if (book.IsLocal)
        {
            ContactFields fields = Checked(normalized.ToFields());
            ThrowIfInUse(fields, ReadManual(connection, transaction), except: new ContactId(row.Id));
            ContactRows.SetCard(connection, transaction, row.Id, normalized, _culture, now);
            return;
        }

        if (normalized.Equals(row.Card))
        {
            return;
        }

        ContactRows.SetCard(connection, transaction, row.Id, normalized, _culture, now);
        ContactChangeQueue.ContactUpdated(connection, transaction, row, normalized, normalized.ResolveDisplayName(_culture), now);
    }

    private void DeleteContact(SqliteConnection connection, SqliteTransaction transaction, BookRow book, ContactRow row, long now)
    {
        if (book.IsLocal)
        {
            ContactRows.Execute(connection, transaction, "DELETE FROM contact WHERE id = @id", ("@id", row.Id));
            return;
        }

        ContactChangeQueue.ContactDeleted(connection, transaction, row, row.Card.ResolveDisplayName(_culture), now);
    }

    /// <summary>
    /// 匯入同步的通訊錄：每張卡片以位址比對同一本中的聯絡人並合併（只補空白的欄位與新的值），其他的新增。
    /// 群組卡片、無法解讀與沒有任何欄位的卡片略過；超過能力描述上限或不支援的值略過並計數。
    /// </summary>
    private ContactImportResult ImportToSyncedBook(SqliteConnection connection, SqliteTransaction transaction, BookRow book, IReadOnlyList<VCardParseResult> parsed)
    {
        List<ContactRow> contacts = ContactRows.Contacts(connection, transaction, book.Id);
        var byAddress = new Dictionary<string, ContactRow>(StringComparer.Ordinal);
        foreach (ContactRow row in contacts.Where(row => row.OwnReadOnly == ContactReadOnlyReason.None))
        {
            foreach (ContactEmail email in row.Card.Emails)
            {
                byAddress.TryAdd(ContactAddresses.Normalize(email.Address), row);
            }
        }

        long now = Now();
        int created = 0, updated = 0, unchanged = 0, skipped = 0, dropped = 0;
        foreach (VCardParseResult result in parsed)
        {
            if (result.Document is not { } document || VCardContacts.Read(document) is not { IsGroup: false } read)
            {
                skipped++;
                continue;
            }

            (ContactCard card, int droppedValues) = Limited(read.Card with { HasPhoto = false }, book.Capabilities);
            dropped += droppedValues;
            if (card.Equals(ContactCard.Empty))
            {
                skipped++;
                continue;
            }

            ContactRow? target = card.Emails.Select(email => byAddress.GetValueOrDefault(ContactAddresses.Normalize(email.Address))).FirstOrDefault(row => row is not null);
            if (target is null)
            {
                long id = InsertContact(connection, transaction, book, card, now);
                ContactRow inserted = ContactRows.Contact(connection, transaction, id)!;
                foreach (ContactEmail email in card.Emails)
                {
                    byAddress.TryAdd(ContactAddresses.Normalize(email.Address), inserted);
                }

                created++;
                continue;
            }

            (ContactCard merged, int mergedDropped) = Limited(Union(target.Card, card), book.Capabilities);
            dropped += mergedDropped;
            if (merged.Equals(target.Card))
            {
                unchanged++;
                continue;
            }

            UpdateContact(connection, transaction, book, target, merged, now);
            ContactRow current = ContactRows.Contact(connection, transaction, target.Id)!;
            foreach (ContactEmail email in merged.Emails)
            {
                byAddress[ContactAddresses.Normalize(email.Address)] = current;
            }

            updated++;
        }

        return new ContactImportResult(parsed.Count, created, updated, unchanged, skipped) { DroppedValues = dropped };
    }

    /// <summary>依能力描述去掉不支援的欄位與超過數量上限的值，傳回去掉的值的數量。</summary>
    internal static (ContactCard Card, int Dropped) Limited(ContactCard card, AddressBookCapabilities capabilities)
    {
        int dropped = 0;
        ContactCard result = card.Normalize();
        if (capabilities.Unsupported != ContactCardFields.None)
        {
            ContactCard cleared = ContactCard.Empty.With(result, ~capabilities.Unsupported & ContactCardFields.All);
            dropped += CountValues(result) - CountValues(cleared);
            result = cleared;
        }

        foreach (ContactFieldLimit limit in capabilities.Limits)
        {
            (result, int removed) = limit.Field switch
            {
                ContactCardFields.Emails => Trim(result, result.Emails, limit, email => email.Kind.ToString(), list => result with { Emails = list }),
                ContactCardFields.Phones => Trim(result, result.Phones, limit, phone => phone.Kind.ToString(), list => result with { Phones = list }),
                ContactCardFields.Addresses => Trim(result, result.Addresses, limit, address => address.Kind.ToString(), list => result with { Addresses = list }),
                ContactCardFields.Urls => Trim(result, result.Urls, limit, _ => string.Empty, list => result with { Urls = list }),
                _ => (result, 0),
            };
            dropped += removed;
        }

        return (result, dropped);

        static (ContactCard, int) Trim<T>(ContactCard card, IReadOnlyList<T> items, ContactFieldLimit limit, Func<T, string> kind, Func<T[], ContactCard> with)
        {
            int seen = 0;
            T[] kept = [.. items.Where(item => limit.Kind is not { } k || string.Equals(kind(item), k, StringComparison.OrdinalIgnoreCase) ? ++seen <= limit.Maximum : true)];
            return kept.Length == items.Count ? (card, 0) : (with(kept), items.Count - kept.Length);
        }

        static int CountValues(ContactCard c) =>
            new[] { c.DisplayName, c.Nickname, c.Organization, c.Department, c.JobTitle, c.Note }.Count(value => value.Length > 0)
            + (c.Name.IsEmpty ? 0 : 1) + c.Emails.Count + c.Phones.Count + c.Addresses.Count + c.Urls.Count + (c.Birthday is null ? 0 : 1);
    }

    /// <summary>
    /// 匯出：vCard 原文的聯絡人匯出原文（有還沒送出的修改時，以保留式寫回套用在原文上），其他產生 vCard 3.0；
    /// 太大而沒有原文的無法解讀聯絡人略過。
    /// </summary>
    private async Task<ContactExport> ExportRowsAsync(IReadOnlyList<long> ids, CancellationToken cancellationToken)
    {
        Dictionary<long, ContactRow> rows = await _reader.ReadAsync(
            (connection, transaction) => ContactRows.Contacts(connection, transaction, book: null).Where(row => ids.Contains(row.Id)).ToDictionary(row => row.Id),
            cancellationToken).ConfigureAwait(false);
        var output = new StringBuilder();
        int count = 0;
        foreach (long id in ids)
        {
            if (rows.GetValueOrDefault(id) is not { } row || ExportText(row) is not { } text)
            {
                continue;
            }

            output.Append(text);
            count++;
        }

        return new ContactExport(Utf8.GetBytes(output.ToString()), count);
    }

    private string? ExportText(ContactRow row)
    {
        if (row.Raw is { } raw && row.RawFormat is ContactRawFormat.VCard21 or ContactRawFormat.VCard30 or ContactRawFormat.VCard40)
        {
            if (!row.Unreadable && VCardDocument.Parse(raw) is { Document: { SupportsWriteBack: true } document })
            {
                ContactCard confirmed = VCardContacts.Read(document).Card;
                return confirmed.Equals(row.Card) ? document.ToText() : VCardContacts.Apply(document, confirmed, row.Card).ToText();
            }

            string crlf = raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Replace("\n", "\r\n", StringComparison.Ordinal);
            return crlf.EndsWith("\r\n", StringComparison.Ordinal) ? crlf : crlf + "\r\n";
        }

        return row.Unreadable ? null : VCardContacts.Create(row.Card, VCardVersion.Version30, _random).ToText();
    }

    private static ContactEntry? ReadEntry(SqliteConnection connection, SqliteTransaction transaction, long id)
    {
        if (ContactRows.Contact(connection, transaction, id) is not { PendingDelete: false } row || ContactRows.Book(connection, transaction, row.Book) is not { } book)
        {
            return null;
        }

        bool pending = ContactRows.ChangesOf(connection, transaction, row.Id, null).Count > 0;
        List<long> groups = ContactRows.Query(
            connection,
            transaction,
            "SELECT m.group_id FROM contact_group_member m JOIN contact_group g ON g.id = m.group_id WHERE m.contact_id = @id AND g.pending_delete = 0 ORDER BY m.group_id",
            reader => reader.GetInt64(0),
            ("@id", row.Id));
        return ToEntry(row, book, pending, groups);
    }

    private static ContactEntry ToEntry(ContactRow row, BookRow book, bool pending, IEnumerable<long> groups) =>
        new(new ContactId(row.Id), new AddressBookId(row.Book), row.Card, DateTimeOffset.FromUnixTimeMilliseconds(row.CreatedAt), DateTimeOffset.FromUnixTimeMilliseconds(row.ModifiedAt))
        {
            HasPendingChanges = pending,
            ReadOnly = book.ReadOnly != AddressBookReadOnlyReason.None ? ContactReadOnlyReason.AddressBookReadOnly : row.OwnReadOnly,
            Groups = [.. groups.Select(group => new ContactGroupId(group))],
        };

    /// <summary>可以寫入的通訊錄。</summary>
    /// <exception cref="KeyNotFoundException">不存在。</exception>
    /// <exception cref="ContactWriteException">唯讀或帳號已停用。</exception>
    private static BookRow WritableBook(SqliteConnection connection, SqliteTransaction transaction, long id)
    {
        BookRow book = ContactRows.Book(connection, transaction, id) ?? throw new KeyNotFoundException($"Address book {id} does not exist.");
        return book.ReadOnly switch
        {
            AddressBookReadOnlyReason.None => book,
            AddressBookReadOnlyReason.AccountDisabled => throw new ContactWriteException(ContactWriteRejection.AccountDisabled),
            _ => throw new ContactWriteException(ContactWriteRejection.AddressBookReadOnly),
        };
    }

    private static ContactRow ExistingContact(SqliteConnection connection, SqliteTransaction transaction, long id) =>
        ContactRows.Contact(connection, transaction, id) is { PendingDelete: false } row ? row : throw new KeyNotFoundException($"Contact {id} does not exist.");

    /// <summary>新的聯絡人與群組的 UUID（第 4 版、小寫）：送到伺服器時作為 <c>UID</c> 與資源名稱。</summary>
    private string NewKey()
    {
        Span<byte> bytes = stackalloc byte[16];
        _random(bytes);
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x40);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true).ToString("D", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>寫入之後：通知清單；同步的通訊錄另外通知同步有新的待送出變更。</summary>
    private void Written(long? account)
    {
        NotifyChanged();
        if (account is { } id)
        {
            ChangesQueued?.Invoke(new AccountId(id));
        }
    }

    /// <summary>清單一次讀取的資料：通訊錄、聯絡人、成員關係與有還有效變更的聯絡人。</summary>
    private sealed class ListSnapshot
    {
        private readonly Dictionary<long, BookRow> _books;
        private readonly ILookup<long, long> _groupsOf;
        private readonly HashSet<long> _pending;

        private ListSnapshot(List<BookRow> books, List<ContactRow> contacts, List<(long Group, long Contact)> members, HashSet<long> pending)
        {
            _books = books.ToDictionary(book => book.Id);
            Contacts = contacts;
            _groupsOf = members.ToLookup(member => member.Contact, member => member.Group);
            _pending = pending;
        }

        public List<ContactRow> Contacts { get; }

        public static ListSnapshot Read(SqliteConnection connection, SqliteTransaction transaction, System.Globalization.CultureInfo culture, long? book)
        {
            HashSet<long> deletedGroups = [.. ContactRows.Groups(connection, transaction, book, includePendingDelete: true).Where(group => group.PendingDelete).Select(group => group.Id)];
            return new ListSnapshot(
                ContactRows.Books(connection, transaction, culture),
                ContactRows.Contacts(connection, transaction, book),
                [.. ContactRows.Members(connection, transaction, book).Where(member => !deletedGroups.Contains(member.Group))],
                ContactRows.WithLiveChanges(connection, transaction).Contacts);
        }

        public IEnumerable<long> GroupsOf(long contact) => _groupsOf[contact];

        public ContactEntry Entry(ContactRow row) => ToEntry(row, _books[row.Book], _pending.Contains(row.Id), _groupsOf[row.Id].OrderBy(id => id));
    }
}
