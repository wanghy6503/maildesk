using MailDesk.Core.Contacts;
using MailDesk.Infrastructure.Contacts.VCard;
using MailDesk.Infrastructure.Dav;
using MailDesk.Integration.Tests.Dav;

namespace MailDesk.Integration.Tests.Contacts;

/// <summary>
/// 通訊錄對 Radicale 的雙向同步：開啟（探索）→ 初次同步兩本通訊錄 →
/// 本機新增、修改、刪除後送出（伺服器的內容正確、未知屬性保留）→ 伺服器端修改後增量同步 → 其他用戶端先修改時衝突並重新套用 →
/// 伺服器刪除後本機修改的處理 → 群組（兩種形式的讀取、加入與移出成員）→ 關閉同步刪除本機資料（伺服器不受影響）。
/// </summary>
[Collection(RadicaleCollectionDefinition.Name)]
public sealed class RadicaleContactSyncTests(RadicaleFixture fixture)
{
    private const string AliceUid = "a1111111-1111-4111-8111-111111111111";
    private const string BobUid = "b2222222-2222-4222-8222-222222222222";
    private const string CarolUid = "c3333333-3333-4333-8333-333333333333";

    private static CancellationToken Token => ContactSyncEnvironment.Token;

    [Fact]
    public async Task Contacts_sync_both_ways_with_conflicts_reapplied_and_server_deletions_handled()
    {
        await using ContactSyncEnvironment env = await ContactSyncEnvironment.CreateAsync(fixture.Server);
        Uri work = await env.AddressBookAsync("work", "Work");
        Uri family = await env.AddressBookAsync("family", "Family");
        Uri alice = await env.PutAsync(work, "alice.vcf", ContactSyncEnvironment.Card(AliceUid, "Alice", "alice@example.com", "ORG:Old Corp\r\n"));
        Uri bob = await env.PutAsync(work, "bob.vcf", ContactSyncEnvironment.Card(BobUid, "Bob", "bob@example.com"));
        Uri carol = await env.PutAsync(family, "carol.vcf", ContactSyncEnvironment.Card(CarolUid, "Carol", "carol@example.com"));

        // 開啟：探索主體、首頁與兩本通訊錄
        ContactSyncEnableResult enabled = await env.Sync.EnableAsync(ContactSyncEnvironment.Account, new ContactSyncEnableRequest { Url = env.DavAccount.Principal }, Token);
        Assert.Equal((ContactSyncEnableOutcome.Enabled, 2), (enabled.Outcome, enabled.AddressBooks));

        // 初次同步
        ContactSyncStatus first = await env.RoundAsync();
        Assert.Equal(ContactSyncState.Synced, first.State);
        Assert.Equal(["Alice", "Bob", "Carol"], (await env.Book.ListContactsAsync(ContactQuery.All, Token)).Select(entry => entry.Card.DisplayName));
        AddressBook workBook = await env.BookAsync("Work");
        Assert.Equal(("3.0", true), (workBook.Capabilities.NewCardVersion, workBook.Capabilities.IncrementalSync));

        // 本機新增、修改、刪除後送出
        ContactEntry dan = await env.Book.CreateContactAsync(workBook.Id, new ContactCard { Name = new ContactName { Given = "Dan", Family = "Wu" }, Emails = [new ContactEmail("dan@example.com", ContactEmailKind.Work)] }, Token);
        ContactEntry aliceEntry = await env.ContactAsync("Alice");
        await env.Book.UpdateContactAsync(aliceEntry.Id, aliceEntry.Card with { JobTitle = "Engineer" }, Token);
        await env.Book.DeleteContactAsync((await env.ContactAsync("Bob")).Id, Token);
        Assert.Equal(ContactSyncState.Synced, (await env.RoundAsync()).State);

        string aliceOnServer = (await env.GetAsync(alice)).Content!;
        Assert.Contains("TITLE:Engineer", aliceOnServer, StringComparison.Ordinal);
        Assert.Contains("X-MAILDESK-TEST;FOO=bar:keep me", aliceOnServer, StringComparison.Ordinal);
        Assert.Contains("ORG:Old Corp", aliceOnServer, StringComparison.Ordinal);
        Assert.Equal(DavResourceOutcome.NotFound, (await env.GetAsync(bob)).Outcome);
        string danHref = await env.ReadAsync<string>($"SELECT remote_id FROM contact WHERE id = {dan.Id.Value}");
        VCardContact danOnServer = VCardContacts.Read(VCardDocument.Parse((await env.GetAsync(new Uri(danHref))).Content!).Document!);
        Assert.Equal(("Dan Wu", "dan@example.com", ContactEmailKind.Work), (danOnServer.Card.DisplayName, danOnServer.Card.Emails[0].Address, danOnServer.Card.Emails[0].Kind));
        Assert.Equal(0, await env.ReadAsync<int>("SELECT count(*) FROM contact_change"));

        // 伺服器端（其他用戶端）修改後增量同步
        await env.PutAsync(family, "carol.vcf", ContactSyncEnvironment.Card(CarolUid, "Carol", "carol@example.com", "ORG:Family Inc\r\n"));
        await env.RoundAsync();
        Assert.Equal("Family Inc", (await env.ContactAsync("Carol")).Card.Organization);

        // 其他用戶端先修改：本機的修改遇到版本衝突，在伺服器的新版本上重新套用（使用者改的欄位以本機為準、其他的取伺服器的）
        aliceEntry = await env.ContactAsync("Alice");
        await env.Book.UpdateContactAsync(aliceEntry.Id, aliceEntry.Card with { Note = "met at the conference" }, Token);
        await env.PutAsync(work, "alice.vcf", aliceOnServer.Replace("ORG:Old Corp", "ORG:New Corp", StringComparison.Ordinal).Replace("TITLE:Engineer", "TITLE:Server Title", StringComparison.Ordinal));
        await env.RoundAsync();
        string merged = (await env.GetAsync(alice)).Content!;
        Assert.Contains("NOTE:met at the conference", merged, StringComparison.Ordinal);
        Assert.Contains("ORG:New Corp", merged, StringComparison.Ordinal);
        Assert.Contains("TITLE:Server Title", merged, StringComparison.Ordinal);
        Assert.Contains("X-MAILDESK-TEST;FOO=bar:keep me", merged, StringComparison.Ordinal);
        ContactEntry aliceNow = await env.ContactAsync("Alice");
        Assert.Equal(("met at the conference", "New Corp", false), (aliceNow.Card.Note, aliceNow.Card.Organization, aliceNow.HasPendingChanges));

        // 伺服器刪除後本機修改：修改放棄並列入需要處理，可以在這台電腦重新建立
        ContactEntry carolEntry = await env.ContactAsync("Carol");
        await env.Book.UpdateContactAsync(carolEntry.Id, carolEntry.Card with { JobTitle = "Chef" }, Token);
        await env.Server.DeleteAsync(env.DavAccount, carol, Token);
        await env.RoundAsync();
        ContactChangeProblem problem = Assert.Single(await env.Sync.GetProblemsAsync(Token));
        Assert.Equal((ContactChangeProblemKind.DeletedOnServer, "Carol", true), (problem.Kind, problem.Title, problem.CanRecreate));
        Assert.DoesNotContain(await env.Book.ListContactsAsync(ContactQuery.All, Token), entry => entry.Card.DisplayName == "Carol");
        ContactId recreated = (await env.Sync.RecreateOnThisComputerAsync(problem.Id, Token))!.Value;
        Assert.Equal((AddressBookId.ThisComputer, "Chef"), ((await env.Book.GetContactAsync(recreated, Token))!.AddressBook, (await env.Book.GetContactAsync(recreated, Token))!.Card.JobTitle));
    }

