using System.Text.Json.Nodes;
using MailDesk.Core.Accounts;
using MailDesk.Core.Contacts;
using MailDesk.Infrastructure.Contacts.MicrosoftGraph;
using MailDesk.Infrastructure.Tests.Contacts.Google;
using MailDesk.ProtocolTesting.Contacts;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Contacts.MicrosoftGraph;

/// <summary>
/// Microsoft 通訊錄對本機回送位址上的假 Graph：多個資料夾、<c>delta</c> 的增量、<c>deltaLink</c> 失效、只送變更的屬性與 <c>If-Match</c>、
/// 版本衝突、欄位上限與沒有群組。
/// </summary>
public sealed class MicrosoftContactsTests : IAsyncDisposable
{
    private const string ContactsScope = "https://graph.microsoft.com/Contacts.ReadWrite";

    private readonly FakeGraphContactsServer _server = new();
    private readonly CloudContactsFixture _f;

    public MicrosoftContactsTests()
    {
        _f = new CloudContactsFixture(OAuthProvider.Microsoft, (http, tokens) => new MicrosoftContactsProvider(http, tokens, TimeProvider.System, NullLogger<MicrosoftContactsProvider>.Instance, _server.ApiBase));
        _server.AcceptedTokens.Add(_f.FakeTokens.Current);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _f.DisposeAsync();
        await _server.DisposeAsync();
    }

    [Fact]
    public async Task The_default_folder_its_folders_and_their_subfolders_become_address_books_with_their_own_contacts()
    {
        string family = _server.AddFolder("Family");
        string cousins = _server.AddFolder("Cousins", family);
        _server.AddContact(FakeGraphContactsServer.DefaultFolder, Contact("Alice", "alice@example.com"));
        _server.AddContact(family, Contact("Mom", "mom@example.com"));
        _server.AddContact(cousins, Contact("Cousin", "cousin@example.com"));

        ContactSyncEnableResult enabled = await _f.EnableAsync(ContactsScope);
        await _f.SyncAsync();

        Assert.Equal(3, enabled.AddressBooks);
        IReadOnlyList<AddressBook> books = await _f.BooksAsync();
        Assert.Equal(["Contacts", "Cousins", "Family"], books.Select(book => book.Name).Order());
        Assert.All(books, book =>
        {
            Assert.Equal(AddressBookSource.Microsoft, book.Source);
            Assert.Equal(ContactGroupForm.None, book.Capabilities.Groups);
        });
        Assert.Equal(["Mom"], (await _f.ContactsAsync(books.Single(book => book.Name == "Family").Id)).Select(entry => entry.Card.DisplayName));
        Assert.Equal(["Cousin"], (await _f.ContactsAsync(books.Single(book => book.Name == "Cousins").Id)).Select(entry => entry.Card.DisplayName));
        Assert.Equal(["Alice"], (await _f.ContactsAsync(books.Single(book => book.Name == "Contacts").Id)).Select(entry => entry.Card.DisplayName));
        Assert.All(_f.FakeTokens.Requested, kind => Assert.Equal(OAuthScopeKind.Contacts, kind));
    }

    [Fact]
    public async Task Later_rounds_follow_the_delta_link_for_changes_and_deletions_across_pages()
    {
        _server.MaxPageSize = 1;
        string alice = _server.AddContact(FakeGraphContactsServer.DefaultFolder, Contact("Alice", "alice@example.com"));
        string bob = _server.AddContact(FakeGraphContactsServer.DefaultFolder, Contact("Bob", "bob@example.com"));
        await _f.EnableAsync(ContactsScope);
        await _f.SyncAsync();

        _server.ChangeContact(alice, new JsonObject { ["jobTitle"] = "Engineer" });
        _server.DeleteContact(bob);
        _server.AddContact(FakeGraphContactsServer.DefaultFolder, Contact("Carol", "carol@example.com"));
        await _f.SyncAsync();

        Assert.Equal(["Alice", "Carol"], (await _f.ContactsAsync()).Select(entry => entry.Card.DisplayName).Order());
        Assert.Equal("Engineer", (await _f.ContactAsync("Alice")).Card.JobTitle);
        Assert.Contains(_server.Requests, request => request.Query.ContainsKey("$deltatoken"));
        Assert.Contains(_server.Requests, request => request.Query.ContainsKey("$skiptoken"));
    }

