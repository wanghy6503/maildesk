using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Contacts;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Search;

namespace MailDesk.Infrastructure.Tests.Contacts;

/// <summary>
/// 本機聯絡人的清單（往來擷取與手動聯絡人以位址去重、手動優先、隱藏）、搜尋、新增與編輯的檢查、詳情（往來的帳號與次數、
/// 近期往來的討論串），以及變更的通知。
/// </summary>
public sealed class ContactBookTests : IDisposable
{
    private readonly ContactFixture _fixture = new();

    private static CancellationToken Token => ContactFixture.Token;

    private StorageContactBook Book => _fixture.Book;

    [Fact]
    public async Task The_list_merges_harvested_addresses_across_accounts_and_prefers_a_manual_contact_with_the_same_address()
    {
        (AccountId work, _) = await _fixture.Mail.AccountAsync("me@example.com");
        (AccountId personal, _) = await _fixture.Mail.AccountAsync("me@example.net");
        (AccountId other, _) = await _fixture.Mail.AccountAsync("me@example.org");
        _fixture.History(work, "amy@example.com", "Amy", minute: 1);
        _fixture.History(personal, "amy@example.com", "Amy Chen", minute: 9);
        _fixture.History(other, "amy@example.com", null, minute: 20);
        _fixture.History(work, "bob@example.com", null);
        _fixture.History(personal, "carol@example.com", "Carol");
        Contact carol = await _fixture.CreateAsync("Carol Lin", "CAROL@example.com", "carol.lin@example.org");

        IReadOnlyList<ContactSummary> list = await _fixture.ListAsync();

        Assert.Equal(["Amy Chen", "bob@example.com", "Carol Lin"], list.Select(summary => summary.Title));
        Assert.Equal(
            [ContactKey.Harvested("amy@example.com"), ContactKey.Harvested("bob@example.com"), ContactKey.Manual(carol.Id)],
            list.Select(summary => summary.Key));
        Assert.Equal(["CAROL@example.com", "carol.lin@example.org"], list[2].Addresses);
        Assert.All(list, summary => Assert.False(summary.IsHidden));
    }

    [Fact]
    public async Task Hidden_addresses_leave_the_list_until_unhidden_and_never_hide_a_manual_contact()
    {
        (AccountId work, _) = await _fixture.Mail.AccountAsync();
        _fixture.History(work, "amy@example.com", "Amy");
        _fixture.History(work, "bob@example.com", "Bob");
        Contact bob = await _fixture.CreateAsync("Bob Manual", "bob@example.com");

        await Book.HideAsync("AMY@example.com", Token);
        await Book.HideAsync("bob@example.com", Token);
        await Book.HideAsync("amy@example.com", Token);

        Assert.Equal(["Bob Manual"], (await _fixture.ListAsync()).Select(summary => summary.Title));
        IReadOnlyList<ContactSummary> withHidden = await _fixture.ListAsync(includeHidden: true);
        Assert.Equal([("Amy", true), ("Bob Manual", false)], withHidden.Select(summary => (summary.Title, summary.IsHidden)));

        await Book.UnhideAsync("amy@example.com", Token);
        Assert.Equal(["Amy", "Bob Manual"], (await _fixture.ListAsync()).Select(summary => summary.Title));

        // 刪除手動聯絡人之後，它的位址以往來擷取的項目出現，而那個位址仍是隱藏的
        Assert.True(await Book.DeleteAsync(bob.Id, Token));
        Assert.Equal(["Amy"], (await _fixture.ListAsync()).Select(summary => summary.Title));
        Assert.Contains(await _fixture.ListAsync(includeHidden: true), summary => summary.Key == ContactKey.Harvested("bob@example.com") && summary.IsHidden);
        await Assert.ThrowsAsync<ArgumentException>(() => Book.HideAsync(" ", Token));
    }

    [Theory]
    [InlineData("小明", "王小明")]
    [InlineData("ＥＸＡＭＰＬＥ.ORG", "Amy")]
    [InlineData("SMITH", "Bob Smith")]
    [InlineData("net", "Bob Smith")]
    public async Task Searching_matches_a_substring_of_names_and_addresses(string search, string expected)
    {
        (AccountId work, _) = await _fixture.Mail.AccountAsync();
        _fixture.History(work, "ming@example.com", "王小明");
        _fixture.History(work, "amy@example.org", "Amy");
        await _fixture.CreateAsync("Bob Smith", "bob@example.net");

        IReadOnlyList<ContactSummary> found = await _fixture.ListAsync(search);

        Assert.Equal([expected], found.Select(summary => summary.Title));
        Assert.Empty(await _fixture.ListAsync("nobody"));
    }

