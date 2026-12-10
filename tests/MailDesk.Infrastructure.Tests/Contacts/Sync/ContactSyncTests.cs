using Dapper;
using MailDesk.Core.Contacts;
using MailDesk.Infrastructure.Contacts.Sync;
using MailDesk.Infrastructure.Contacts.VCard;

namespace MailDesk.Infrastructure.Tests.Contacts.Sync;

/// <summary>
/// 同步協調以假的供應者：開啟與關閉、初次與增量拉取、送出新增修改刪除（只送改變的欄位）、伺服器版本加上待送出變更的投影、
/// 依建立順序送出、版本衝突時在新版本上重新套用意圖、對象已在伺服器刪除與被拒絕的處理、通訊錄消失與變為唯讀、
/// 中斷後重送新增不會重複。
/// </summary>
public sealed class ContactSyncTests : IAsyncLifetime
{
    private readonly ContactSyncFixture _f = new();

    private static CancellationToken Token => ContactSyncFixture.Token;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _f.DisposeAsync();

    [Fact]
    public async Task Enabling_creates_the_address_books_and_the_first_round_pulls_every_card()
    {
        FakeCollection work = _f.Server.AddCollection("work", "Work");
        FakeCollection family = _f.Server.AddCollection("family", "Family");
        _f.Server.Put(work, "a.vcf", ContactSyncFixture.Card("a", "Alice", "alice@example.com"));
        _f.Server.Put(work, "b.vcf", ContactSyncFixture.Card("b", "Bob", "bob@example.com"));
        _f.Server.Put(family, "c.vcf", ContactSyncFixture.Card("c", "Carol", "carol@example.com"));

        await _f.EnableAsync();
        ContactSyncStatus status = await _f.RoundAsync();

        Assert.Equal(ContactSyncState.Synced, status.State);
        Assert.Equal(ContactSyncFixture.Start, status.LastCompletedAt);
        Assert.Equal(ContactSyncFixture.Start + ContactSyncLimits.Interval, status.NextAttemptAt);
        IReadOnlyList<AddressBook> books = await _f.Book.ListAddressBooksAsync(Token);
        Assert.Equal(["", "Family", "Work"], books.Select(book => book.Name));
        Assert.Equal(AddressBookSource.CardDav, books[1].Source);
        Assert.Equal(ContactSyncFixture.Account, books[1].Account);
        Assert.Equal(["Alice", "Bob"], (await _f.Book.ListContactsAsync(new ContactQuery { AddressBook = books[2].Id }, Token)).Select(entry => entry.Card.DisplayName));
        ContactSyncSettings settings = (await _f.Sync.GetSettingsAsync(ContactSyncFixture.Account, Token))!;
        Assert.True(settings.Enabled);
        Assert.Equal(new Uri(FakeAddressBookServer.Base), settings.ServiceUrl);
    }

    [Fact]
    public async Task A_failed_discovery_keeps_sync_off_and_reports_the_reason_or_the_host_to_confirm()
    {
        _f.Server.DiscoveryFailure = new ContactSyncException(ContactSyncFailure.HostConfirmationRequired) { Host = "dav.example.net" };

        ContactSyncEnableResult confirm = await _f.Sync.EnableAsync(ContactSyncFixture.Account, new ContactSyncEnableRequest(), Token);
        _f.Server.DiscoveryFailure = new ContactSyncException(ContactSyncFailure.CredentialRejected);
        ContactSyncEnableResult rejected = await _f.Sync.EnableAsync(ContactSyncFixture.Account, new ContactSyncEnableRequest(), Token);

        Assert.Equal((ContactSyncEnableOutcome.HostConfirmationRequired, "dav.example.net"), (confirm.Outcome, confirm.Host));
        Assert.Equal((ContactSyncEnableOutcome.Failed, ContactSyncFailure.CredentialRejected), (rejected.Outcome, rejected.Failure));
        Assert.False((await _f.Sync.GetSettingsAsync(ContactSyncFixture.Account, Token))!.Enabled);
        Assert.Single(await _f.Book.ListAddressBooksAsync(Token));
    }

