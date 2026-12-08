using System.Text.Json.Nodes;
using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Contacts;
using MailDesk.Infrastructure.Contacts.Google;
using MailDesk.Infrastructure.Contacts.Sync;
using MailDesk.ProtocolTesting.Contacts;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Contacts.Google;

/// <summary>
/// Google 通訊錄對本機回送位址上的假 People API：開啟與初次同步、增量同步、同步權杖過期、新增、只送變更的欄位、版本衝突、刪除、群組，
/// 以及權杖被拒、限流與未授予範圍。
/// </summary>
public sealed class GoogleContactsTests : IAsyncDisposable
{
    private const string ContactsScope = "https://www.googleapis.com/auth/contacts";

    private readonly FakeGooglePeopleServer _server = new();
    private readonly CloudContactsFixture _f;

    public GoogleContactsTests()
    {
        _f = new CloudContactsFixture(OAuthProvider.Google, (http, tokens) => new GoogleContactsProvider(http, tokens, TimeProvider.System, NullLogger<GoogleContactsProvider>.Instance, _server.ApiBase));
        _server.AcceptedTokens.Add(_f.FakeTokens.Current);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _f.DisposeAsync();
        await _server.DisposeAsync();
    }

    [Fact]
    public async Task Enabling_creates_My_Contacts_and_the_first_sync_reads_people_across_pages_and_only_user_groups()
    {
        _server.MaxPageSize = 1;
        string alice = _server.AddPerson(Person("Alice", "alice@example.com"));
        _server.AddPerson(Person("Bob", "bob@example.com"));
        string friends = _server.AddGroup("Friends");
        await AddMemberAsync(friends, alice);

        ContactSyncEnableResult enabled = await _f.EnableAsync(ContactsScope);
        await _f.SyncAsync();

        Assert.Equal(1, enabled.AddressBooks);
        AddressBook book = Assert.Single(await _f.BooksAsync());
        Assert.Equal("My Contacts", book.Name);
        Assert.Equal(AddressBookSource.Google, book.Source);
        Assert.Equal(ContactGroupForm.Native, book.Capabilities.Groups);
        Assert.Equal(["Alice", "Bob"], (await _f.ContactsAsync()).Select(entry => entry.Card.DisplayName).Order());
        ContactGroup group = Assert.Single(await _f.Book.ListGroupsAsync(book.Id, Token));
        Assert.Equal("Friends", group.Name);
        Assert.Equal(1, group.MemberCount);
        Assert.Contains(_server.Requests, request => request.Path.EndsWith("/connections", StringComparison.Ordinal) && request.Query.ContainsKey("pageToken"));
        Assert.All(_server.Requests, request => Assert.Equal("Bearer " + _f.FakeTokens.Current, request.Header("Authorization")));
        Assert.All(_f.FakeTokens.Requested, kind => Assert.Equal(OAuthScopeKind.Contacts, kind));
    }

    [Fact]
    public async Task Later_rounds_use_the_sync_token_for_changes_additions_and_deletions()
    {
        string alice = _server.AddPerson(Person("Alice", "alice@example.com"));
        string bob = _server.AddPerson(Person("Bob", "bob@example.com"));
        await _f.EnableAsync(ContactsScope);
        await _f.SyncAsync();

        _server.ChangePerson(alice, new JsonObject { ["organizations"] = new JsonArray(new JsonObject { ["name"] = "Example Corp", ["title"] = "Engineer" }) });
        _server.DeletePerson(bob);
        _server.AddPerson(Person("Carol", "carol@example.com"));
        await _f.SyncAsync();

        Assert.Equal(["Alice", "Carol"], (await _f.ContactsAsync()).Select(entry => entry.Card.DisplayName).Order());
        Assert.Equal("Engineer", (await _f.ContactAsync("Alice")).Card.JobTitle);
        FakeRestRequest last = _server.Requests.Last(request => request.Path.EndsWith("/connections", StringComparison.Ordinal));
        Assert.True(last.Query.ContainsKey("syncToken"));
        Assert.Equal("true", last.Query["requestSyncToken"]);
    }

