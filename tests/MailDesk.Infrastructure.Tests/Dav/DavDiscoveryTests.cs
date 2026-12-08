using MailDesk.Infrastructure.Dav;

namespace MailDesk.Infrastructure.Tests.Dav;

/// <summary>
/// 探索：起點的順序（呼叫端的網址、DNS 服務紀錄與它的路徑、網域的固定探索路徑）、失敗時改試下一個起點、
/// 帳密被拒時立即停止、只列出這種服務而且屬於來源的集合、行事曆的主體屬性。
/// </summary>
public sealed class DavDiscoveryTests
{
    private const string Principal = "/principals/user/";
    private const string Home = "/home/user/";

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_explicit_url_is_tried_first_and_dns_is_not_queried_when_it_works()
    {
        var dns = new FakeDns();
        var server = Service("dav.example.com");

        DavDiscovery discovery = await Discover(server, dns, new Uri("https://dav.example.com/"), "example.com");

        Assert.Equal(DavStartSource.Explicit, discovery.Source);
        Assert.Equal(new Uri("https://dav.example.com/"), discovery.Start);
        Assert.Equal(new Uri("https://dav.example.com/principals/user/"), discovery.Principal);
        Assert.Equal([new Uri("https://dav.example.com/home/user/")], discovery.Homes);
        Assert.Empty(dns.Queries);
    }

    [Fact]
    public async Task A_service_record_with_a_text_path_starts_at_that_path_on_the_target()
    {
        var dns = new FakeDns();
        dns.Services["_carddavs._tcp.example.com"] =
        [
            new DnsServiceRecord("backup.example.com", 443, Priority: 20, Weight: 0),
            new DnsServiceRecord("dav.example.com", 8443, Priority: 10, Weight: 5),
        ];
        dns.Texts["_carddavs._tcp.example.com"] = ["txtvers=1", "path=/dav/"];
        var server = Service("dav.example.com");

        DavDiscovery discovery = await Discover(server, dns, null, "Example.COM.");

        Assert.Equal(DavStartSource.ServiceRecord, discovery.Source);
        Assert.Equal(new Uri("https://dav.example.com:8443/dav/"), discovery.Start);
        Assert.Equal(new Uri("https://dav.example.com:8443/dav/"), server.Requests[0].Uri);
        Assert.Equal(["SRV _carddavs._tcp.example.com", "TXT _carddavs._tcp.example.com"], dns.Queries);
    }

    [Fact]
    public async Task A_service_record_without_a_text_path_uses_the_well_known_path_on_the_target()
    {
        var dns = new FakeDns();
        dns.Services["_caldavs._tcp.example.com"] = [new DnsServiceRecord("cal.example.com", 443, 0, 0)];
        var server = Service("cal.example.com", calendar: true);

        DavDiscovery discovery = await Discover(server, dns, null, "example.com", DavServiceKind.CalDav);

        Assert.Equal(new Uri("https://cal.example.com/.well-known/caldav"), discovery.Start);
        Assert.Equal(DavStartSource.ServiceRecord, discovery.Source);
    }

    [Fact]
    public async Task Without_a_service_record_the_domain_well_known_path_is_used()
    {
        var dns = new FakeDns();
        var server = Service("example.com");

        DavDiscovery discovery = await Discover(server, dns, null, "example.com");

        Assert.Equal(DavStartSource.WellKnown, discovery.Source);
        Assert.Equal(new Uri("https://example.com/.well-known/carddav"), discovery.Start);
        Assert.Equal(["SRV _carddavs._tcp.example.com"], dns.Queries);
    }

    [Fact]
    public async Task A_service_record_that_declares_no_service_is_ignored()
    {
        var dns = new FakeDns();
        dns.Services["_carddavs._tcp.example.com"] = [new DnsServiceRecord(".", 0, 0, 0)];
        var server = Service("example.com");

        DavDiscovery discovery = await Discover(server, dns, null, "example.com");

        Assert.Equal(DavStartSource.WellKnown, discovery.Source);
    }

    [Fact]
    public async Task A_failing_explicit_url_falls_through_to_the_service_record()
    {
        var dns = new FakeDns();
        dns.Services["_carddavs._tcp.example.com"] = [new DnsServiceRecord("dav.example.com", 443, 0, 0)];
        var server = new FakeDavServer(request => request.Uri.Host == "wrong.example.com" ? Replies.Status(404) : ServiceReply(request, calendar: false));

        DavDiscovery discovery = await Discover(server, dns, new Uri("https://wrong.example.com/carddav/"), "example.com");

        Assert.Equal(DavStartSource.ServiceRecord, discovery.Source);
        Assert.Equal("wrong.example.com", server.Requests[0].Uri.Host);
    }

    [Fact]
    public async Task Rejected_credentials_stop_discovery_without_trying_other_starts()
    {
        var dns = new FakeDns();
        dns.Services["_carddavs._tcp.example.com"] = [new DnsServiceRecord("dav.example.com", 443, 0, 0)];
        var server = new FakeDavServer(_ => Replies.Status(401));

        DavException error = await Assert.ThrowsAsync<DavException>(() => Discover(server, dns, new Uri("https://dav.example.com/"), "example.com"));

        Assert.Equal(DavFailure.CredentialRejected, error.Failure);
        Assert.Single(server.Requests);
        Assert.Empty(dns.Queries);
    }