    [Fact]
    public async Task Turning_sync_on_while_the_restored_profile_is_paused_reports_the_pause_and_does_not_discover()
    {
        _f.Server.AddCollection("work", "Work");
        _f.Hold.Hold();

        // 探索若被執行，這個失敗會成為結果
        _f.Server.DiscoveryFailure = new ContactSyncException(ContactSyncFailure.Unreachable);
        ContactSyncEnableResult held = await _f.Sync.EnableAsync(ContactSyncFixture.Account, new ContactSyncEnableRequest { Url = new Uri("https://dav.example.com/") }, Token);

        Assert.Equal((ContactSyncEnableOutcome.PausedAfterRestore, ContactSyncFailure.None), (held.Outcome, held.Failure));
        ContactSyncSettings settings = (await _f.Sync.GetSettingsAsync(ContactSyncFixture.Account, Token))!;
        Assert.False(settings.Enabled);
        Assert.Null(settings.UserUrl);
        Assert.Single(await _f.Book.ListAddressBooksAsync(Token));
        Assert.Equal(0, _f.Server.Sessions);

        _f.Server.DiscoveryFailure = null;
        await _f.Hold.ReleaseAsync(Token);
        await _f.EnableAsync();
        Assert.Equal(2, (await _f.Book.ListAddressBooksAsync(Token)).Count);
    }

    [Fact]
    public async Task Changes_on_the_server_are_pulled_incrementally()
    {
        FakeCollection work = _f.Server.AddCollection("work", "Work");
        string alice = _f.Server.Put(work, "a.vcf", ContactSyncFixture.Card("a", "Alice", "alice@example.com"));
        string bob = _f.Server.Put(work, "b.vcf", ContactSyncFixture.Card("b", "Bob", "bob@example.com"));
        await _f.EnableAsync();
        await _f.RoundAsync();

        _f.Server.Put(work, "a.vcf", ContactSyncFixture.Card("a", "Alice Chen", "alice@example.com"));
        work.Items.Remove(bob);
        _f.Server.Put(work, "c.vcf", ContactSyncFixture.Card("c", "Carol", "carol@example.com"));
        await _f.RoundAsync();

        Assert.Equal(["Alice Chen", "Carol"], (await _f.Book.ListContactsAsync(ContactQuery.All, Token)).Select(entry => entry.Card.DisplayName));
        Assert.Equal(_f.Server.Item(alice).ETag, _f.Storage.Connection.ExecuteScalar<string>("SELECT etag FROM contact WHERE remote_id = '" + alice + "'"));
    }

    [Fact]
    public async Task Local_creates_updates_and_deletes_are_sent_with_only_the_changed_fields_and_unknown_properties_survive()
    {
        FakeCollection work = _f.Server.AddCollection("work", "Work");
        string alice = _f.Server.Put(work, "a.vcf", ContactSyncFixture.Card("a", "Alice", "alice@example.com"));
        string bob = _f.Server.Put(work, "b.vcf", ContactSyncFixture.Card("b", "Bob", "bob@example.com"));
        await _f.EnableAsync();
        await _f.RoundAsync();
        AddressBook book = await _f.BookAsync("Work");

        ContactEntry created = await _f.Book.CreateContactAsync(book.Id, new ContactCard { DisplayName = "Dan", Emails = [new ContactEmail("dan@example.com")] }, Token);
        ContactEntry entry = await _f.ContactAsync("Alice");
        await _f.Book.UpdateContactAsync(entry.Id, entry.Card with { JobTitle = "Engineer" }, Token);
        await _f.Book.DeleteContactAsync((await _f.ContactAsync("Bob")).Id, Token);
        Assert.True((await _f.Book.GetContactAsync(created.Id, Token))!.HasPendingChanges);
        ContactSyncStatus status = await _f.RoundAsync();

        Assert.Equal(0, status.PendingChanges);
        Assert.Equal(0, _f.Count("SELECT count(*) FROM contact_change"));
        UpdateContactIntent update = Assert.Single(_f.Server.Applied.OfType<UpdateContactIntent>());
        Assert.Equal(ContactCardFields.JobTitle, update.Before.ChangedFields(update.After));
        string aliceCard = _f.Server.Item(alice).Content;
        Assert.Contains("TITLE:Engineer\r\n", aliceCard, StringComparison.Ordinal);
        Assert.Contains("X-UNKNOWN;FOO=bar:keep me\r\n", aliceCard, StringComparison.Ordinal);
        Assert.DoesNotContain(bob, work.Items.Keys);
        CreateContactIntent create = Assert.Single(_f.Server.Applied.OfType<CreateContactIntent>());
        string danId = work.Id + create.ClientKey + ".vcf";
        Assert.Contains("FN:Dan\r\n", _f.Server.Item(danId).Content, StringComparison.Ordinal);
        ContactEntry dan = (await _f.Book.GetContactAsync(created.Id, Token))!;
        Assert.False(dan.HasPendingChanges);
        Assert.Equal(danId, _f.Storage.Connection.ExecuteScalar<string>($"SELECT remote_id FROM contact WHERE id = {created.Id.Value}"));
    }