    [Fact]
    public async Task An_expired_sync_token_falls_back_to_a_full_listing_compared_with_the_local_contacts()
    {
        _server.AddPerson(Person("Alice", "alice@example.com"));
        string bob = _server.AddPerson(Person("Bob", "bob@example.com"));
        await _f.EnableAsync(ContactsScope);
        await _f.SyncAsync();

        _server.DeletePerson(bob);
        _server.ExpiredBefore = _server.Sequence + 1;
        await _f.SyncAsync();

        Assert.Equal(["Alice"], (await _f.ContactsAsync()).Select(entry => entry.Card.DisplayName));
        List<FakeRestRequest> listings = [.. _server.Requests.Where(request => request.Path.EndsWith("/connections", StringComparison.Ordinal))];
        Assert.True(listings[^2].Query.ContainsKey("syncToken"));
        Assert.False(listings[^1].Query.ContainsKey("syncToken"));
    }

    [Fact]
    public async Task A_new_contact_is_created_with_createContact_and_keeps_the_server_version()
    {
        await _f.EnableAsync(ContactsScope);
        await _f.SyncAsync();
        AddressBook book = Assert.Single(await _f.BooksAsync());

        await _f.Book.CreateContactAsync(book.Id, new ContactCard
        {
            DisplayName = "Dave Lin",
            Name = new ContactName { Given = "Dave", Family = "Lin" },
            Emails = [new ContactEmail("dave@example.com", ContactEmailKind.Work)],
            Phones = [new ContactPhone("+1 555 0100", ContactPhoneKind.Mobile)],
            Birthday = new ContactBirthday(null, 2, 29),
        }, Token);
        await _f.SyncAsync();

        FakeRestRequest create = Assert.Single(_server.Requests, request => request.Path.EndsWith("people:createContact", StringComparison.Ordinal));
        JsonObject body = create.Json!;
        Assert.Equal("dave@example.com", body["emailAddresses"]![0]!["value"]!.GetValue<string>());
        Assert.Equal("work", body["emailAddresses"]![0]!["type"]!.GetValue<string>());
        Assert.Equal("mobile", body["phoneNumbers"]![0]!["type"]!.GetValue<string>());
        Assert.Null(body["birthdays"]![0]!["date"]!["year"]);
        ContactEntry dave = await _f.ContactAsync("Dave Lin");
        Assert.False(dave.HasPendingChanges);
        Assert.Equal(new ContactBirthday(null, 2, 29), dave.Card.Birthday);
        Assert.Equal(1, _f.Count("SELECT count(*) FROM contact WHERE remote_id LIKE 'people/%' AND raw_format IS NOT NULL"));
    }

    [Fact]
    public async Task A_change_sends_only_the_changed_fields_with_their_mask_and_keeps_custom_types_and_other_fields()
    {
        JsonObject person = Person("Alice", "alice@example.com");
        person["phoneNumbers"] = new JsonArray(new JsonObject { ["value"] = "+1 555 0100", ["type"] = "workMobile", ["formattedType"] = "Work Mobile" });
        person["occupations"] = new JsonArray(new JsonObject { ["value"] = "Pilot" });
        string alice = _server.AddPerson(person);
        await _f.EnableAsync(ContactsScope);
        await _f.SyncAsync();
        ContactEntry entry = await _f.ContactAsync("Alice");

        await _f.Book.UpdateContactAsync(entry.Id, entry.Card with { Phones = [.. entry.Card.Phones, new ContactPhone("+1 555 0199", ContactPhoneKind.Home)] }, Token);
        await _f.SyncAsync();

        FakeRestRequest update = Assert.Single(_server.Requests, request => request.Method == "PATCH");
        Assert.Equal("phoneNumbers", update.Query["updatePersonFields"]);
        JsonObject body = update.Json!;
        Assert.Null(body["emailAddresses"]);
        Assert.NotNull(body["etag"]);
        Assert.Equal("workMobile", body["phoneNumbers"]![0]!["type"]!.GetValue<string>());
        Assert.Null(body["phoneNumbers"]![0]!["formattedType"]);
        Assert.Equal("home", body["phoneNumbers"]![1]!["type"]!.GetValue<string>());

        JsonObject stored = _server.Person(alice);
        Assert.Equal("Pilot", stored["occupations"]![0]!["value"]!.GetValue<string>());
        Assert.Equal("alice@example.com", stored["emailAddresses"]![0]!["value"]!.GetValue<string>());
        Assert.False((await _f.ContactAsync("Alice")).HasPendingChanges);
    }