    [Fact]
    public async Task An_invalid_delta_link_falls_back_to_a_full_round_compared_with_the_local_contacts()
    {
        _server.AddContact(FakeGraphContactsServer.DefaultFolder, Contact("Alice", "alice@example.com"));
        string bob = _server.AddContact(FakeGraphContactsServer.DefaultFolder, Contact("Bob", "bob@example.com"));
        await _f.EnableAsync(ContactsScope);
        await _f.SyncAsync();

        _server.DeleteContact(bob);
        _server.InvalidateDeltaLinks();
        await _f.SyncAsync();

        Assert.Equal(["Alice"], (await _f.ContactsAsync()).Select(entry => entry.Card.DisplayName));
        List<FakeRestRequest> deltas = [.. _server.Requests.Where(request => request.Path.EndsWith("/delta", StringComparison.Ordinal))];
        Assert.True(deltas[^2].Query.ContainsKey("$deltatoken"));
        Assert.False(deltas[^1].Query.ContainsKey("$deltatoken"));
    }

    [Fact]
    public async Task Only_a_missing_folder_is_removed_locally_and_the_default_folder_never_is()
    {
        string family = _server.AddFolder("Family");
        _server.AddContact(FakeGraphContactsServer.DefaultFolder, Contact("Alice", "alice@example.com"));
        await _f.EnableAsync(ContactsScope);
        await _f.SyncAsync();
        _server.Server.Inject(request => request.Path.EndsWith("/me/contacts/delta", StringComparison.Ordinal), new FakeRestResponse(404));
        _server.Server.Inject(request => request.Path.EndsWith($"/contactFolders/{family}/contacts/delta", StringComparison.Ordinal), new FakeRestResponse(410));

        ContactSyncStatus failed = await _f.RoundAsync();

        Assert.Equal(ContactSyncState.Failed, failed.State);
        Assert.Equal(2, (await _f.BooksAsync()).Count);
        Assert.Equal(["Alice"], (await _f.ContactsAsync()).Select(entry => entry.Card.DisplayName));

        _server.Server.Inject(request => request.Path.EndsWith($"/contactFolders/{family}/contacts/delta", StringComparison.Ordinal), new FakeRestResponse(404));
        await _f.RoundAsync();
        Assert.Equal(["Contacts"], (await _f.BooksAsync()).Select(book => book.Name));
    }

    [Fact]
    public async Task A_change_patches_only_the_changed_properties_and_the_display_name_with_If_Match()
    {
        JsonObject contact = Contact("Alice", "alice@example.com");
        contact["companyName"] = "Example Corp";
        string alice = _server.AddContact(FakeGraphContactsServer.DefaultFolder, contact);
        await _f.EnableAsync(ContactsScope);
        await _f.SyncAsync();
        string etag = _server.Contact(alice)["@odata.etag"]!.GetValue<string>();
        ContactEntry entry = await _f.ContactAsync("Alice");

        await _f.Book.UpdateContactAsync(entry.Id, entry.Card with { Phones = [new ContactPhone("+1 555 0100", ContactPhoneKind.Mobile), new ContactPhone("+1 555 0101", ContactPhoneKind.Work)] }, Token);
        await _f.SyncAsync();

        (string id, string? ifMatch, JsonObject body) = Assert.Single(_server.Patches);
        Assert.Equal(alice, id);
        Assert.Equal(etag, ifMatch);
        Assert.Equal(["businessPhones", "displayName", "homePhones", "mobilePhone"], body.Select(pair => pair.Key).Order());
        Assert.Equal("+1 555 0100", body["mobilePhone"]!.GetValue<string>());
        JsonObject stored = _server.Contact(alice);
        Assert.Equal("Example Corp", stored["companyName"]!.GetValue<string>());
        Assert.Equal("+1 555 0101", stored["businessPhones"]![0]!.GetValue<string>());
        Assert.False((await _f.ContactAsync("Alice")).HasPendingChanges);
    }

    [Fact]
    public async Task A_412_is_a_version_conflict_resolved_on_the_server_version()
    {
        string alice = _server.AddContact(FakeGraphContactsServer.DefaultFolder, Contact("Alice", "alice@example.com"));
        await _f.EnableAsync(ContactsScope);
        await _f.SyncAsync();
        ContactEntry entry = await _f.ContactAsync("Alice");
        _server.ChangeContact(alice, new JsonObject { ["personalNotes"] = "Changed elsewhere" });

        await _f.Book.UpdateContactAsync(entry.Id, entry.Card with { Department = "Sales" }, Token);
        await _f.SyncAsync();

        Assert.Equal(2, _server.Patches.Count);
        JsonObject stored = _server.Contact(alice);
        Assert.Equal("Changed elsewhere", stored["personalNotes"]!.GetValue<string>());
        Assert.Equal("Sales", stored["department"]!.GetValue<string>());
    }