    [Fact]
    public async Task The_display_is_the_new_server_version_plus_the_unsent_change()
    {
        FakeCollection work = _f.Server.AddCollection("work", "Work");
        _f.Server.Put(work, "a.vcf", ContactSyncFixture.Card("a", "Alice", "alice@example.com"));
        await _f.EnableAsync();
        await _f.RoundAsync();
        ContactEntry entry = await _f.ContactAsync("Alice");
        await _f.Book.UpdateContactAsync(entry.Id, entry.Card with { JobTitle = "Engineer" }, Token);

        // 其他用戶端改了公司；本機的修改這一輪一直衝突而留著，伺服器的新版本寫入本機
        _f.Server.Put(work, "a.vcf", ContactSyncFixture.Card("a", "Alice", "alice@example.com", "ORG:Example Corp\r\n"));
        _f.Server.ForcedWrites.Enqueue(RemoteResult.Of(RemoteOutcome.VersionConflict));
        _f.Server.ForcedWrites.Enqueue(RemoteResult.Of(RemoteOutcome.VersionConflict));
        await _f.RoundAsync();

        ContactEntry projected = (await _f.Book.GetContactAsync(entry.Id, Token))!;
        Assert.Equal(("Example Corp", "Engineer"), (projected.Card.Organization, projected.Card.JobTitle));
        Assert.True(projected.HasPendingChanges);
    }

    [Fact]
    public async Task A_version_conflict_reapplies_the_intent_on_the_server_version_keeping_the_other_clients_fields()
    {
        FakeCollection work = _f.Server.AddCollection("work", "Work");
        string alice = _f.Server.Put(work, "a.vcf", ContactSyncFixture.Card("a", "Alice", "alice@example.com"));
        await _f.EnableAsync();
        await _f.RoundAsync();
        ContactEntry entry = await _f.ContactAsync("Alice");
        await _f.Book.UpdateContactAsync(entry.Id, entry.Card with { JobTitle = "Engineer", DisplayName = "Alice Local" }, Token);
        _f.Server.Put(work, "a.vcf", ContactSyncFixture.Card("a", "Alice Server", "alice@example.com", "ORG:Example Corp\r\nNOTE:from the other client\r\n"));

        await _f.RoundAsync();

        string card = _f.Server.Item(alice).Content;
        Assert.Contains("FN:Alice Local\r\n", card, StringComparison.Ordinal);
        Assert.Contains("TITLE:Engineer\r\n", card, StringComparison.Ordinal);
        Assert.Contains("ORG:Example Corp", card, StringComparison.Ordinal);
        Assert.Contains("NOTE:from the other client\r\n", card, StringComparison.Ordinal);
        Assert.Equal(2, _f.Server.Applied.Count);
        ContactEntry synced = (await _f.Book.GetContactAsync(entry.Id, Token))!;
        Assert.Equal(("Alice Local", "Example Corp", "Engineer"), (synced.Card.DisplayName, synced.Card.Organization, synced.Card.JobTitle));
        Assert.False(synced.HasPendingChanges);
    }

