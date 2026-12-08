using Dapper;
using MailDesk.Core.Compose.Recipients;
using MailDesk.Core.Contacts;
using MailDesk.Infrastructure.Contacts;
using MailDesk.Infrastructure.Storage.Recipients;
using MailDesk.Infrastructure.Tests.Contacts.Sync;

namespace MailDesk.Infrastructure.Tests.Contacts;

/// <summary>
/// 自動完成合併所有通訊錄：同一個位址只出現一次，名稱依「這台電腦」、再依通訊錄的排列；無法解讀與等待刪除的不列入；
/// 隱藏的往來擷取位址屬於任何聯絡人時仍然出現。收件者欄位的群組：以名稱開頭找、展開為成員的主要位址。
/// </summary>
public sealed class AddressBookRecipientsTests : IAsyncLifetime
{
    private readonly ContactSyncFixture _f = new();
    private AddressBook _work = null!;

    private static CancellationToken Token => ContactSyncFixture.Token;

    public async ValueTask InitializeAsync()
    {
        FakeCollection work = _f.Server.AddCollection("work", "Work");
        FakeCollection archive = _f.Server.AddCollection("zz-archive", "Archive Z");
        _f.Server.Put(work, "a.vcf", ContactSyncFixture.Card("a", "Alice Work", "alice@example.com"));
        _f.Server.Put(work, "s.vcf", ContactSyncFixture.Card("s", "Sam", "sam@example.com"));
        _f.Server.Put(archive, "s2.vcf", ContactSyncFixture.Card("s2", "Samuel", "SAM@example.com"));
        _f.Server.Put(work, "broken.vcf", "BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Broken\r\nEMAIL:broken@example.com\r\n");
        await _f.EnableAsync();
        await _f.RoundAsync();
        _work = await _f.BookAsync("Work");
    }

    public ValueTask DisposeAsync() => _f.DisposeAsync();

    [Fact]
    public async Task Every_address_appears_once_named_by_this_computer_first_and_then_by_address_book_order()
    {
        await _f.Book.CreateContactAsync(AddressBookId.ThisComputer, new ContactCard { DisplayName = "Alice Local", Emails = [new ContactEmail("Alice@Example.com")] }, Token);
        await _f.Book.DeleteContactAsync((await _f.ContactAsync("Sam")).Id, Token);

        RecipientContactSnapshot snapshot = await _f.Book.GetAsync(Token);

        Assert.Equal(
            [("Alice@Example.com", "Alice Local"), ("SAM@example.com", "Samuel")],
            snapshot.Addresses.Select(address => (address.Address, address.DisplayName)));
    }

    [Fact]
    public async Task Suggestions_include_synced_contacts_and_hidden_addresses_that_belong_to_a_contact()
    {
        _f.Storage.Connection.Execute("INSERT INTO recipient (account_id, address, display_name, sent_count, received_count, last_seen_at) VALUES (1, 'sam@example.com', 'Sam H.', 3, 0, 0)");
        await _f.Book.HideAsync("sam@example.com", Token);
        var suggestions = new HistoryRecipientSuggestions(new HistoryReader(_f), _f.Book);

        IReadOnlyList<RecipientSuggestion> found = await suggestions.FindAsync([ContactSyncFixture.Account], "sam", 10, Token);

        RecipientSuggestion sam = Assert.Single(found);
        Assert.Equal(("sam@example.com", "Samuel", true), (sam.Address, sam.DisplayName, sam.IsContact));
        Assert.Empty(await suggestions.FindAsync([ContactSyncFixture.Account], "broken", 10, Token));
    }

    [Fact]
    public async Task Groups_are_found_by_name_prefix_and_expand_to_each_members_primary_address_once()
    {
        ContactGroup team = await _f.Book.CreateGroupAsync(_work.Id, "Team", Token);
        await _f.Book.CreateGroupAsync(_work.Id, "Teachers", Token);
        await _f.Book.CreateGroupAsync(_work.Id, "Other", Token);
        ContactEntry noMail = await _f.Book.CreateContactAsync(_work.Id, new ContactCard { DisplayName = "No Mail", Phones = [new ContactPhone("123")] }, Token);
        ContactEntry twin = await _f.Book.CreateContactAsync(_work.Id, new ContactCard { DisplayName = "Alice Twin", Emails = [new ContactEmail("ALICE@example.com")] }, Token);
        await _f.Book.AddToGroupAsync(team.Id, [(await _f.ContactAsync("Alice Work")).Id, (await _f.ContactAsync("Sam")).Id, noMail.Id, twin.Id], Token);

        IReadOnlyList<ContactGroupSuggestion> found = await _f.Book.FindGroupsAsync(" te", 4, Token);
        IReadOnlyList<ContactGroupSuggestion> limited = await _f.Book.FindGroupsAsync("t", 1, Token);
        IReadOnlyList<ContactGroupRecipient> expanded = await _f.Book.ExpandGroupAsync(team.Id, Token);

        Assert.Equal([("Teachers", 0), ("Team", 4)], found.Select(group => (group.Name, group.MemberCount)));
        Assert.Single(limited);
        Assert.Empty(await _f.Book.FindGroupsAsync("  ", 4, Token));
        Assert.Equal([("ALICE@example.com", "Alice Twin"), ("sam@example.com", "Sam")], expanded.Select(member => (member.Address, member.DisplayName)));
    }

    /// <summary>直接讀 <c>recipient</c> 的收件者歷史（測試環境沒有郵件儲存）。</summary>
    private sealed class HistoryReader(ContactSyncFixture fixture) : IRecipientHistoryReader
    {
        public Task<IReadOnlyList<RankedRecipient>> FindAsync(Core.Mailbox.AccountId account, string prefix, int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<RankedRecipient>>(
            [
                .. fixture.Storage.Connection.Query<(string Address, string? Name, long Sent)>("SELECT address, display_name, sent_count FROM recipient WHERE account_id = @account", new { account = account.Value })
                    .Select(row => new RankedRecipient(row.Address, row.Name, row.Sent, 0, DateTimeOffset.UnixEpoch)),
            ]);
    }
}
