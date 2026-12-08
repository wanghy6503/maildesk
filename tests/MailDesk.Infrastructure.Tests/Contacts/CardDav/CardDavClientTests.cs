using MailDesk.Infrastructure.Contacts.CardDav;
using MailDesk.Infrastructure.Dav;
using MailDesk.Infrastructure.Tests.Dav;

namespace MailDesk.Infrastructure.Tests.Contacts.CardDav;

/// <summary>
/// CardDAV 用戶端：通訊錄的屬性如何決定 vCard 版本、唯讀與是否使用同步報告；vCard 的寫入格式與分批讀取的批次大小。
/// </summary>
public sealed class CardDavClientTests
{
    private const string HomePath = "/home/user/";
    private static readonly Uri Home = new("https://contacts.example.com/home/user/");

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Address_book_properties_decide_the_vcard_version_read_only_and_the_sync_report()
    {
        var server = new FakeDavServer(_ => Replies.MultiStatus(
            Replies.Response(HomePath, "<d:resourcetype><d:collection/></d:resourcetype>"),
            Replies.Response(
                HomePath + "modern/",
                Replies.AddressBookType,
                "<d:displayname>Modern</d:displayname>",
                "<card:addressbook-description>Shared with the team</card:addressbook-description>",
                "<cs:getctag>c1</cs:getctag>",
                "<d:sync-token>t1</d:sync-token>",
                "<card:supported-address-data><card:address-data-type content-type=\"text/vcard\" version=\"3.0\"/><card:address-data-type content-type=\"text/vcard\" version=\"4.0\"/></card:supported-address-data>",
                "<d:current-user-privilege-set><d:privilege><d:read/></d:privilege></d:current-user-privilege-set>",
                "<d:supported-report-set><d:supported-report><d:report><card:addressbook-multiget/></d:report></d:supported-report></d:supported-report-set>"),
            Replies.Response(HomePath + "plain/", Replies.AddressBookType),
            Replies.Response(
                HomePath + "owned/",
                Replies.AddressBookType,
                "<d:current-user-privilege-set><d:privilege><d:read/></d:privilege><d:privilege><d:all/></d:privilege></d:current-user-privilege-set>",
                "<d:supported-report-set><d:supported-report><d:report><d:sync-collection/></d:report></d:supported-report></d:supported-report-set>")));
        using CardDavClient client = Open(server);

        IReadOnlyList<CardDavAddressBook> books = await client.ListAddressBooksAsync(Home, _cancellationToken);

        Assert.Equal(3, books.Count);
        Assert.Equal(
            new CardDavAddressBook(new Uri(Home, "modern/"), "Modern", "Shared with the team", "c1", "t1", "4.0", ReadOnly: true, SupportsSyncCollection: false),
            books[0]);

        // 伺服器沒有提供的屬性：vCard 3.0、可寫入、先嘗試同步報告
        Assert.Equal(new CardDavAddressBook(new Uri(Home, "plain/"), null, null, null, null, "3.0", ReadOnly: false, SupportsSyncCollection: true), books[1]);
        Assert.False(books[2].ReadOnly);
        Assert.True(books[2].SupportsSyncCollection);
        FakeRequest request = Assert.Single(server.Requests);
        Assert.Equal("1", request.Header("Depth"));
        Assert.All(["displayname", "addressbook-description", "getctag", "sync-token", "supported-address-data", "current-user-privilege-set", "supported-report-set"], name =>
            Assert.Contains(name, request.Body, StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_address_book_whose_report_set_lacks_the_sync_report_is_synced_by_comparing_etags()
    {
        var server = new FakeDavServer(request => request.Header("Depth") switch
        {
            "1" when request.Uri.AbsolutePath == HomePath => Replies.MultiStatus(Replies.Response(
                HomePath + "book/",
                Replies.AddressBookType,
                "<d:supported-report-set><d:supported-report><d:report><card:addressbook-multiget/></d:report></d:supported-report></d:supported-report-set>")),
            "0" => Replies.MultiStatus(Replies.Response(HomePath + "book/", "<cs:getctag>c1</cs:getctag>")),
            _ => Replies.MultiStatus(Replies.Response(HomePath + "book/card.vcf", Replies.ETag("1"))),
        });
        using CardDavClient client = Open(server);
        CardDavAddressBook book = Assert.Single(await client.ListAddressBooksAsync(Home, _cancellationToken));

        DavChanges changes = await client.GetChangesAsync(
            new DavCollectionState(book.Href, null, null, book.SupportsSyncCollection), new Dictionary<Uri, string>(), _cancellationToken);

        Assert.False(book.SupportsSyncCollection);
        Assert.Equal(DavChangeSource.Compared, changes.Source);
        Assert.Equal([new Uri(Home, "book/card.vcf")], changes.Changed.Select(member => member.Href));
        Assert.Equal("c1", changes.CTag);
        Assert.DoesNotContain(server.Requests, request => request.Method == "REPORT");
    }

    [Fact]
    public async Task A_new_card_is_put_as_vcard_under_a_random_name_in_the_address_book()
    {
        var server = new FakeDavServer(_ => Replies.Status(201));
        using CardDavClient client = Open(server);
        string name = CardDavClient.NewResourceName();

        DavResourceResult result = await client.CreateAsync(new Uri(Home, "book"), name, "BEGIN:VCARD\r\nEND:VCARD\r\n", _cancellationToken);

        Assert.Equal(new Uri(Home, "book/" + name), result.Href);
        Assert.EndsWith(".vcf", name, StringComparison.Ordinal);
        FakeRequest request = Assert.Single(server.Requests);
        Assert.Equal("text/vcard; charset=utf-8", request.ContentType);
        Assert.True(result.NeedsReadBack);
    }

    [Fact]
    public async Task Cards_are_fetched_in_batches_of_one_hundred()
    {
        var server = new FakeDavServer(_ => Replies.MultiStatus());
        using CardDavClient client = Open(server);
        Uri book = new(Home, "book/");
        Uri[] hrefs = [.. Enumerable.Range(0, 250).Select(i => new Uri(book, $"card{i}.vcf"))];

        int batches = 0;
        await foreach (IReadOnlyList<DavFetchedResource> batch in client.FetchAsync(book, hrefs, _cancellationToken))
        {
            batches++;
            Assert.All(batch, resource => Assert.Equal(DavFetchStatus.Missing, resource.Status));
        }

        Assert.Equal(3, batches);
        Assert.Equal(3, server.Requests.Count);
    }

    private static CardDavClient Open(FakeDavServer server) =>
        new CardDavService(DavTesting.Connector(server)).Open(DavTesting.Origin, DavTesting.Basic());
}