    [Fact]
    public async Task Groups_of_both_forms_are_read_members_are_added_and_removed_and_disabling_removes_the_local_copy()
    {
        await using ContactSyncEnvironment env = await ContactSyncEnvironment.CreateAsync(fixture.Server);
        Uri work = await env.AddressBookAsync("work", "Work");
        Uri family = await env.AddressBookAsync("family", "Family");
        await env.PutAsync(work, "alice.vcf", ContactSyncEnvironment.Card(AliceUid, "Alice", "alice@example.com"));
        await env.PutAsync(work, "bob.vcf", ContactSyncEnvironment.Card(BobUid, "Bob", "bob@example.com"));
        await env.PutAsync(family, "carol.vcf", ContactSyncEnvironment.Card(CarolUid, "Carol", "carol@example.com"));
        Uri team = await env.PutAsync(
            work,
            "team.vcf",
            $"BEGIN:VCARD\r\nVERSION:3.0\r\nUID:d4444444-4444-4444-8444-444444444444\r\nFN:Team\r\nN:Team;;;;\r\nX-ADDRESSBOOKSERVER-KIND:group\r\nX-ADDRESSBOOKSERVER-MEMBER:urn:uuid:{AliceUid}\r\nX-ADDRESSBOOKSERVER-MEMBER:urn:uuid:ffffffff-ffff-4fff-8fff-ffffffffffff\r\nEND:VCARD\r\n");
        await env.PutAsync(
            family,
            "home.vcf",
            $"BEGIN:VCARD\r\nVERSION:3.0\r\nUID:e5555555-5555-4555-8555-555555555555\r\nFN:Home\r\nKIND:group\r\nMEMBER:urn:uuid:{CarolUid}\r\nEND:VCARD\r\n");
        Assert.Equal(ContactSyncEnableOutcome.Enabled, (await env.Sync.EnableAsync(ContactSyncEnvironment.Account, new ContactSyncEnableRequest { Url = env.DavAccount.Principal }, Token)).Outcome);
        await env.RoundAsync();

        IReadOnlyList<ContactGroup> groups = await env.Book.ListGroupsAsync(null, Token);
        Assert.Equal([("Home", 1), ("Team", 1)], groups.Select(group => (group.Name, group.MemberCount)));
        ContactGroup teamGroup = groups.Single(group => group.Name == "Team");
        Assert.Equal(ContactGroupForm.AddressBookServer, (await env.BookAsync("Work")).Capabilities.Groups);
        Assert.Equal(ContactGroupForm.VCardKind, (await env.BookAsync("Family")).Capabilities.Groups);

        await env.Book.AddToGroupAsync(teamGroup.Id, [(await env.ContactAsync("Bob")).Id], Token);
        await env.Book.RemoveFromGroupAsync(teamGroup.Id, [(await env.ContactAsync("Alice")).Id], Token);
        ContactGroup created = await env.Book.CreateGroupAsync((await env.BookAsync("Family")).Id, "Neighbours", Token);
        await env.Book.AddToGroupAsync(created.Id, [(await env.ContactAsync("Carol")).Id], Token);
        await env.RoundAsync();

        VCardContact teamOnServer = VCardContacts.Read(VCardDocument.Parse((await env.GetAsync(team)).Content!).Document!);
        Assert.Equal(["ffffffff-ffff-4fff-8fff-ffffffffffff", BobUid], teamOnServer.MemberUids);
        Assert.Equal(["Bob"], (await env.Book.ListContactsAsync(new ContactQuery { Group = teamGroup.Id }, Token)).Select(entry => entry.Card.DisplayName));
        string neighbours = await env.ReadAsync<string>($"SELECT remote_id FROM contact_group WHERE id = {created.Id.Value}");
        VCardContact neighboursOnServer = VCardContacts.Read(VCardDocument.Parse((await env.GetAsync(new Uri(neighbours))).Content!).Document!);
        Assert.Equal((VCardGroupForm.Kind, "Neighbours"), (neighboursOnServer.GroupForm, neighboursOnServer.Card.DisplayName));
        Assert.Equal([CarolUid], neighboursOnServer.MemberUids);

        // 關閉同步：本機的通訊錄、聯絡人與群組在一個交易中刪除，伺服器上的不受影響
        ContactSyncDisableImpact impact = await env.Sync.GetDisableImpactAsync(ContactSyncEnvironment.Account, Token);
        await env.Sync.DisableAsync(ContactSyncEnvironment.Account, Token);
        Assert.Equal(new ContactSyncDisableImpact(3, 0), impact);
        Assert.Equal(1, await env.ReadAsync<int>("SELECT count(*) FROM address_book"));
        Assert.Equal(0, await env.ReadAsync<int>("SELECT count(*) FROM contact_group"));
        Assert.Equal(DavResourceOutcome.Succeeded, (await env.GetAsync(team)).Outcome);
    }