    [Fact]
    public async Task Five_rounds_of_conflicts_put_the_change_up_for_attention_and_retry_or_discard_resolve_it()
    {
        FakeCollection work = _f.Server.AddCollection("work", "Work");
        _f.Server.Put(work, "a.vcf", ContactSyncFixture.Card("a", "Alice", "alice@example.com"));
        await _f.EnableAsync();
        await _f.RoundAsync();
        ContactEntry entry = await _f.ContactAsync("Alice");
        await _f.Book.UpdateContactAsync(entry.Id, entry.Card with { JobTitle = "Engineer" }, Token);

        for (int round = 0; round < ContactSyncLimits.ConflictRoundsBeforeAttention; round++)
        {
            _f.Server.ForcedWrites.Enqueue(RemoteResult.Of(RemoteOutcome.VersionConflict));
            _f.Server.ForcedWrites.Enqueue(RemoteResult.Of(RemoteOutcome.VersionConflict));
            await _f.RoundAsync();
        }

        ContactChangeProblem problem = Assert.Single(await _f.Sync.GetProblemsAsync(Token));
        Assert.Equal((ContactChangeProblemKind.Conflict, "Alice", entry.Id), (problem.Kind, problem.Title, problem.Contact));
        Assert.Equal("Engineer", (await _f.Book.GetContactAsync(entry.Id, Token))!.Card.JobTitle);
        int applied = _f.Server.Applied.Count;
        await _f.RoundAsync();
        Assert.Equal(applied, _f.Server.Applied.Count);

        Assert.True(await _f.Sync.RetryAsync(problem.Id, Token));
        _f.Server.ForcedWrites.Enqueue(RemoteResult.Of(RemoteOutcome.VersionConflict));
        _f.Server.ForcedWrites.Enqueue(RemoteResult.Of(RemoteOutcome.VersionConflict));
        await _f.RoundAsync();
        Assert.Empty(await _f.Sync.GetProblemsAsync(Token));

        for (int round = 1; round < ContactSyncLimits.ConflictRoundsBeforeAttention; round++)
        {
            _f.Server.ForcedWrites.Enqueue(RemoteResult.Of(RemoteOutcome.VersionConflict));
            _f.Server.ForcedWrites.Enqueue(RemoteResult.Of(RemoteOutcome.VersionConflict));
            await _f.RoundAsync();
        }

        ContactChangeProblem again = Assert.Single(await _f.Sync.GetProblemsAsync(Token));
        Assert.True(await _f.Sync.DiscardAsync(again.Id, Token));
        ContactEntry reverted = (await _f.Book.GetContactAsync(entry.Id, Token))!;
        Assert.Equal(string.Empty, reverted.Card.JobTitle);
        Assert.False(reverted.HasPendingChanges);
    }

    [Fact]
    public async Task A_contact_deleted_on_the_server_drops_the_local_edit_for_attention_and_can_be_recreated_on_this_computer()
    {
        FakeCollection work = _f.Server.AddCollection("work", "Work");
        string alice = _f.Server.Put(work, "a.vcf", ContactSyncFixture.Card("a", "Alice", "alice@example.com"));
        string bob = _f.Server.Put(work, "b.vcf", ContactSyncFixture.Card("b", "Bob", "bob@example.com"));
        await _f.EnableAsync();
        await _f.RoundAsync();
        ContactEntry aliceEntry = await _f.ContactAsync("Alice");
        ContactEntry bobEntry = await _f.ContactAsync("Bob");
        await _f.Book.UpdateContactAsync(aliceEntry.Id, aliceEntry.Card with { JobTitle = "Engineer" }, Token);
        await _f.Book.UpdateContactAsync(bobEntry.Id, bobEntry.Card with { JobTitle = "Designer" }, Token);
        work.Items.Remove(alice);

        // Alice 在送出時發現（404）；Bob 的修改因為需要處理而不送出，在拉取時發現（伺服器的變更中消失）
        work.Items.Remove(bob);
        _f.Storage.Connection.Execute($"UPDATE contact_change SET state = 'attention', attention_reason = 'conflict' WHERE contact_id = {bobEntry.Id.Value}");
        await _f.RoundAsync();

        IReadOnlyList<ContactChangeProblem> problems = await _f.Sync.GetProblemsAsync(Token);
        Assert.Equal(2, problems.Count);
        Assert.All(problems, problem => Assert.Equal(ContactChangeProblemKind.DeletedOnServer, problem.Kind));
        Assert.All(problems, problem => Assert.True(problem.CanRecreate));
        Assert.Empty(await _f.Book.ListContactsAsync(new ContactQuery { AddressBook = (await _f.BookAsync("Work")).Id }, Token));

        ContactChangeProblem aliceProblem = problems.Single(problem => problem.Title == "Alice");
        ContactId recreated = (await _f.Sync.RecreateOnThisComputerAsync(aliceProblem.Id, Token))!.Value;
        ContactEntry local = (await _f.Book.GetContactAsync(recreated, Token))!;
        Assert.Equal((AddressBookId.ThisComputer, "Engineer", "alice@example.com"), (local.AddressBook, local.Card.JobTitle, local.PrimaryAddress));
        Assert.Single(await _f.Sync.GetProblemsAsync(Token));
    }

