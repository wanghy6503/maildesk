using System.Text;
using Dapper;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Contacts.Sync;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Contacts.Sync;

namespace MailDesk.Infrastructure.Tests.Contacts;

/// <summary>
/// 多通訊錄的聯絡人：位址唯一只在「這台電腦」（D45）、「這台電腦」恰好一本而且不能刪除（D46）、同步的通訊錄的意圖與合併規則、
/// 同一位聯絡人送出中的變更不合併（D48 的前提）、唯讀的拒絕、合併重複、匯入到同步的通訊錄、匯出原文、複製到「這台電腦」，
/// 以及移除帳號時在同一個交易中刪除它的通訊錄、聯絡人、群組與變更（D49）。
/// </summary>
public sealed class AddressBookContactsTests : IAsyncLifetime
{
    private readonly ContactSyncFixture _f = new();
    private FakeCollection _work = null!;
    private AddressBook _book = null!;

    private static CancellationToken Token => ContactSyncFixture.Token;

    public async ValueTask InitializeAsync()
    {
        _work = _f.Server.AddCollection("work", "Work");
        _f.Server.Put(_work, "a.vcf", ContactSyncFixture.Card("aaaaaaaa-0000-4000-8000-000000000001", "Alice", "alice@example.com"));
        await _f.EnableAsync();
        await _f.RoundAsync();
        _book = await _f.BookAsync("Work");
    }

    public ValueTask DisposeAsync() => _f.DisposeAsync();