    [Fact]
    public async Task A_version_conflict_is_resolved_by_reapplying_the_change_on_the_server_version()
    {
        string alice = _server.AddPerson(Person("Alice", "alice@example.com"));
        await _f.EnableAsync(ContactsScope);
        await _f.SyncAsync();
        ContactEntry entry = await _f.ContactAsync("Alice");
        _server.ChangePerson(alice, new JsonObject { ["biographies"] = new JsonArray(new JsonObject { ["value"] = "Changed elsewhere", ["contentType"] = "TEXT_PLAIN" }) });

        await _f.Book.UpdateContactAsync(entry.Id, entry.Card with { JobTitle = "Engineer" }, Token);
        await _f.SyncAsync();

        Assert.Equal(2, _server.Requests.Count(request => request.Method == "PATCH"));
        JsonObject stored = _server.Person(alice);
        Assert.Equal("Changed elsewhere", stored["biographies"]![0]!["value"]!.GetValue<string>());
        Assert.Equal("Engineer", stored["organizations"]![0]!["title"]!.GetValue<string>());
        ContactEntry merged = await _f.ContactAsync("Alice");
        Assert.Equal("Changed elsewhere", merged.Card.Note);
        Assert.Equal("Engineer", merged.Card.JobTitle);
    }

    [Fact]
    public async Task Deleting_a_contact_sends_deleteContact()
    {
        string alice = _server.AddPerson(Person("Alice", "alice@example.com"));
        await _f.EnableAsync(ContactsScope);
        await _f.SyncAsync();

        Assert.True(await _f.Book.DeleteContactAsync((await _f.ContactAsync("Alice")).Id, Token));
        await _f.SyncAsync();

        Assert.Contains(_server.Requests, request => request.Method == "DELETE" && request.Path.EndsWith(alice + ":deleteContact", StringComparison.Ordinal));
        Assert.Empty(await _f.ContactsAsync());
        Assert.Equal(0, _f.Count("SELECT count(*) FROM contact_change"));
    }

    [Fact]
    public async Task Groups_are_created_renamed_given_and_relieved_of_members_and_deleted_on_the_server()
    {
        string alice = _server.AddPerson(Person("Alice", "alice@example.com"));
        string bob = _server.AddPerson(Person("Bob", "bob@example.com"));
        await _f.EnableAsync(ContactsScope);
        await _f.SyncAsync();
        AddressBook book = Assert.Single(await _f.BooksAsync());
        ContactEntry aliceEntry = await _f.ContactAsync("Alice");
        ContactEntry bobEntry = await _f.ContactAsync("Bob");

        ContactGroup group = await _f.Book.CreateGroupAsync(book.Id, "Team", Token);
        await _f.Book.AddToGroupAsync(group.Id, [aliceEntry.Id], Token);
        await _f.SyncAsync();
        string remote = _f.Storage.Connection.ExecuteScalar<string>("SELECT remote_id FROM contact_group")!;
        Assert.Equal([alice], _server.Members(remote));

        await _f.Book.RenameGroupAsync(group.Id, "Core team", Token);
        await _f.Book.AddToGroupAsync(group.Id, [bobEntry.Id], Token);
        await _f.Book.RemoveFromGroupAsync(group.Id, [aliceEntry.Id], Token);
        await _f.SyncAsync();
        Assert.Equal("Core team", _server.Group(remote)!["name"]!.GetValue<string>());
        Assert.Equal([bob], _server.Members(remote));
        ContactGroup renamed = Assert.Single(await _f.Book.ListGroupsAsync(book.Id, Token));
        Assert.Equal("Core team", renamed.Name);
        Assert.Equal(1, renamed.MemberCount);

        Assert.True(await _f.Book.DeleteGroupAsync(group.Id, Token));
        await _f.SyncAsync();
        Assert.Null(_server.Group(remote));
        Assert.Contains(_server.Requests, request => request.Method == "DELETE" && request.Query.GetValueOrDefault("deleteContacts") == "false");
        Assert.Empty(await _f.Book.ListGroupsAsync(book.Id, Token));
        Assert.Equal(2, (await _f.ContactsAsync()).Count);
    }

    [Fact]
    public async Task A_rejected_token_is_discarded_and_the_same_request_is_sent_once_more_with_a_new_token()
    {
        _server.AddPerson(Person("Alice", "alice@example.com"));
        await _f.EnableAsync(ContactsScope);
        string first = _f.FakeTokens.Current;
        _server.AcceptedTokens.Clear();
        _server.AcceptedTokens.Add("token-2");

        await _f.SyncAsync();

        Assert.Equal([first], _f.FakeTokens.Rejected);
        Assert.Single(await _f.ContactsAsync());
    }