    [Fact]
    public async Task A_rejected_change_is_dropped_and_the_display_returns_to_the_server_version()
    {
        FakeCollection work = _f.Server.AddCollection("work", "Work");
        _f.Server.Put(work, "a.vcf", ContactSyncFixture.Card("a", "Alice", "alice@example.com"));
        await _f.EnableAsync();
        await _f.RoundAsync();
        ContactEntry entry = await _f.ContactAsync("Alice");
        await _f.Book.UpdateContactAsync(entry.Id, entry.Card with { JobTitle = "Engineer" }, Token);
        ContactEntry created = await _f.Book.CreateContactAsync(entry.AddressBook, new ContactCard { DisplayName = "Uid Clash" }, Token);
        _f.Server.ForcedWrites.Enqueue(new RemoteResult(RemoteOutcome.Rejected) { StatusCode = 403 });
        _f.Server.ForcedWrites.Enqueue(new RemoteResult(RemoteOutcome.Rejected) { StatusCode = 409, Condition = "no-uid-conflict" });

        await _f.RoundAsync();

        Assert.Equal(string.Empty, (await _f.Book.GetContactAsync(entry.Id, Token))!.Card.JobTitle);
        Assert.Null(await _f.Book.GetContactAsync(created.Id, Token));
        IReadOnlyList<ContactChangeProblem> problems = await _f.Sync.GetProblemsAsync(Token);
        Assert.Equal(
            new (ContactChangeProblemKind, string, int?, string?)[] { (ContactChangeProblemKind.Rejected, "Uid Clash", 409, "no-uid-conflict"), (ContactChangeProblemKind.Rejected, "Alice", 403, null) },
            problems.Select(problem => (problem.Kind, problem.Title, problem.StatusCode, problem.Condition)));
        Assert.True(await _f.Sync.DiscardAsync(problems[0].Id, Token));
        Assert.Single(await _f.Sync.GetProblemsAsync(Token));
    }

    [Fact]
    public async Task Changes_are_sent_in_creation_order_and_a_failure_keeps_the_rest_for_the_next_round()
    {
        FakeCollection work = _f.Server.AddCollection("work", "Work");
        await _f.EnableAsync();
        await _f.RoundAsync();
        AddressBook book = await _f.BookAsync("Work");
        foreach (string name in new[] { "One", "Two", "Three" })
        {
            await _f.Book.CreateContactAsync(book.Id, new ContactCard { DisplayName = name }, Token);
        }

        // 第一筆被中斷（例如逾時，伺服器可能已收到），這一輪停止；下一輪以同一個穩定識別重送
        _f.Server.ForcedWrites.Enqueue(new RemoteResult(RemoteOutcome.Transient) { Failure = ContactSyncFailure.Unreachable });
        ContactSyncStatus failed = await _f.RoundAsync();
        ContactSyncStatus done = await _f.RoundAsync();

        Assert.Equal((ContactSyncState.Retrying, ContactSyncFailure.Unreachable, 3), (failed.State, failed.Failure, failed.PendingChanges));
        Assert.Equal(["One", "One", "Two", "Three"], _f.Server.Applied.OfType<CreateContactIntent>().Select(create => create.Card.DisplayName));
        CreateContactIntent[] creates = [.. _f.Server.Applied.OfType<CreateContactIntent>()];
        Assert.Equal(creates[0].ClientKey, creates[1].ClientKey);
        Assert.Equal(ContactSyncState.Synced, done.State);
        Assert.Equal(3, work.Items.Count);
    }