    [Fact]
    public async Task New_contacts_are_posted_to_their_folder_and_deletions_carry_If_Match()
    {
        string family = _server.AddFolder("Family");
        await _f.EnableAsync(ContactsScope);
        await _f.SyncAsync();
        AddressBook book = (await _f.BooksAsync()).Single(candidate => candidate.Name == "Family");

        await _f.Book.CreateContactAsync(book.Id, new ContactCard { DisplayName = "Dad", Emails = [new ContactEmail("dad@example.com")], Birthday = new ContactBirthday(null, 6, 1) }, Token);
        await _f.SyncAsync();
        Assert.Contains(_server.Requests, request => request.Method == "POST" && request.Path.EndsWith($"/contactFolders/{family}/contacts", StringComparison.Ordinal));
        ContactEntry dad = await _f.ContactAsync("Dad");

        // Graph 不能表示沒有年份的生日：不寫入，讀回的是伺服器的值
        Assert.Null(_server.Requests.Single(request => request.Method == "POST").Json!["birthday"]);
        Assert.Null(dad.Card.Birthday);

        Assert.True(await _f.Book.DeleteContactAsync(dad.Id, Token));
        await _f.SyncAsync();
        FakeRestRequest delete = Assert.Single(_server.Requests, request => request.Method == "DELETE");
        Assert.NotNull(delete.Header("If-Match"));
        Assert.Empty(await _f.ContactsAsync(book.Id));
    }

    [Fact]
    public async Task The_capabilities_carry_the_field_limits_and_no_groups()
    {
        await _f.EnableAsync(ContactsScope);
        AddressBook book = Assert.Single(await _f.BooksAsync());

        Assert.Contains(new ContactFieldLimit(ContactCardFields.Emails, 3), book.Capabilities.Limits);
        Assert.Contains(new ContactFieldLimit(ContactCardFields.Phones, 2) { Kind = nameof(ContactPhoneKind.Work) }, book.Capabilities.Limits);
        Assert.Contains(new ContactFieldLimit(ContactCardFields.Phones, 2) { Kind = nameof(ContactPhoneKind.Home) }, book.Capabilities.Limits);
        Assert.Contains(new ContactFieldLimit(ContactCardFields.Phones, 1) { Kind = nameof(ContactPhoneKind.Mobile) }, book.Capabilities.Limits);
        Assert.Contains(new ContactFieldLimit(ContactCardFields.Addresses, 1) { Kind = nameof(ContactAddressKind.Home) }, book.Capabilities.Limits);
        Assert.Contains(new ContactFieldLimit(ContactCardFields.Urls, 1), book.Capabilities.Limits);
        ContactWriteException refused = await Assert.ThrowsAsync<ContactWriteException>(() => _f.Book.CreateGroupAsync(book.Id, "Team", Token));
        Assert.Equal(ContactWriteRejection.GroupsNotSupported, refused.Reason);
    }

    [Fact]
    public void The_contact_json_maps_each_slot_and_keeps_values_within_the_limits()
    {
        var card = new ContactCard
        {
            DisplayName = "Alice Chen",
            Name = new ContactName { Prefix = "Dr.", Given = "Alice", Middle = "M", Family = "Chen", Suffix = "Jr." },
            Nickname = "Al",
            Emails = [new ContactEmail("a@example.com"), new ContactEmail("b@example.com"), new ContactEmail("c@example.com")],
            Phones = [new ContactPhone("1", ContactPhoneKind.Mobile), new ContactPhone("2", ContactPhoneKind.Work), new ContactPhone("3", ContactPhoneKind.Work), new ContactPhone("4", ContactPhoneKind.Home)],
            Addresses = [new ContactPostalAddress { Street = "1 Main St", City = "Springfield", Kind = ContactAddressKind.Home }, new ContactPostalAddress { City = "Redmond", Kind = ContactAddressKind.Work }],
            Urls = ["https://example.com"],
            Organization = "Example Corp",
            Department = "R&D",
            JobTitle = "Engineer",
            Birthday = new ContactBirthday(1990, 4, 1),
            Note = "Line 1\nLine 2",
        };
        JsonObject json = GraphContactJson.Create(card);

        Assert.Equal(card.Normalize(), GraphContactJson.Read(json));
        Assert.Equal("1990-04-01T00:00:00Z", json["birthday"]!.GetValue<string>());
        Assert.Null(json["otherAddress"]);
    }

    private static JsonObject Contact(string name, string email) => new()
    {
        ["displayName"] = name,
        ["givenName"] = name,
        ["emailAddresses"] = new JsonArray(new JsonObject { ["name"] = name, ["address"] = email }),
    };
}
