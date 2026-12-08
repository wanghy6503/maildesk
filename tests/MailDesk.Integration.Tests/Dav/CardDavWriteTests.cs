using MailDesk.Infrastructure.Contacts.CardDav;
using MailDesk.Infrastructure.Dav;
using MailDesk.ProtocolTesting.Dav;

namespace MailDesk.Integration.Tests.Dav;

/// <summary>
/// 對 Radicale 的條件寫入：<c>If-None-Match: *</c> 的建立與同名重複建立、正確與過期的 <c>If-Match</c>、
/// 刪除的版本衝突與不存在，以及伺服器以條件拒絕的寫入（同一個 <c>UID</c> 已被其他資源使用）。
/// </summary>
[Collection(RadicaleCollectionDefinition.Name)]
public sealed class CardDavWriteTests(RadicaleFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    private RadicaleServer Server => fixture.Server;

    [Fact]
    public async Task Creating_twice_under_the_same_name_conflicts_instead_of_overwriting()
    {
        (DavTestAccount account, Uri book) = await NewBookAsync();
        using CardDavClient client = Open(account);
        string name = CardDavClient.NewResourceName();

        DavResourceResult created = await client.CreateAsync(book, name, DavTestSupport.Card("first", "First"), _cancellationToken);
        DavResourceResult again = await client.CreateAsync(book, name, DavTestSupport.Card("second", "Second"), _cancellationToken);

        Assert.Equal(DavResourceOutcome.Succeeded, created.Outcome);
        Assert.Equal(201, created.StatusCode);
        Assert.Equal(new Uri(book, name), created.Href);
        Assert.NotNull(created.ETag);
        Assert.False(created.NeedsReadBack);
        Assert.Equal(DavResourceOutcome.VersionConflict, again.Outcome);
        Assert.Equal(412, again.StatusCode);
        DavResourceResult read = await client.GetAsync(created.Href, _cancellationToken);
        Assert.Equal(DavResourceOutcome.Succeeded, read.Outcome);
        Assert.Contains("FN:First\r\n", read.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("Second", read.Content, StringComparison.Ordinal);
        Assert.Equal(created.ETag, read.ETag);
    }

    [Fact]
    public async Task An_update_needs_the_current_etag_and_a_stale_one_conflicts()
    {
        (DavTestAccount account, Uri book) = await NewBookAsync();
        using CardDavClient client = Open(account);
        DavResourceResult created = await client.CreateAsync(book, CardDavClient.NewResourceName(), DavTestSupport.Card("alice", "Alice"), _cancellationToken);

        DavResourceResult updated = await client.UpdateAsync(created.Href, created.ETag!, DavTestSupport.Card("alice", "Alice Updated"), _cancellationToken);
        DavResourceResult stale = await client.UpdateAsync(created.Href, created.ETag!, DavTestSupport.Card("alice", "Lost Update"), _cancellationToken);

        Assert.Equal(DavResourceOutcome.Succeeded, updated.Outcome);
        Assert.NotEqual(created.ETag, updated.ETag);
        Assert.Equal(DavResourceOutcome.VersionConflict, stale.Outcome);
        Assert.Equal(412, stale.StatusCode);
        DavResourceResult read = await client.GetAsync(created.Href, _cancellationToken);
        Assert.Contains("FN:Alice Updated", read.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deleting_with_a_stale_etag_conflicts_and_a_missing_card_is_not_found()
    {
        (DavTestAccount account, Uri book) = await NewBookAsync();
        using CardDavClient client = Open(account);
        DavResourceResult created = await client.CreateAsync(book, CardDavClient.NewResourceName(), DavTestSupport.Card("bob", "Bob"), _cancellationToken);
        DavResourceResult updated = await client.UpdateAsync(created.Href, created.ETag!, DavTestSupport.Card("bob", "Bob Updated"), _cancellationToken);

        DavResourceResult stale = await client.DeleteAsync(created.Href, created.ETag!, _cancellationToken);
        DavResourceResult deleted = await client.DeleteAsync(created.Href, updated.ETag!, _cancellationToken);
        DavResourceResult missing = await client.DeleteAsync(created.Href, updated.ETag!, _cancellationToken);

        Assert.Equal(DavResourceOutcome.VersionConflict, stale.Outcome);
        Assert.Equal(DavResourceOutcome.Succeeded, deleted.Outcome);
        Assert.Equal(DavResourceOutcome.NotFound, missing.Outcome);
        Assert.Equal(404, missing.StatusCode);
        Assert.Equal(DavResourceOutcome.NotFound, (await client.GetAsync(created.Href, _cancellationToken)).Outcome);
    }

    [Fact]
    public async Task A_card_whose_uid_is_already_used_by_another_resource_is_rejected_with_the_server_condition()
    {
        (DavTestAccount account, Uri book) = await NewBookAsync();
        using CardDavClient client = Open(account);
        await client.CreateAsync(book, CardDavClient.NewResourceName(), DavTestSupport.Card("shared-uid", "First"), _cancellationToken);

        DavResourceResult duplicate = await client.CreateAsync(book, CardDavClient.NewResourceName(), DavTestSupport.Card("shared-uid", "Second"), _cancellationToken);

        Assert.Equal(DavResourceOutcome.Rejected, duplicate.Outcome);
        Assert.Equal(409, duplicate.StatusCode);
        Assert.Equal("no-uid-conflict", duplicate.Condition);
    }

    private CardDavClient Open(DavTestAccount account) =>
        new CardDavService(DavTestSupport.Connector()).Open(Server.BaseUri, account.Basic(), Server.Trusted());

    private async Task<(DavTestAccount Account, Uri Book)> NewBookAsync()
    {
        DavTestAccount account = Server.CreateAccount();
        Uri book = await Server.CreateAddressBookAsync(account, "contacts", "Contacts", null, _cancellationToken);
        return (account, book);
    }
}