    [Fact]
    public async Task A_create_whose_response_was_lost_is_recognised_and_a_name_taken_by_another_card_gets_a_new_one()
    {
        await using ContactSyncEnvironment env = await ContactSyncEnvironment.CreateAsync(fixture.Server);
        Uri work = await env.AddressBookAsync("work", "Work");
        Assert.Equal(ContactSyncEnableOutcome.Enabled, (await env.Sync.EnableAsync(ContactSyncEnvironment.Account, new ContactSyncEnableRequest { Url = env.DavAccount.Principal }, Token)).Outcome);
        await env.RoundAsync();
        AddressBook book = await env.BookAsync("Work");
        ContactEntry once = await env.Book.CreateContactAsync(book.Id, new ContactCard { DisplayName = "Once", Emails = [new ContactEmail("once@example.com")] }, Token);
        ContactEntry clash = await env.Book.CreateContactAsync(book.Id, new ContactCard { DisplayName = "Clash" }, Token);
        string onceKey = await env.ReadAsync<string>($"SELECT uid FROM contact WHERE id = {once.Id.Value}");
        string clashKey = await env.ReadAsync<string>($"SELECT uid FROM contact WHERE id = {clash.Id.Value}");

        // 上一次送出「Once」時伺服器已收到、但回應遺失；「Clash」選的名稱已被其他用戶端的卡片使用
        await env.PutAsync(work, onceKey + ".vcf", VCardContacts.Create(once.Card, VCardVersion.Version30, buffer => Guid.Parse(onceKey).TryWriteBytes(buffer, bigEndian: true, out _)).ToText());
        await env.PutAsync(work, clashKey + ".vcf", ContactSyncEnvironment.Card("99999999-9999-4999-8999-999999999999", "Someone Else", "else@example.com"));
        await env.RoundAsync();

        Assert.Equal(["Clash", "Once", "Someone Else"], (await env.Book.ListContactsAsync(new ContactQuery { AddressBook = book.Id }, Token)).Select(entry => entry.Card.DisplayName));
        Assert.Equal(new Uri(work, onceKey + ".vcf").AbsoluteUri, await env.ReadAsync<string>($"SELECT remote_id FROM contact WHERE id = {once.Id.Value}"));
        string clashHref = await env.ReadAsync<string>($"SELECT remote_id FROM contact WHERE id = {clash.Id.Value}");
        Assert.NotEqual(new Uri(work, clashKey + ".vcf").AbsoluteUri, clashHref);
        Assert.Equal("Clash", VCardContacts.Read(VCardDocument.Parse((await env.GetAsync(new Uri(clashHref))).Content!).Document!).Card.DisplayName);
        Assert.Equal("Someone Else", VCardContacts.Read(VCardDocument.Parse((await env.GetAsync(new Uri(work, clashKey + ".vcf"))).Content!).Document!).Card.DisplayName);
        Assert.Equal(0, await env.ReadAsync<int>("SELECT count(*) FROM contact_change"));
    }
}