    [Fact]
    public async Task A_token_rejected_twice_leaves_the_round_to_the_credential_retry_rule()
    {
        await _f.EnableAsync(ContactsScope);
        _server.AcceptedTokens.Clear();

        ContactSyncStatus status = await _f.RoundAsync();

        Assert.Equal(ContactSyncState.Retrying, status.State);
        Assert.Equal(ContactSyncFailure.CredentialRejected, status.Failure);
        Assert.Equal(CloudContactsFixture.Start.AddSeconds(30), status.NextAttemptAt);
        Assert.Equal(2, _f.FakeTokens.Rejected.Count);
    }

    [Fact]
    public async Task Throttling_waits_for_retry_after()
    {
        await _f.EnableAsync(ContactsScope);
        _server.Server.Inject(request => request.Path.EndsWith("/connections", StringComparison.Ordinal), new FakeRestResponse(429) { Headers = [("Retry-After", "120")] });

        ContactSyncStatus status = await _f.RoundAsync();

        Assert.Equal(ContactSyncState.Retrying, status.State);
        Assert.Equal(ContactSyncFailure.ServerUnavailable, status.Failure);
        Assert.Equal(CloudContactsFixture.Start.AddSeconds(120), status.NextAttemptAt);
    }

    [Fact]
    public async Task Enabling_without_the_contacts_scope_fails_as_not_granted_without_contacting_the_server()
    {
        ContactSyncEnableResult result = await _f.Sync.EnableAsync(CloudContactsFixture.Account, new ContactSyncEnableRequest(), Token);

        Assert.Equal(ContactSyncEnableOutcome.Failed, result.Outcome);
        Assert.Equal(ContactSyncFailure.ScopeNotGranted, result.Failure);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task A_scope_withdrawn_on_the_server_side_is_reported_as_not_granted()
    {
        await _f.EnableAsync(ContactsScope);
        _f.FakeTokens.Failure = new MailErrorException(new MailError(MailErrorReason.ScopeNotGranted, "scope-missing"));

        ContactSyncStatus status = await _f.RoundAsync();

        Assert.Equal(ContactSyncState.Failed, status.State);
        Assert.Equal(ContactSyncFailure.ScopeNotGranted, status.Failure);
        Assert.Null(status.NextAttemptAt);
    }

    [Fact]
    public void The_person_json_round_trips_every_field_of_a_contact()
    {
        var card = new ContactCard
        {
            DisplayName = "Dr. Alice Chen Jr.",
            Name = new ContactName { Prefix = "Dr.", Given = "Alice", Middle = "M", Family = "Chen", Suffix = "Jr." },
            Nickname = "Al",
            Emails = [new ContactEmail("alice@example.com", ContactEmailKind.Work), new ContactEmail("alice@example.org", ContactEmailKind.Home)],
            Phones = [new ContactPhone("1", ContactPhoneKind.Mobile), new ContactPhone("2", ContactPhoneKind.Fax), new ContactPhone("3", ContactPhoneKind.Pager)],
            Addresses = [new ContactPostalAddress { Street = "1 Main St\nFloor 2", City = "Springfield", Region = "IL", PostalCode = "62701", Country = "USA", Kind = ContactAddressKind.Work }],
            Urls = ["https://example.com/alice"],
            Organization = "Example Corp",
            Department = "R&D",
            JobTitle = "Engineer",
            Birthday = new ContactBirthday(1990, 4, 1),
            Note = "Line 1\nLine 2",
        };
        var provider = new GoogleContactsProvider(new HttpClient(), new FakeAccessTokens(), TimeProvider.System, NullLogger<GoogleContactsProvider>.Instance, _server.ApiBase);
        JsonObject person = GooglePersonJson.Create(card);
        person["resourceName"] = "people/c1";

        ParsedRemoteItem parsed = provider.Parse("people/c1", person.ToJsonString());

        Assert.Equal(card.Normalize(), parsed.Card);
        Assert.Equal("people/c1", parsed.Uid);
        Assert.False(provider.Parse("people/c2", "not json").Readable);
    }

    private static JsonObject Person(string name, string email) => new()
    {
        ["names"] = new JsonArray(new JsonObject { ["givenName"] = name, ["unstructuredName"] = name, ["displayName"] = name }),
        ["emailAddresses"] = new JsonArray(new JsonObject { ["value"] = email, ["type"] = "work" }),
    };

    private async Task AddMemberAsync(string group, string person)
    {
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_server.ApiBase, group + "/members:modify"))
        {
            Content = new StringContent(new JsonObject { ["resourceNamesToAdd"] = new JsonArray(person) }.ToJsonString()),
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _f.FakeTokens.Current);
        using HttpResponseMessage response = await http.SendAsync(request, Token);
        response.EnsureSuccessStatusCode();
    }
}
