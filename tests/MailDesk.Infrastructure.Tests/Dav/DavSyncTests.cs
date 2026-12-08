using System.Text.RegularExpressions;
using MailDesk.Infrastructure.Dav;

namespace MailDesk.Infrastructure.Tests.Dav;

/// <summary>
/// 取得集合的變更與分批讀取：增量與初次的同步報告、權杖無效與伺服器不支援時退回比對、
/// <c>supported-report-set</c> 沒有同步報告時直接比對、分段的同步結果、以網址清單分批讀取與大小上限。
/// </summary>
public sealed partial class DavSyncTests
{
    private const string BookPath = "/u/book/";
    private static readonly Uri Book = new("https://contacts.example.com/u/book/");
    private static readonly Uri A = new(Book, "a.vcf");
    private static readonly Uri B = new(Book, "b.vcf");
    private static readonly Uri C = new(Book, "c.vcf");

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_incremental_sync_reports_changes_and_removals_and_skips_cards_whose_etag_did_not_change()
    {
        var server = new FakeDavServer(_ => Replies.MultiStatusWithToken(
            "t2",
            Replies.Response(BookPath + "a.vcf", Replies.ETag("2")),
            Replies.Response(BookPath + "b.vcf", Replies.ETag("5")),
            Replies.StatusResponse(BookPath + "c.vcf", 404)));
        using DavClient client = DavTesting.Open(server);

        DavChanges changes = await client.GetChangesAsync(
            new DavCollectionState(Book, "t1", "ctag"), new Dictionary<Uri, string> { [A] = "\"1\"", [B] = "\"5\"", [C] = "\"3\"" }, _cancellationToken);

        Assert.Equal(DavChangeSource.Incremental, changes.Source);
        Assert.Equal([new DavMember(A, "\"2\"")], changes.Changed);
        Assert.Equal([C], changes.Removed);
        Assert.Equal("t2", changes.SyncToken);
        Assert.Null(changes.CTag);
        FakeRequest request = Assert.Single(server.Requests);
        Assert.Equal("REPORT", request.Method);
        Assert.Equal("0", request.Header("Depth"));
        Assert.Matches(SyncTokenElement("t1"), request.Body);
        Assert.Contains("<d:sync-level>1</d:sync-level>", request.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_first_sync_sends_an_empty_token_and_finds_removed_cards_by_comparison()
    {
        var server = new FakeDavServer(_ => Replies.MultiStatusWithToken(
            "t1",
            Replies.Response(BookPath + "a.vcf", Replies.ETag("1")),
            Replies.Response(BookPath + "b.vcf", Replies.ETag("2"))));
        using DavClient client = DavTesting.Open(server);

        DavChanges changes = await client.GetChangesAsync(
            new DavCollectionState(Book, null, null), new Dictionary<Uri, string> { [A] = "\"1\"", [C] = "\"9\"" }, _cancellationToken);

        Assert.Equal(DavChangeSource.Initial, changes.Source);
        Assert.Equal([new DavMember(B, "\"2\"")], changes.Changed);
        Assert.Equal([C], changes.Removed);
        Assert.Matches(new Regex("<d:sync-token\\s*/>|<d:sync-token></d:sync-token>"), Assert.Single(server.Requests).Body);
    }

    [Theory]
    [InlineData(403)]
    [InlineData(409)]
    public async Task A_rejected_sync_token_falls_back_to_comparing_etags(int status)
    {
        var server = new FakeDavServer(request => request switch
        {
            { Method: "REPORT" } => Replies.Error(status, "d:valid-sync-token"),
            _ when request.Header("Depth") == "0" => Replies.MultiStatus(Replies.Response(BookPath, "<cs:getctag>c2</cs:getctag>", "<d:sync-token>t9</d:sync-token>")),
            _ => Listing(),
        });
        using DavClient client = DavTesting.Open(server);

        DavChanges changes = await client.GetChangesAsync(
            new DavCollectionState(Book, "expired", "c1"), new Dictionary<Uri, string> { [A] = "\"1\"", [C] = "\"3\"" }, _cancellationToken);

        Assert.True(changes.SyncTokenRejected);
        Assert.True(changes.SyncCollectionSupported);
        Assert.Equal(DavChangeSource.Compared, changes.Source);
        Assert.Equal([new DavMember(B, "\"2\"")], changes.Changed);
        Assert.Equal([C], changes.Removed);
        Assert.Equal("t9", changes.SyncToken);
        Assert.Equal("c2", changes.CTag);
        Assert.Equal(["REPORT", "PROPFIND", "PROPFIND"], server.Requests.Select(r => r.Method));
    }

    [Fact]
    public async Task After_a_rejected_token_a_ctag_equal_to_the_stored_one_does_not_end_the_comparison()
    {
        var server = new FakeDavServer(request => request switch
        {
            { Method: "REPORT" } => Replies.Error(409, "d:valid-sync-token"),
            _ when request.Header("Depth") == "0" => Replies.MultiStatus(Replies.Response(BookPath, "<cs:getctag>c1</cs:getctag>", "<d:sync-token>t9</d:sync-token>")),
            _ => Listing(),
        });
        using DavClient client = DavTesting.Open(server);

        DavChanges changes = await client.GetChangesAsync(
            new DavCollectionState(Book, "expired", "c1"), new Dictionary<Uri, string> { [A] = "\"old\"" }, _cancellationToken);

        Assert.Equal(DavChangeSource.Compared, changes.Source);
        Assert.Equal([A, B], changes.Changed.Select(m => m.Href));
        Assert.Equal("c1", changes.CTag);
    }

    [Theory]
    [InlineData(501)]
    [InlineData(403)]
    public async Task A_server_that_does_not_support_the_sync_report_is_compared_and_reported_as_unsupported(int status)
    {
        var server = new FakeDavServer(request => request switch
        {
            { Method: "REPORT" } => Replies.Status(status),
            _ when request.Header("Depth") == "0" => Replies.MultiStatus(Replies.Response(BookPath, "<cs:getctag>c2</cs:getctag>")),
            _ => Listing(),
        });
        using DavClient client = DavTesting.Open(server);

        DavChanges changes = await client.GetChangesAsync(new DavCollectionState(Book, null, null), new Dictionary<Uri, string>(), _cancellationToken);

        Assert.False(changes.SyncCollectionSupported);
        Assert.False(changes.SyncTokenRejected);
        Assert.Equal(DavChangeSource.Compared, changes.Source);
        Assert.Equal([A, B], changes.Changed.Select(m => m.Href));
        Assert.Null(changes.SyncToken);
        Assert.DoesNotContain("sync-token", server.Requests[1].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_the_sync_report_in_the_report_set_an_unchanged_ctag_ends_after_one_request()
    {
        var server = new FakeDavServer(_ => Replies.MultiStatus(Replies.Response(BookPath, "<cs:getctag>c1</cs:getctag>")));
        using DavClient client = DavTesting.Open(server);

        DavChanges changes = await client.GetChangesAsync(
            new DavCollectionState(Book, null, "c1", SyncCollectionSupported: false), new Dictionary<Uri, string> { [A] = "\"1\"" }, _cancellationToken);

        Assert.Equal(DavChangeSource.Unchanged, changes.Source);
        Assert.Empty(changes.Changed);
        Assert.Empty(changes.Removed);
        Assert.Equal("c1", changes.CTag);
        FakeRequest request = Assert.Single(server.Requests);
        Assert.Equal("PROPFIND", request.Method);
        Assert.Equal("0", request.Header("Depth"));
    }

    [Fact]
    public async Task The_comparison_listing_skips_the_collection_itself_sub_collections_and_hrefs_outside_the_origin()
    {
        var server = new FakeDavServer(request => request.Header("Depth") == "0"
            ? Replies.MultiStatus(Replies.Response(BookPath, "<cs:getctag>c2</cs:getctag>"))
            : Replies.MultiStatus(
                Replies.Response(BookPath, Replies.AddressBookType),
                Replies.Response(BookPath + "nested/", "<d:resourcetype><d:collection/></d:resourcetype>"),
                Replies.Response("https://elsewhere.example.org/u/book/x.vcf", Replies.ETag("7")),
                Replies.Response(BookPath + "a.vcf", Replies.ETag("1"), "<d:resourcetype/>")));
        using DavClient client = DavTesting.Open(server);

        DavChanges changes = await client.GetChangesAsync(new DavCollectionState(Book, null, "c1", SyncCollectionSupported: false), new Dictionary<Uri, string>(), _cancellationToken);

        Assert.Equal([new DavMember(A, "\"1\"")], changes.Changed);
    }

    [Fact]
    public async Task A_truncated_sync_continues_with_the_new_token_and_merges_the_parts()
    {
        var server = new FakeDavServer(request => request.Body!.Contains(">p1<", StringComparison.Ordinal)
            ? Replies.MultiStatusWithToken("p2", Replies.Response(BookPath + "b.vcf", Replies.ETag("2")), Replies.StatusResponse(BookPath + "a.vcf", 404))
            : Replies.MultiStatusWithToken("p1", Replies.Response(BookPath + "a.vcf", Replies.ETag("1")), Replies.StatusResponse(BookPath, 507)));
        using DavClient client = DavTesting.Open(server);

        DavChanges changes = await client.GetChangesAsync(new DavCollectionState(Book, "t0", null), new Dictionary<Uri, string>(), _cancellationToken);

        Assert.Equal(2, server.Requests.Count);
        Assert.Equal([new DavMember(B, "\"2\"")], changes.Changed);
        Assert.Equal([A], changes.Removed);
        Assert.Equal("p2", changes.SyncToken);
    }

    [Fact]
    public async Task Multiget_reads_in_batches_and_gives_each_href_exactly_one_result()
    {
        Uri[] hrefs = [.. Enumerable.Range(1, 5).Select(i => new Uri(Book, $"card{i}.vcf"))];
        var server = new FakeDavServer(request => Replies.MultiStatus([.. RequestedHrefs(request).Select(href => href.EndsWith("card3.vcf", StringComparison.Ordinal)
            ? Replies.StatusResponse(href, 404)
            : href.EndsWith("card5.vcf", StringComparison.Ordinal)
                ? string.Empty
                : Replies.Response(href, Replies.ETag(href), $"<card:address-data>BEGIN:VCARD\nUID:{href}\nEND:VCARD\n</card:address-data>"))]));
        using DavClient client = DavTesting.Open(server);

        List<DavFetchedResource> fetched = await client.FetchAllAsync(Book, hrefs, batchSize: 2);

        Assert.Equal(3, server.Requests.Count);
        Assert.All(server.Requests, request =>
        {
            Assert.Equal("REPORT", request.Method);
            Assert.Equal(Book, request.Uri);
            Assert.Equal("0", request.Header("Depth"));
            Assert.Contains("addressbook-multiget", request.Body, StringComparison.Ordinal);
        });
        Assert.Equal(["/u/book/card1.vcf", "/u/book/card2.vcf"], RequestedHrefs(server.Requests[0]));
        Assert.Equal(hrefs, fetched.Select(resource => resource.Href));
        Assert.Equal(
            [DavFetchStatus.Fetched, DavFetchStatus.Fetched, DavFetchStatus.Missing, DavFetchStatus.Fetched, DavFetchStatus.Missing],
            fetched.Select(resource => resource.Status));
        Assert.Equal("BEGIN:VCARD\r\nUID:/u/book/card1.vcf\r\nEND:VCARD\r\n", fetched[0].Content);
        Assert.Equal("\"/u/book/card1.vcf\"", fetched[0].ETag);
    }

    [Fact]
    public async Task Calendar_multiget_sends_no_depth()
    {
        var server = new FakeDavServer(_ => Replies.MultiStatus());
        using DavClient client = DavTesting.Open(server, DavServiceKind.CalDav);

        await client.FetchAllAsync(Book, [new Uri(Book, "event.ics")], batchSize: 50);

        FakeRequest request = Assert.Single(server.Requests);
        Assert.Null(request.Header("Depth"));
        Assert.Contains("calendar-multiget", request.Body, StringComparison.Ordinal);
        Assert.Contains("calendar-data", request.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_card_over_the_resource_limit_is_reported_too_large_without_content()
    {
        var server = new FakeDavServer(request => Replies.MultiStatus([.. RequestedHrefs(request).Select(href =>
            Replies.Response(href, Replies.ETag("1"), $"<card:address-data>{new string('x', 200)}</card:address-data>"))]));
        using DavClient client = DavTesting.Open(server, options: new DavOptions { MaxResourceBytes = 100 });

        DavFetchedResource result = Assert.Single(await client.FetchAllAsync(Book, [A], batchSize: 100));

        Assert.Equal(DavFetchStatus.TooLarge, result.Status);
        Assert.Null(result.Content);
        Assert.Equal(A, result.Href);
    }

    [Fact]
    public async Task A_multiget_response_over_the_size_limit_is_split_until_each_part_fits()
    {
        // 每張卡片約 700 位元組：一張的回應在上限之內，兩張以上就超過
        string body = new('x', 700);
        var server = new FakeDavServer(request => Replies.MultiStatus([.. RequestedHrefs(request).Select(href =>
            Replies.Response(href, Replies.ETag("1"), $"<card:address-data>{body}</card:address-data>"))]));
        using DavClient client = DavTesting.Open(server, options: new DavOptions { MaxResponseBytes = 1200 });
        Uri[] hrefs = [.. Enumerable.Range(1, 4).Select(i => new Uri(Book, $"card{i}.vcf"))];

        List<DavFetchedResource> fetched = await client.FetchAllAsync(Book, hrefs, batchSize: 4);

        Assert.Equal(hrefs, fetched.Select(resource => resource.Href));
        Assert.All(fetched, resource => Assert.Equal(DavFetchStatus.Fetched, resource.Status));
        Assert.Equal([4, 2, 1, 1, 2, 1, 1], server.Requests.Select(request => RequestedHrefs(request).Count));
    }

    private static HttpResponseMessage Listing() => Replies.MultiStatus(
        Replies.Response(BookPath, Replies.AddressBookType),
        Replies.Response(BookPath + "a.vcf", Replies.ETag("1")),
        Replies.Response(BookPath + "b.vcf", Replies.ETag("2")));

    private static List<string> RequestedHrefs(FakeRequest request) =>
        [.. HrefElement().Matches(request.Body ?? string.Empty).Select(match => match.Groups[1].Value)];

    private static Regex SyncTokenElement(string token) => new($"<d:sync-token>{Regex.Escape(token)}</d:sync-token>", RegexOptions.CultureInvariant);

    [GeneratedRegex("<d:href>([^<]*)</d:href>", RegexOptions.CultureInvariant)]
    private static partial Regex HrefElement();
}