    [Fact]
    public async Task A_create_whose_response_was_lost_is_recognised_by_its_uid_instead_of_being_duplicated()
    {
        FakeCollection work = _f.Server.AddCollection("work", "Work");
        await _f.EnableAsync();
        await _f.RoundAsync();
        AddressBook book = await _f.BookAsync("Work");
        ContactEntry created = await _f.Book.CreateContactAsync(book.Id, new ContactCard { DisplayName = "Once" }, Token);
        string key = _f.Storage.Connection.ExecuteScalar<string>($"SELECT uid FROM contact WHERE id = {created.Id.Value}")!;

        // 上一次執行送出之後當機：伺服器已有這張卡片，本機的變更還在送出中
        _f.Server.Put(work, key + ".vcf", VCardContacts.Create(new ContactCard { DisplayName = "Once" }, VCardVersion.Version30, buffer => Guid.Parse(key).TryWriteBytes(buffer, bigEndian: true, out _)).ToText());
        _f.Storage.Connection.Execute("UPDATE contact_change SET state = 'sending'");
        await _f.RoundAsync();

        Assert.Single(work.Items);
        Assert.Single(await _f.Book.ListContactsAsync(new ContactQuery { AddressBook = book.Id }, Token));
        Assert.Equal(0, _f.Count("SELECT count(*) FROM contact_change"));
    }

    [Fact]
    public async Task Groups_of_both_forms_are_read_and_member_changes_are_sent_to_the_group_card()
    {
        FakeCollection work = _f.Server.AddCollection("work", "Work");
        FakeCollection modern = _f.Server.AddCollection("modern", "Modern");
        modern.Version = "4.0";
        _f.Server.Put(work, "a.vcf", ContactSyncFixture.Card("aaaaaaaa-0000-4000-8000-000000000001", "Alice", "alice@example.com"));
        _f.Server.Put(work, "b.vcf", ContactSyncFixture.Card("aaaaaaaa-0000-4000-8000-000000000002", "Bob", "bob@example.com"));
        string team = _f.Server.Put(work, "g.vcf", ContactSyncFixture.AppleGroup("group-1", "Team", "aaaaaaaa-0000-4000-8000-000000000001", "ffffffff-0000-4000-8000-00000000ffff"));
        _f.Server.Put(modern, "c.vcf", ContactSyncFixture.Card("cccccccc-0000-4000-8000-000000000003", "Carol", "carol@example.com"));
        _f.Server.Put(modern, "k.vcf", ContactSyncFixture.KindGroup("group-2", "Friends", "cccccccc-0000-4000-8000-000000000003"));
        await _f.EnableAsync();
        await _f.RoundAsync();

        IReadOnlyList<ContactGroup> groups = await _f.Book.ListGroupsAsync(null, Token);
        Assert.Equal([("Friends", 1), ("Team", 1)], groups.Select(group => (group.Name, group.MemberCount)));
        ContactGroup teamGroup = groups.Single(group => group.Name == "Team");
        Assert.Equal(ContactGroupForm.AddressBookServer, (await _f.BookAsync("Work")).Capabilities.Groups);
        Assert.Equal(["Alice"], (await _f.Book.ListContactsAsync(new ContactQuery { Group = teamGroup.Id }, Token)).Select(entry => entry.Card.DisplayName));

        await _f.Book.AddToGroupAsync(teamGroup.Id, [(await _f.ContactAsync("Bob")).Id], Token);
        await _f.Book.RemoveFromGroupAsync(teamGroup.Id, [(await _f.ContactAsync("Alice")).Id], Token);
        await _f.RoundAsync();

        ChangeGroupMembersIntent members = Assert.Single(_f.Server.Applied.OfType<ChangeGroupMembersIntent>());
        Assert.Equal(["aaaaaaaa-0000-4000-8000-000000000002"], members.Add);
        Assert.Equal(["aaaaaaaa-0000-4000-8000-000000000001"], members.Remove);
        VCardContact card = VCardContacts.Read(VCardDocument.Parse(_f.Server.Item(team).Content).Document!);
        Assert.Equal(["ffffffff-0000-4000-8000-00000000ffff", "aaaaaaaa-0000-4000-8000-000000000002"], card.MemberUids);
        Assert.Equal(["Bob"], (await _f.Book.ListContactsAsync(new ContactQuery { Group = teamGroup.Id }, Token)).Select(entry => entry.Card.DisplayName));
    }