    [Fact]
    public async Task An_address_is_unique_only_within_this_computer()
    {
        await _f.Book.CreateContactAsync(AddressBookId.ThisComputer, Card("Local Alice", "alice@example.com"), Token);

        ContactValidationException duplicate = await Assert.ThrowsAsync<ContactValidationException>(
            () => _f.Book.CreateContactAsync(AddressBookId.ThisComputer, Card("Another", "ALICE@example.com"), Token));
        ContactEntry synced = await _f.Book.CreateContactAsync(_book.Id, Card("Second Alice", "alice@example.com"), Token);

        Assert.Equal(ContactProblemKind.AddressInUse, Assert.Single(duplicate.Problems).Kind);
        Assert.Equal(_book.Id, synced.AddressBook);
        Assert.Equal(3, (await _f.Book.ListContactsAsync(ContactQuery.All, Token)).Count(entry => entry.PrimaryAddress.Equals("alice@example.com", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task The_address_book_on_this_computer_comes_first_and_cannot_be_deleted()
    {
        IReadOnlyList<AddressBook> books = await _f.Book.ListAddressBooksAsync(Token);

        Assert.Equal((AddressBookId.ThisComputer, AddressBookSource.ThisComputer, false), (books[0].Id, books[0].Source, books[0].IsReadOnly));
        Assert.Equal(ContactGroupForm.Local, books[0].Capabilities.Groups);
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => _f.Storage.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, t => t.Connection.Execute("DELETE FROM address_book WHERE id = 1", transaction: t.Transaction), Token));
    }

    [Fact]
    public async Task Two_unsent_updates_merge_into_one_with_the_union_of_fields_and_the_latest_values()
    {
        ContactEntry alice = await _f.ContactAsync("Alice");

        await _f.Book.UpdateContactAsync(alice.Id, alice.Card with { JobTitle = "Engineer", Note = "first" }, Token);
        ContactEntry once = (await _f.Book.GetContactAsync(alice.Id, Token))!;
        await _f.Book.UpdateContactAsync(alice.Id, once.Card with { Note = "second", Department = "R&D" }, Token);

        (string kind, string payload) = Assert.Single(Changes());
        Assert.Equal("update", kind);
        Assert.Contains("\"jobTitle\":\"Engineer\"", payload, StringComparison.Ordinal);
        Assert.Contains("\"note\":\"second\"", payload, StringComparison.Ordinal);
        Assert.Contains("\"changed\":[\"department\",\"jobTitle\",\"note\"]", payload, StringComparison.Ordinal);
        await _f.RoundAsync();
        UpdateContactIntent sent = Assert.Single(_f.Server.Applied.OfType<UpdateContactIntent>());
        Assert.Equal(ContactCardFields.JobTitle | ContactCardFields.Department | ContactCardFields.Note, sent.Before.ChangedFields(sent.After));
    }

    [Fact]
    public async Task An_unsent_create_absorbs_later_updates_and_is_dropped_together_with_a_delete()
    {
        ContactEntry created = await _f.Book.CreateContactAsync(_book.Id, Card("New", "new@example.com"), Token);
        await _f.Book.UpdateContactAsync(created.Id, created.Card with { JobTitle = "Manager" }, Token);
        Assert.Equal(["create"], Changes().Select(change => change.Kind));

        await _f.Book.DeleteContactAsync(created.Id, Token);

        Assert.Empty(Changes());
        Assert.Null(await _f.Book.GetContactAsync(created.Id, Token));
        Assert.Equal(0, _f.Count($"SELECT count(*) FROM contact WHERE id = {created.Id.Value}"));
    }

    [Fact]
    public async Task Deleting_after_an_unsent_update_sends_only_the_delete_and_hides_the_contact_until_it_is_sent()
    {
        ContactEntry alice = await _f.ContactAsync("Alice");
        await _f.Book.UpdateContactAsync(alice.Id, alice.Card with { JobTitle = "Engineer" }, Token);

        Assert.True(await _f.Book.DeleteContactAsync(alice.Id, Token));

        Assert.Equal(["delete"], Changes().Select(change => change.Kind));
        Assert.Null(await _f.Book.GetContactAsync(alice.Id, Token));
        Assert.Equal(1, _f.Count("SELECT pending_delete FROM contact WHERE remote_id IS NOT NULL"));
        Assert.DoesNotContain((await _f.Book.GetAsync(Token)).Addresses, address => address.Address == "alice@example.com");
        await _f.RoundAsync();
        Assert.Empty(_work.Items);
        Assert.Equal(0, _f.Count("SELECT count(*) FROM contact WHERE address_book_id <> 1"));
    }

    [Fact]
    public async Task A_change_that_is_being_sent_is_not_merged_and_the_next_one_waits_behind_it()
    {
        ContactEntry alice = await _f.ContactAsync("Alice");
        await _f.Book.UpdateContactAsync(alice.Id, alice.Card with { JobTitle = "Engineer" }, Token);
        _f.Storage.Connection.Execute("UPDATE contact_change SET state = 'sending'");

        await _f.Book.UpdateContactAsync(alice.Id, (await _f.Book.GetContactAsync(alice.Id, Token))!.Card with { Note = "later" }, Token);

        Assert.Equal([("update", "sending"), ("update", "pending")], _f.Storage.Connection.Query<(string, string)>("SELECT kind, state FROM contact_change ORDER BY id").ToList());
        await _f.RoundAsync();
        Assert.Equal([ContactCardFields.JobTitle, ContactCardFields.Note], _f.Server.Applied.OfType<UpdateContactIntent>().Select(update => update.Before.ChangedFields(update.After)));
        Assert.Contains("NOTE:later", _work.Items.Values.Single().Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Read_only_address_books_unreadable_and_vcard_2_1_contacts_refuse_edits_but_the_latter_two_can_be_deleted()
    {
        _f.Server.Put(_work, "broken.vcf", "BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Broken\r\n");
        _f.Server.Put(_work, "old.vcf", "BEGIN:VCARD\r\nVERSION:2.1\r\nFN:Old Card\r\nEMAIL;INTERNET:old@example.com\r\nEND:VCARD\r\n");
        await _f.RoundAsync();
        IReadOnlyList<ContactEntry> entries = await _f.Book.ListContactsAsync(new ContactQuery { AddressBook = _book.Id }, Token);
        ContactEntry broken = entries.Single(entry => entry.ReadOnly == ContactReadOnlyReason.Unreadable);
        ContactEntry old = entries.Single(entry => entry.ReadOnly == ContactReadOnlyReason.UnsupportedVersion);

        Assert.Equal(("Broken", "Old Card"), (broken.Card.DisplayName, old.Card.DisplayName));
        Assert.Equal(ContactWriteRejection.ContactReadOnly, (await Assert.ThrowsAsync<ContactWriteException>(() => _f.Book.UpdateContactAsync(broken.Id, broken.Card with { Note = "x" }, Token))).Reason);
        Assert.Equal(ContactWriteRejection.ContactReadOnly, (await Assert.ThrowsAsync<ContactWriteException>(() => _f.Book.UpdateContactAsync(old.Id, old.Card with { Note = "x" }, Token))).Reason);
        Assert.True(await _f.Book.DeleteContactAsync(broken.Id, Token));
        Assert.True(await _f.Book.DeleteContactAsync(old.Id, Token));

        _f.Storage.Connection.Execute($"UPDATE address_book SET read_only = 1 WHERE id = {_book.Id.Value}");
        ContactWriteException readOnly = await Assert.ThrowsAsync<ContactWriteException>(() => _f.Book.CreateContactAsync(_book.Id, Card("X", "x@example.com"), Token));
        Assert.Equal(ContactWriteRejection.AddressBookReadOnly, readOnly.Reason);
        Assert.DoesNotContain(await _f.Book.FindDuplicatesAsync(_book.Id, Token), group => group.Contains(broken.Id));
    }

    [Fact]
    public async Task Duplicates_by_address_or_phone_digits_merge_into_one_update_and_deletes_in_a_synced_book()
    {
        ContactEntry alice = await _f.ContactAsync("Alice");
        ContactEntry twin = await _f.Book.CreateContactAsync(_book.Id, Card("Alice Twin", "ALICE@example.com") with { Organization = "Example Corp" }, Token);
        ContactEntry phone = await _f.Book.CreateContactAsync(_book.Id, new ContactCard { DisplayName = "Phone Only", Phones = [new ContactPhone("0912 000 000")], Urls = ["https://example.com"] }, Token);
        await _f.RoundAsync();
        _f.Server.Applied.Clear();

        IReadOnlyList<IReadOnlyList<ContactId>> duplicates = await _f.Book.FindDuplicatesAsync(_book.Id, Token);
        ContactEntry merged = await _f.Book.MergeContactsAsync(alice.Id, [twin.Id, phone.Id], Token);
        await _f.RoundAsync();

        Assert.Equal([alice.Id, twin.Id, phone.Id], Assert.Single(duplicates));
        Assert.Equal(("Alice", "Example Corp"), (merged.Card.DisplayName, merged.Card.Organization));
        Assert.Equal(["https://example.com"], merged.Card.Urls);
        Assert.Single(merged.Card.Emails);
        Assert.Single(_f.Server.Applied.OfType<UpdateContactIntent>());
        Assert.Equal(2, _f.Server.Applied.OfType<DeleteContactIntent>().Count());
        Assert.Single(_work.Items);
    }

    [Fact]
    public async Task Merging_on_this_computer_keeps_the_addresses_of_the_merged_contacts()
    {
        ContactEntry keep = await _f.Book.CreateContactAsync(AddressBookId.ThisComputer, Card("Keep", "keep@example.com"), Token);
        ContactEntry other = await _f.Book.CreateContactAsync(AddressBookId.ThisComputer, Card(string.Empty, "other@example.com") with { JobTitle = "Lead" }, Token);

        ContactEntry merged = await _f.Book.MergeContactsAsync(keep.Id, [other.Id], Token);

        Assert.Equal(["keep@example.com", "other@example.com"], merged.Card.Emails.Select(email => email.Address));
        Assert.Equal(("Keep", "Lead"), (merged.Card.DisplayName, merged.Card.JobTitle));
        Assert.Null(await _f.Book.GetContactAsync(other.Id, Token));
    }

    [Fact]
    public async Task Importing_into_a_synced_book_merges_by_address_creates_the_rest_and_records_one_intent_each()
    {
        string file =
            "BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Alice A.\r\nEMAIL:alice@example.com\r\nORG:Example Corp\r\nEND:VCARD\r\n"
            + "BEGIN:VCARD\r\nVERSION:4.0\r\nFN:Eve\r\nEMAIL;TYPE=home:eve@example.com\r\nBDAY:--0229\r\nEND:VCARD\r\n"
            + "BEGIN:VCARD\r\nVERSION:4.0\r\nKIND:group\r\nFN:Some Group\r\nEND:VCARD\r\n";

        ContactImportResult result = await _f.Book.ImportAsync(_book.Id, Encoding.UTF8.GetBytes(file), Token);

        Assert.Equal(new ContactImportResult(3, 1, 1, 0, 1), result);
        Assert.Equal(("Alice", "Example Corp"), ((await _f.ContactAsync("Alice")).Card.DisplayName, (await _f.ContactAsync("Alice")).Card.Organization));
        Assert.Equal(new ContactBirthday(null, 2, 29), (await _f.ContactAsync("Eve")).Card.Birthday);
        Assert.Equal(["update", "create"], Changes().Select(change => change.Kind));
    }

    [Fact]
    public async Task Import_drops_values_beyond_the_address_books_limits_and_counts_them()
    {
        _f.Storage.Connection.Execute(
            $"UPDATE address_book SET capabilities = json_set(capabilities, '$.limits', json('[{{\"fields\":[\"emails\"],\"maximum\":1}}]'), '$.unsupported', json('[\"urls\"]')) WHERE id = {_book.Id.Value}");
        string file = "BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Many\r\nEMAIL:one@example.com\r\nEMAIL:two@example.com\r\nURL:https://example.com\r\nEND:VCARD\r\n";

        ContactImportResult result = await _f.Book.ImportAsync(_book.Id, Encoding.UTF8.GetBytes(file), Token);

        Assert.Equal((1, 2), (result.Created, result.DroppedValues));
        ContactEntry many = await _f.ContactAsync("Many");
        Assert.Equal(["one@example.com"], many.Card.Emails.Select(email => email.Address));
        Assert.Empty(many.Card.Urls);
    }

    [Fact]
    public async Task Export_writes_the_server_original_for_synced_cards_and_generates_vcard_3_for_this_computer()
    {
        ContactEntry alice = await _f.ContactAsync("Alice");
        await _f.Book.UpdateContactAsync(alice.Id, alice.Card with { JobTitle = "Engineer" }, Token);
        ContactEntry local = await _f.Book.CreateContactAsync(AddressBookId.ThisComputer, Card("Local", "local@example.com"), Token);

        ContactExport export = await _f.Book.ExportAsync([local.Id, alice.Id], Token);

        string text = Encoding.UTF8.GetString(export.Content);
        Assert.Equal(2, export.Count);
        Assert.Contains("X-UNKNOWN;FOO=bar:keep me\r\n", text, StringComparison.Ordinal);
        Assert.Contains("TITLE:Engineer\r\n", text, StringComparison.Ordinal);
        Assert.Contains("UID:aaaaaaaa-0000-4000-8000-000000000001\r\n", text, StringComparison.Ordinal);
        Assert.Contains("BEGIN:VCARD\r\nVERSION:3.0\r\nPRODID:-//MailDesk//Contacts//EN\r\n", text, StringComparison.Ordinal);
        Assert.Contains("FN:Local\r\n", text, StringComparison.Ordinal);
        Assert.Equal(2, (await _f.Book.ExportAsync(addressBook: null, Token)).Count);
    }

    [Fact]
    public async Task Copying_to_this_computer_merges_into_the_contact_that_already_has_the_address()
    {
        ContactEntry local = await _f.Book.CreateContactAsync(AddressBookId.ThisComputer, Card(string.Empty, "alice@example.com"), Token);
        ContactEntry alice = await _f.ContactAsync("Alice");

        ContactEntry copied = await _f.Book.CopyToThisComputerAsync(alice.Id, Token);
        ContactEntry phoneOnly = await _f.Book.CreateContactAsync(_book.Id, new ContactCard { DisplayName = "No Mail", Phones = [new ContactPhone("123")] }, Token);

        Assert.Equal(local.Id, copied.Id);
        Assert.Equal(("Alice", "0912-000-000"), (copied.Card.DisplayName, copied.Card.Phones.Single().Number));
        await Assert.ThrowsAsync<ContactValidationException>(() => _f.Book.CopyToThisComputerAsync(phoneOnly.Id, Token));
    }

    [Fact]
    public async Task Groups_on_this_computer_are_local_and_their_names_are_unique_ignoring_case()
    {
        ContactEntry local = await _f.Book.CreateContactAsync(AddressBookId.ThisComputer, Card("Local", "local@example.com"), Token);
        ContactGroup group = await _f.Book.CreateGroupAsync(AddressBookId.ThisComputer, " Friends ", Token);

        await _f.Book.AddToGroupAsync(group.Id, [local.Id], Token);
        ContactWriteException duplicate = await Assert.ThrowsAsync<ContactWriteException>(() => _f.Book.CreateGroupAsync(AddressBookId.ThisComputer, "FRIENDS", Token));
        ContactId alice = (await _f.ContactAsync("Alice")).Id;
        ContactWriteException elsewhere = await Assert.ThrowsAsync<ContactWriteException>(() => _f.Book.AddToGroupAsync(group.Id, [alice], Token));
        Assert.True(await _f.Book.DeleteGroupAsync(group.Id, Token));

        Assert.Equal((ContactWriteRejection.GroupNameInUse, ContactWriteRejection.DifferentAddressBook), (duplicate.Reason, elsewhere.Reason));
        Assert.Empty(Changes());
        Assert.NotNull(await _f.Book.GetContactAsync(local.Id, Token));
        Assert.Empty(await _f.Book.ListGroupsAsync(null, Token));
    }

    [Fact]
    public async Task Removing_the_account_deletes_its_address_books_contacts_groups_and_changes_in_the_same_transaction()
    {
        _f.Server.Put(_work, "g.vcf", ContactSyncFixture.AppleGroup("group-1", "Team", "aaaaaaaa-0000-4000-8000-000000000001"));
        await _f.RoundAsync();
        await _f.Book.CreateContactAsync(AddressBookId.ThisComputer, Card("Local", "local@example.com"), Token);
        ContactEntry alice = await _f.ContactAsync("Alice");
        await _f.Book.UpdateContactAsync(alice.Id, alice.Card with { JobTitle = "Engineer" }, Token);
        var store = new MailStore(_f.Time);

        await _f.Storage.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, t => store.DeleteAccount(t, ContactSyncFixture.Account), Token);

        Assert.Equal((1, 1, 0, 0, 0), (_f.Count("SELECT count(*) FROM address_book"), _f.Count("SELECT count(*) FROM contact"), _f.Count("SELECT count(*) FROM contact_group"), _f.Count("SELECT count(*) FROM contact_group_member"), _f.Count("SELECT count(*) FROM contact_change")));
        Assert.Equal(ContactSyncState.Off, (await _f.RoundAsync()).State);
        Assert.Null(_f.Sync.StatusOf(ContactSyncFixture.Account));
    }

    private static ContactCard Card(string name, string address) => new() { DisplayName = name, Emails = [new ContactEmail(address)] };

    private List<(string Kind, string Payload)> Changes() =>
        [.. _f.Storage.Connection.Query<(string, string)>("SELECT kind, payload FROM contact_change ORDER BY id")];
}