    [Fact]
    public async Task When_every_start_fails_the_failure_of_the_first_start_is_reported()
    {
        var server = new FakeDavServer(request => request.Uri.Host == "dav.example.com" ? Replies.Status(404) : Replies.Status(503));

        DavException error = await Assert.ThrowsAsync<DavException>(() => Discover(server, new FakeDns(), new Uri("https://dav.example.com/"), "example.com"));

        Assert.Equal(DavFailure.NotFound, error.Failure);
        Assert.Equal(2, server.Requests.Count);
    }

    [Fact]
    public async Task A_principal_without_a_home_set_means_the_service_is_not_found()
    {
        var server = new FakeDavServer(request => request.Uri.AbsolutePath == "/"
            ? Replies.MultiStatus(Replies.Response("/", Replies.Href("d:current-user-principal", Principal)))
            : Replies.MultiStatus(Replies.Response(Principal, "<d:displayname>User</d:displayname>")));

        DavException error = await Assert.ThrowsAsync<DavException>(() => Discover(server, new FakeDns(), new Uri("https://dav.example.com/"), null));

        Assert.Equal(DavFailure.ServiceNotFound, error.Failure);
    }

    [Fact]
    public async Task A_principal_on_another_domain_is_not_used()
    {
        var server = new FakeDavServer(_ => Replies.MultiStatus(Replies.Response("/", Replies.Href("d:current-user-principal", "https://principals.example.org/user/"))));

        DavException error = await Assert.ThrowsAsync<DavException>(() => Discover(server, new FakeDns(), new Uri("https://dav.example.com/"), null));

        Assert.Equal(DavFailure.OutsideOrigin, error.Failure);
        Assert.All(server.Requests, request => Assert.Equal("dav.example.com", request.Uri.Host));
    }

    [Fact]
    public async Task Only_collections_of_the_service_kind_inside_the_origin_are_listed()
    {
        var server = Service("dav.example.com");

        DavDiscovery discovery = await Discover(server, new FakeDns(), new Uri("https://dav.example.com/"), null);

        Assert.Equal(
            [new Uri("https://dav.example.com/home/user/contacts/"), new Uri("https://p12-dav.example.com/home/user/shared/")],
            discovery.Collections.Select(collection => collection.Href));
        Assert.Equal("Contacts", discovery.Collections[0].Text(DavNames.DisplayName));
        FakeRequest listing = server.Requests[^1];
        Assert.Equal("1", listing.Header("Depth"));
        Assert.Contains("displayname", listing.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Calendar_discovery_reads_the_user_addresses_and_the_schedule_outbox()
    {
        var server = Service("dav.example.com", calendar: true);

        DavDiscovery discovery = await Discover(server, new FakeDns(), new Uri("https://dav.example.com/"), null, DavServiceKind.CalDav);

        Assert.Equal(["mailto:user@example.com", "/principals/user/"], discovery.CalendarUserAddresses);
        Assert.Equal(new Uri("https://dav.example.com/outbox/user/"), discovery.ScheduleOutbox);
        Assert.Equal([new Uri("https://dav.example.com/home/user/work/")], discovery.Collections.Select(collection => collection.Href));
        Assert.Contains("calendar-home-set", server.Requests[1].Body, StringComparison.Ordinal);
        Assert.Contains("schedule-outbox-URL", server.Requests[1].Body, StringComparison.Ordinal);
    }

    private Task<DavDiscovery> Discover(FakeDavServer server, FakeDns dns, Uri? url, string? domain, DavServiceKind kind = DavServiceKind.CardDav) =>
        DavTesting.Connector(server, dns: dns).DiscoverAsync(
            new DavDiscoveryRequest(kind, url, domain) { CollectionProperties = [DavNames.DisplayName] },
            DavTesting.Basic(),
            null,
            _cancellationToken);

    /// <summary>在 <paramref name="host"/> 上回應探索的每一步的假伺服器；其他主機回 404。</summary>
    private static FakeDavServer Service(string host, bool calendar = false) =>
        new(request => request.Uri.Host == host ? ServiceReply(request, calendar) : Replies.Status(404));

    private static HttpResponseMessage ServiceReply(FakeRequest request, bool calendar)
    {
        string path = request.Uri.AbsolutePath;
        if (path == Home)
        {
            return Replies.MultiStatus(
                Replies.Response(Home, "<d:resourcetype><d:collection/></d:resourcetype>"),
                Replies.Response(Home + "contacts/", Replies.AddressBookType, "<d:displayname>Contacts</d:displayname>"),
                Replies.Response(Home + "work/", Replies.CalendarType, "<d:displayname>Work</d:displayname>"),
                Replies.Response("https://p12-dav.example.com/home/user/shared/", Replies.AddressBookType),
                Replies.Response("https://dav.example.org/home/user/foreign/", Replies.AddressBookType));
        }

        if (path == Principal)
        {
            return calendar
                ? Replies.MultiStatus(Replies.Response(
                    Principal,
                    Replies.Href("cal:calendar-home-set", Home),
                    "<cal:calendar-user-address-set><d:href>mailto:user@example.com</d:href><d:href>/principals/user/</d:href></cal:calendar-user-address-set>",
                    Replies.Href("cal:schedule-outbox-URL", "/outbox/user/")))
                : Replies.MultiStatus(Replies.Response(Principal, Replies.Href("card:addressbook-home-set", Home)));
        }

        // 起點（含固定探索路徑）：回應目前使用者的主體
        return Replies.MultiStatus(Replies.Response(path, Replies.Href("d:current-user-principal", Principal)));
    }
}