    [Fact]
    public async Task A_new_group_and_a_rename_are_written_as_group_cards_of_the_address_books_form()
    {
        FakeCollection work = _f.Server.AddCollection("work", "Work");
        _f.Server.Put(work, "a.vcf", ContactSyncFixture.Card("aaaaaaaa-0000-4000-8000-000000000001", "Alice", "alice@example.com"));
        await _f.EnableAsync();
        await _f.RoundAsync();
        AddressBook book = await _f.BookAsync("Work");

        ContactGroup group = await _f.Book.CreateGroupAsync(book.Id, "Team", Token);
        await _f.Book.AddToGroupAsync(group.Id, [(await _f.ContactAsync("Alice")).Id], Token);
        await Assert.ThrowsAsync<ContactWriteException>(() => _f.Book.CreateGroupAsync(book.Id, "team", Token));
        await _f.RoundAsync();
        await _f.Book.RenameGroupAsync(group.Id, "Core Team", Token);
        await _f.RoundAsync();

        CreateGroupIntent create = Assert.Single(_f.Server.Applied.OfType<CreateGroupIntent>());
        Assert.Equal("Team", create.Name);
        Assert.Equal(["aaaaaaaa-0000-4000-8000-000000000001"], create.MemberUids);
        Assert.Single(_f.Server.Applied.OfType<RenameGroupIntent>());
        VCardContact card = VCardContacts.Read(VCardDocument.Parse(work.Items.Values.Single(item => item.Content.Contains("X-ADDRESSBOOKSERVER-KIND", StringComparison.Ordinal)).Content).Document!);
        Assert.Equal((VCardGroupForm.AddressBookServer, "Core Team"), (card.GroupForm, card.Card.DisplayName));
        Assert.Equal(("Core Team", 1), (await _f.Book.ListGroupsAsync(book.Id, Token)).Select(g => (g.Name, g.MemberCount)).Single());
    }

    [Fact]
    public async Task An_address_book_that_disappears_is_removed_with_its_unsent_changes_reported_in_the_status()
    {
        FakeCollection work = _f.Server.AddCollection("work", "Work");
        _f.Server.AddCollection("family", "Family");
        _f.Server.Put(work, "a.vcf", ContactSyncFixture.Card("a", "Alice", "alice@example.com"));
        await _f.EnableAsync();
        await _f.RoundAsync();
        ContactEntry entry = await _f.ContactAsync("Alice");
        await _f.Book.UpdateContactAsync(entry.Id, entry.Card with { JobTitle = "Engineer" }, Token);
        _f.Server.Collections.Remove(work.Id);

        ContactSyncStatus status = await _f.RoundAsync();

        RemovedAddressBook removed = Assert.Single(status.RemovedAddressBooks);
        Assert.Equal(("Work", 1), (removed.Name, removed.DiscardedChanges));
        Assert.Equal(["", "Family"], (await _f.Book.ListAddressBooksAsync(Token)).Select(book => book.Name));
        Assert.Equal(0, _f.Count("SELECT count(*) FROM contact WHERE address_book_id <> 1"));
        _f.Sync.AcknowledgeRemovedAddressBooks(ContactSyncFixture.Account);
        Assert.Empty(_f.Sync.StatusOf(ContactSyncFixture.Account)!.RemovedAddressBooks);
    }

    [Fact]
    public async Task An_address_book_that_became_read_only_rejects_its_unsent_changes_and_refuses_new_ones()
    {
        FakeCollection work = _f.Server.AddCollection("work", "Work");
        _f.Server.Put(work, "a.vcf", ContactSyncFixture.Card("a", "Alice", "alice@example.com"));
        await _f.EnableAsync();
        await _f.RoundAsync();
        ContactEntry entry = await _f.ContactAsync("Alice");
        await _f.Book.UpdateContactAsync(entry.Id, entry.Card with { JobTitle = "Engineer" }, Token);
        work.ReadOnly = true;

        await _f.RoundAsync();

        Assert.Empty(_f.Server.Applied);
        Assert.Equal(ContactChangeProblemKind.Rejected, Assert.Single(await _f.Sync.GetProblemsAsync(Token)).Kind);
        ContactEntry reverted = (await _f.Book.GetContactAsync(entry.Id, Token))!;
        Assert.Equal((string.Empty, ContactReadOnlyReason.AddressBookReadOnly), (reverted.Card.JobTitle, reverted.ReadOnly));
        ContactWriteException refused = await Assert.ThrowsAsync<ContactWriteException>(() => _f.Book.UpdateContactAsync(entry.Id, entry.Card with { Note = "x" }, Token));
        Assert.Equal(ContactWriteRejection.AddressBookReadOnly, refused.Reason);
    }

