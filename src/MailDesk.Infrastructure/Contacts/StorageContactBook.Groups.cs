using MailDesk.Core.Contacts;
using MailDesk.Infrastructure.Contacts.Storage;
using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Contacts;

public sealed partial class StorageContactBook
{
    public Task<IReadOnlyList<ContactGroup>> ListGroupsAsync(AddressBookId? addressBook, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync<IReadOnlyList<ContactGroup>>(
            (connection, transaction) => [.. ReadGroups(connection, transaction, addressBook?.Value).Select(item => item.Group)],
            cancellationToken);

    public async Task<ContactGroup> CreateGroupAsync(AddressBookId addressBook, string name, CancellationToken cancellationToken = default)
    {
        string trimmed = GroupName(name);
        (ContactGroup group, long? account) = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                BookRow book = GroupBook(t.Connection, t.Transaction, addressBook.Value);
                ThrowIfNameInUse(t.Connection, t.Transaction, book.Id, trimmed, except: null);
                long now = Now();
                string? key = book.IsLocal ? null : NewKey();
                long id = ContactRows.Scalar(
                    t.Connection,
                    t.Transaction,
                    "INSERT INTO contact_group (address_book_id, uid, name, created_at, modified_at) VALUES (@book, @uid, @name, @now, @now) RETURNING id",
                    ("@book", book.Id),
                    ("@uid", key),
                    ("@name", trimmed),
                    ("@now", now))!.Value;
                if (key is not null)
                {
                    ContactChangeQueue.GroupCreated(t.Connection, t.Transaction, book.Id, id, key, trimmed, now);
                }

                return (ReadGroup(t.Connection, t.Transaction, id), book.Account);
            },
            cancellationToken).ConfigureAwait(false);
        Written(account);
        return group;
    }

    public async Task<ContactGroup> RenameGroupAsync(ContactGroupId group, string name, CancellationToken cancellationToken = default)
    {
        string trimmed = GroupName(name);
        (ContactGroup renamed, long? account) = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                GroupRow row = ExistingGroup(t.Connection, t.Transaction, group.Value);
                BookRow book = GroupBook(t.Connection, t.Transaction, row.Book);
                if (string.Equals(row.Name, trimmed, StringComparison.Ordinal))
                {
                    return (ReadGroup(t.Connection, t.Transaction, row.Id), (long?)null);
                }

                ThrowIfNameInUse(t.Connection, t.Transaction, book.Id, trimmed, except: row.Id);
                long now = Now();
                ContactRows.Execute(t.Connection, t.Transaction, "UPDATE contact_group SET name = @name, modified_at = @now WHERE id = @id", ("@name", trimmed), ("@now", now), ("@id", row.Id));
                if (!book.IsLocal)
                {
                    ContactChangeQueue.GroupRenamed(t.Connection, t.Transaction, row, trimmed, now);
                }

                return (ReadGroup(t.Connection, t.Transaction, row.Id), book.Account);
            },
            cancellationToken).ConfigureAwait(false);
        Written(account);
        return renamed;
    }

    public async Task<bool> DeleteGroupAsync(ContactGroupId group, CancellationToken cancellationToken = default)
    {
        (bool deleted, long? account) = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                if (ContactRows.Group(t.Connection, t.Transaction, group.Value) is not { PendingDelete: false } row)
                {
                    return (false, null);
                }

                BookRow book = GroupBook(t.Connection, t.Transaction, row.Book);
                if (book.IsLocal)
                {
                    ContactRows.Execute(t.Connection, t.Transaction, "DELETE FROM contact_group WHERE id = @id", ("@id", row.Id));
                }
                else
                {
                    ContactChangeQueue.GroupDeleted(t.Connection, t.Transaction, row, Now());
                }

                return (true, book.Account);
            },
            cancellationToken).ConfigureAwait(false);
        if (deleted)
        {
            Written(account);
        }

        return deleted;
    }

    public Task AddToGroupAsync(ContactGroupId group, IReadOnlyCollection<ContactId> contacts, CancellationToken cancellationToken = default) =>
        ChangeMembersAsync(group, contacts, add: true, cancellationToken);

    public Task RemoveFromGroupAsync(ContactGroupId group, IReadOnlyCollection<ContactId> contacts, CancellationToken cancellationToken = default) =>
        ChangeMembersAsync(group, contacts, add: false, cancellationToken);

    public Task<IReadOnlyList<ContactGroupSuggestion>> FindGroupsAsync(string query, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        if (query.Trim().Length == 0)
        {
            return Task.FromResult<IReadOnlyList<ContactGroupSuggestion>>([]);
        }

        return _reader.ReadAsync<IReadOnlyList<ContactGroupSuggestion>>(
            (connection, transaction) => [.. ReadGroups(connection, transaction, book: null)
                .Where(item => ContactValidation.StartsWith(item.Group.Name, query))
                .Take(limit)
                .Select(item => new ContactGroupSuggestion(item.Group.Id, item.Group.AddressBook, item.Group.Name, item.Group.MemberCount))],
            cancellationToken);
    }

    public async Task<IReadOnlyList<ContactGroupRecipient>> ExpandGroupAsync(ContactGroupId group, CancellationToken cancellationToken = default)
    {
        List<ContactRow> members = await _reader.ReadAsync(
            (connection, transaction) => ContactRows.Contacts(connection, transaction, book: null)
                .Where(row => !row.Unreadable)
                .Join(
                    ContactRows.Query(connection, transaction, "SELECT contact_id FROM contact_group_member WHERE group_id = @group", reader => reader.GetInt64(0), ("@group", group.Value)),
                    row => row.Id,
                    id => id,
                    (row, _) => row)
                .ToList(),
            cancellationToken).ConfigureAwait(false);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return [.. members
            .Select(row => (Row: row, Title: row.Card.ResolveDisplayName(_culture)))
            .OrderBy(item => item.Title, StringComparer.Create(_culture, ignoreCase: true))
            .ThenBy(item => item.Row.Id)
            .Where(item => item.Row.Card.Emails.Count > 0 && seen.Add(ContactAddresses.Normalize(item.Row.Card.Emails[0].Address)))
            .Select(item =>
            {
                string name = ContactRows.NameOf(item.Row.Card, _culture);
                return new ContactGroupRecipient(item.Row.Card.Emails[0].Address, name.Length > 0 ? name : null);
            })];
    }

    private async Task ChangeMembersAsync(ContactGroupId group, IReadOnlyCollection<ContactId> contacts, bool add, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contacts);
        (bool changed, long? account) = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                GroupRow row = ExistingGroup(t.Connection, t.Transaction, group.Value);
                BookRow book = GroupBook(t.Connection, t.Transaction, row.Book);
                HashSet<long> current = [.. ContactRows.Query(t.Connection, t.Transaction, "SELECT contact_id FROM contact_group_member WHERE group_id = @group", reader => reader.GetInt64(0), ("@group", row.Id))];
                var changedIds = new List<long>();
                foreach (long id in contacts.Select(contact => contact.Value).Distinct())
                {
                    if (add)
                    {
                        ContactRow member = ExistingContact(t.Connection, t.Transaction, id);
                        if (member.Book != row.Book)
                        {
                            throw new ContactWriteException(ContactWriteRejection.DifferentAddressBook);
                        }

                        if (current.Add(id))
                        {
                            ContactRows.Execute(t.Connection, t.Transaction, "INSERT INTO contact_group_member (group_id, contact_id) VALUES (@group, @contact)", ("@group", row.Id), ("@contact", id));
                            changedIds.Add(id);
                        }
                    }
                    else if (current.Remove(id))
                    {
                        ContactRows.Execute(t.Connection, t.Transaction, "DELETE FROM contact_group_member WHERE group_id = @group AND contact_id = @contact", ("@group", row.Id), ("@contact", id));
                        changedIds.Add(id);
                    }
                }

                if (changedIds.Count > 0 && !book.IsLocal)
                {
                    ContactChangeQueue.GroupMembersChanged(t.Connection, t.Transaction, row, add ? changedIds : [], add ? [] : changedIds, Now());
                }

                return (changedIds.Count > 0, book.Account);
            },
            cancellationToken).ConfigureAwait(false);
        if (changed)
        {
            Written(account);
        }
    }

    /// <summary>群組，依通訊錄的排列、再依名稱；成員數只算沒有等待刪除的聯絡人。</summary>
    private List<(ContactGroup Group, BookRow Book)> ReadGroups(SqliteConnection connection, SqliteTransaction transaction, long? book)
    {
        List<BookRow> books = ContactRows.Books(connection, transaction, _culture);
        Dictionary<long, (int Index, BookRow Book)> order = books.Select((row, index) => (row, index)).ToDictionary(pair => pair.row.Id, pair => (pair.index, pair.row));
        Dictionary<long, int> counts = ContactRows.Query(
            connection,
            transaction,
            "SELECT m.group_id, count(*) FROM contact_group_member m JOIN contact c ON c.id = m.contact_id WHERE c.pending_delete = 0 GROUP BY m.group_id",
            reader => (reader.GetInt64(0), checked((int)reader.GetInt64(1))))
            .ToDictionary(pair => pair.Item1, pair => pair.Item2);
        HashSet<long> pending = ContactRows.WithLiveChanges(connection, transaction).Groups;
        StringComparer names = StringComparer.Create(_culture, ignoreCase: true);
        return [.. ContactRows.Groups(connection, transaction, book)
            .Where(row => order.ContainsKey(row.Book))
            .OrderBy(row => order[row.Book].Index)
            .ThenBy(row => row.Name, names)
            .ThenBy(row => row.Id)
            .Select(row => (new ContactGroup(new ContactGroupId(row.Id), new AddressBookId(row.Book), row.Name, counts.GetValueOrDefault(row.Id)) { HasPendingChanges = pending.Contains(row.Id) }, order[row.Book].Book))];
    }

    private ContactGroup ReadGroup(SqliteConnection connection, SqliteTransaction transaction, long id) =>
        ReadGroups(connection, transaction, ContactRows.Group(connection, transaction, id)!.Book).First(item => item.Group.Id.Value == id).Group;

    /// <summary>可以寫入而且有群組的通訊錄。</summary>
    private static BookRow GroupBook(SqliteConnection connection, SqliteTransaction transaction, long id)
    {
        BookRow book = WritableBook(connection, transaction, id);
        return book.Capabilities.Groups == ContactGroupForm.None ? throw new ContactWriteException(ContactWriteRejection.GroupsNotSupported) : book;
    }

    private static GroupRow ExistingGroup(SqliteConnection connection, SqliteTransaction transaction, long id) =>
        ContactRows.Group(connection, transaction, id) is { PendingDelete: false } row ? row : throw new KeyNotFoundException($"Group {id} does not exist.");

    private static string GroupName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        string trimmed = name.Trim();
        return trimmed.Length > 0 ? trimmed : throw new ContactWriteException(ContactWriteRejection.GroupNameEmpty);
    }

    private static void ThrowIfNameInUse(SqliteConnection connection, SqliteTransaction transaction, long book, string name, long? except)
    {
        if (ContactRows.Groups(connection, transaction, book).Any(group => group.Id != except && string.Equals(group.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ContactWriteException(ContactWriteRejection.GroupNameInUse);
        }
    }
}