    [Fact]
    public async Task Saving_rejects_problems_and_an_address_that_belongs_to_another_contact_without_writing()
    {
        Contact amy = await _fixture.CreateAsync("Amy", "amy@example.com");
        Contact bob = await _fixture.CreateAsync("Bob", "bob@example.com");

        ContactValidationException noAddress = await Assert.ThrowsAsync<ContactValidationException>(() => _fixture.CreateAsync("Nobody"));
        ContactValidationException taken = await Assert.ThrowsAsync<ContactValidationException>(() => _fixture.CreateAsync("Copy", "new@example.com", "AMY@example.com"));
        ContactValidationException takenOnEdit = await Assert.ThrowsAsync<ContactValidationException>(
            () => Book.UpdateAsync(bob.Id, new ContactFields { DisplayName = "Bob", EmailAddresses = ["bob@example.com", "amy@example.com"] }, Token));

        Assert.Equal([new ContactProblem(ContactProblemKind.NoAddress)], noAddress.Problems);
        Assert.Equal([new ContactProblem(ContactProblemKind.AddressInUse, "AMY@example.com", amy.Id)], taken.Problems);
        Assert.Equal([new ContactProblem(ContactProblemKind.AddressInUse, "amy@example.com", amy.Id)], takenOnEdit.Problems);
        Assert.Equal(2, _fixture.ContactCount);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => Book.UpdateAsync(new ContactId(99), new ContactFields { EmailAddresses = ["x@example.com"] }, Token));
    }

    [Fact]
    public async Task Editing_replaces_the_fields_keeps_the_creation_time_and_may_reorder_its_own_addresses()
    {
        Contact amy = await _fixture.CreateAsync("Amy", "amy@example.com", "amy@example.org");
        _fixture.Mail.MailTime.Advance(TimeSpan.FromMinutes(5));

        Contact edited = await Book.UpdateAsync(
            amy.Id,
            new ContactFields
            {
                DisplayName = " Amy Chen ",
                EmailAddresses = ["AMY@example.org", "amy@example.com"],
                PhoneNumbers = ["0912 345 678"],
                Company = "Contoso",
                JobTitle = "Lead",
                Note = "a\r\nb",
            },
            Token);

        Assert.Equal("Amy Chen", edited.Fields.DisplayName);
        Assert.Equal(["AMY@example.org", "amy@example.com"], edited.Fields.EmailAddresses);
        Assert.Equal("a\nb", edited.Fields.Note);
        Assert.Equal(amy.CreatedAt, edited.CreatedAt);
        Assert.Equal(amy.CreatedAt.AddMinutes(5), edited.ModifiedAt);
        ContactDetails details = (await Book.GetDetailsAsync(ContactKey.Manual(amy.Id), Token))!;
        Assert.Equal(edited, details.Contact);
    }

    [Fact]
    public async Task Details_list_the_interactions_per_account_and_the_recent_threads_from_or_to_any_address()
    {
        (AccountId work, FolderId workInbox) = await _fixture.Mail.AccountAsync("me@example.com", "Work");
        (AccountId personal, FolderId personalInbox) = await _fixture.Mail.AccountAsync("me@example.net", "Personal");
        EmailAddress amy = new("Amy", "amy@example.com");
        EmailAddress amyOther = new("Amy", "amy@example.org");
        EmailAddress me = new(null, "me@example.com");
        await _fixture.Mail.DeliverAsync(work, workInbox, new SearchMessage("From Amy") { From = amy, Minute = 1 });
        await _fixture.Mail.DeliverAsync(work, workInbox, new SearchMessage("To Amy") { From = me, To = [new EmailAddress(null, "AMY@example.com")], Minute = 2 });
        await _fixture.Mail.DeliverAsync(work, workInbox, new SearchMessage("Copied Amy") { From = new(null, "bob@example.com"), Cc = [amy], Minute = 3 });
        await _fixture.Mail.DeliverAsync(work, workInbox, new SearchMessage("Unrelated") { From = new(null, "bob@example.com"), Minute = 4 });
        await _fixture.Mail.DeliverAsync(personal, personalInbox, new SearchMessage("Personal from Amy") { From = amy, Minute = 5 });
        await _fixture.Mail.DeliverAsync(personal, personalInbox, new SearchMessage("Other address") { From = amyOther, Minute = 6 });
        await _fixture.Mail.DeliverAsync(personal, personalInbox, new SearchMessage("Mentions amy@example.com in the subject") { Minute = 7 });
        _fixture.History(work, "amy@example.com", "Amy", sent: 1, received: 2, minute: 3);
        _fixture.History(personal, "amy@example.org", "Amy", received: 1, minute: 6);
        _fixture.History(personal, "amy@example.com", "Amy", received: 1, minute: 5);
        Contact contact = await _fixture.CreateAsync("Amy Chen", "amy@example.com", "amy@example.org");

        ContactDetails details = (await Book.GetDetailsAsync(ContactKey.Manual(contact.Id), Token))!;

        Assert.Equal(contact, details.Contact);
        Assert.Equal(
            [
                (work, "Work", "amy@example.com", 1L, 2L, MailFixture.Start.AddMinutes(3)),
                (personal, "Personal", "amy@example.com", 0L, 1L, MailFixture.Start.AddMinutes(5)),
                (personal, "Personal", "amy@example.org", 0L, 1L, MailFixture.Start.AddMinutes(6)),
            ],
            details.Interactions.Select(i => (i.Account, i.AccountName, i.Address, i.SentCount, i.ReceivedCount, i.LastSeenAt)));
        Assert.Equal(
            ["Other address", "Personal from Amy", "Copied Amy", "To Amy", "From Amy"],
            details.RecentThreads.Select(thread => thread.Subject));
    }

    [Fact]
    public async Task At_most_the_newest_twenty_threads_are_listed()
    {
        (AccountId work, FolderId inbox) = await _fixture.Mail.AccountAsync();
        for (int i = 0; i < 25; i++)
        {
            await _fixture.Mail.DeliverAsync(work, inbox, new SearchMessage($"Mail {i}") { From = new(null, "amy@example.com"), Minute = i });
        }

        _fixture.History(work, "amy@example.com", null, received: 25, minute: 24);

        ContactDetails details = (await Book.GetDetailsAsync(ContactKey.Harvested("amy@example.com"), Token))!;

        Assert.Equal(ContactDetails.RecentThreadLimit, details.RecentThreads.Count);
        Assert.Equal("Mail 24", details.RecentThreads[0].Subject);
        Assert.Equal("Mail 5", details.RecentThreads[^1].Subject);
    }

    [Fact]
    public async Task Details_of_a_harvested_address_are_read_only_and_disappear_when_a_manual_contact_takes_the_address()
    {
        (AccountId work, _) = await _fixture.Mail.AccountAsync();
        _fixture.History(work, "amy@example.com", "Amy", sent: 3);

        ContactDetails harvested = (await Book.GetDetailsAsync(ContactKey.Harvested("Amy@Example.com"), Token))!;
        Assert.Null(harvested.Contact);
        Assert.Equal("Amy", harvested.Summary.Title);
        Assert.Equal(3, Assert.Single(harvested.Interactions).SentCount);
        Assert.Null(await Book.GetDetailsAsync(ContactKey.Harvested("nobody@example.com"), Token));

        Contact contact = await _fixture.CreateAsync("Amy Chen", "amy@example.com");
        Assert.Null(await Book.GetDetailsAsync(ContactKey.Harvested("amy@example.com"), Token));
        Assert.NotNull(await Book.GetDetailsAsync(ContactKey.Manual(contact.Id), Token));

        await Book.DeleteAsync(contact.Id, Token);
        Assert.Null(await Book.GetDetailsAsync(ContactKey.Manual(contact.Id), Token));
        Assert.NotNull(await Book.GetDetailsAsync(ContactKey.Harvested("amy@example.com"), Token));
        Assert.False(await Book.DeleteAsync(contact.Id, Token));
    }

    [Fact]
    public async Task Every_change_is_announced_and_writes_that_change_nothing_are_not()
    {
        Contact amy = await _fixture.CreateAsync("Amy", "amy@example.com");
        await Book.UpdateAsync(amy.Id, new ContactFields { DisplayName = "Amy C", EmailAddresses = ["amy@example.com"] }, Token);
        await Book.HideAsync("bob@example.com", Token);
        await Book.HideAsync("bob@example.com", Token);
        await Book.UnhideAsync("bob@example.com", Token);
        await Book.UnhideAsync("bob@example.com", Token);
        await Book.DeleteAsync(amy.Id, Token);
        await Book.DeleteAsync(amy.Id, Token);

        Assert.Equal(5, _fixture.Changes);
    }

    public void Dispose() => _fixture.Dispose();
}