    [Fact]
    public async Task Disabling_deletes_the_address_books_contacts_groups_and_changes_of_the_account_in_one_go()
    {
        FakeCollection work = _f.Server.AddCollection("work", "Work");
        _f.Server.Put(work, "a.vcf", ContactSyncFixture.Card("aaaaaaaa-0000-4000-8000-000000000001", "Alice", "alice@example.com"));
        _f.Server.Put(work, "g.vcf", ContactSyncFixture.AppleGroup("group-1", "Team", "aaaaaaaa-0000-4000-8000-000000000001"));
        await _f.EnableAsync();
        await _f.RoundAsync();
        await _f.Book.CreateContactAsync(AddressBookId.ThisComputer, new ContactCard { Emails = [new ContactEmail("local@example.com")] }, Token);
        ContactEntry entry = await _f.ContactAsync("Alice");
        await _f.Book.UpdateContactAsync(entry.Id, entry.Card with { JobTitle = "Engineer" }, Token);

        ContactSyncDisableImpact impact = await _f.Sync.GetDisableImpactAsync(ContactSyncFixture.Account, Token);
        await _f.Sync.DisableAsync(ContactSyncFixture.Account, Token);

        Assert.Equal(new ContactSyncDisableImpact(1, 1), impact);
        Assert.Equal((1, 1, 0, 0, 0), (_f.Count("SELECT count(*) FROM address_book"), _f.Count("SELECT count(*) FROM contact"), _f.Count("SELECT count(*) FROM contact_group"), _f.Count("SELECT count(*) FROM contact_group_member"), _f.Count("SELECT count(*) FROM contact_change")));
        Assert.False((await _f.Sync.GetSettingsAsync(ContactSyncFixture.Account, Token))!.Enabled);
        Assert.Equal(ContactSyncState.Off, (await _f.RoundAsync()).State);
    }

    [Fact]
    public async Task The_group_form_found_on_the_server_is_kept_by_later_rounds()
    {
        FakeCollection modern = _f.Server.AddCollection("modern", "Modern");
        modern.Version = "4.0";
        _f.Server.Put(modern, "g.vcf", ContactSyncFixture.AppleGroup("group-1", "Team"));
        await _f.EnableAsync();
        Assert.Equal(ContactGroupForm.VCardKind, (await _f.BookAsync("Modern")).Capabilities.Groups);

        await _f.RoundAsync();
        await _f.RoundAsync();

        Assert.Equal(ContactGroupForm.AddressBookServer, (await _f.BookAsync("Modern")).Capabilities.Groups);
    }

    [Fact]
    public async Task A_profile_whose_synced_address_books_were_left_out_of_a_backup_rediscovers_them_in_the_next_round()
    {
        FakeCollection work = _f.Server.AddCollection("work", "Work");
        _f.Server.Put(work, "a.vcf", ContactSyncFixture.Card("a", "Alice", "alice@example.com"));
        await _f.EnableAsync();
        await _f.RoundAsync();
        _f.Storage.Connection.Execute("DELETE FROM address_book WHERE source <> 'local'");

        ContactSyncStatus status = await _f.RoundAsync();

        Assert.Equal(ContactSyncState.Synced, status.State);
        Assert.Equal("Alice", (await _f.ContactAsync("Alice")).Card.DisplayName);
        Assert.Equal(["", "Work"], (await _f.Book.ListAddressBooksAsync(Token)).Select(book => book.Name));
    }

    [Fact]
    public async Task Granted_scopes_are_saved_in_the_contacts_section_without_touching_the_rest()
    {
        _f.Server.AddCollection("work", "Work");
        await _f.EnableAsync();

        Assert.True(await _f.Sync.SetGrantedScopesAsync(ContactSyncFixture.Account, ["scope-a", "scope-a", " ", "scope-b"], Token));

        ContactSyncSettings settings = (await _f.Sync.GetSettingsAsync(ContactSyncFixture.Account, Token))!;
        Assert.Equal(["scope-a", "scope-b"], settings.GrantedScopes);
        Assert.True(settings.Enabled);
        Assert.Equal(new Uri(FakeAddressBookServer.Base), settings.ServiceUrl);
        Assert.False(await _f.Sync.SetGrantedScopesAsync(new Core.Mailbox.AccountId(99), ["scope-a"], Token));
    }
}
