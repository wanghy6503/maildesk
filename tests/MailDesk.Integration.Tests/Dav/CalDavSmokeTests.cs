using MailDesk.Infrastructure.Dav;
using MailDesk.ProtocolTesting.Dav;

namespace MailDesk.Integration.Tests.Dav;

/// <summary>同一個核心以行事曆的種類探索（<c>calendar-home-set</c>、行事曆使用者位址）並以 <c>calendar-multiget</c> 讀取事件。</summary>
[Collection(RadicaleCollectionDefinition.Name)]
public sealed class CalDavSmokeTests(RadicaleFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    private RadicaleServer Server => fixture.Server;

    [Fact]
    public async Task Calendar_discovery_finds_the_calendar_home_and_multiget_reads_an_event()
    {
        DavTestAccount account = Server.CreateAccount();
        Uri calendar = await Server.CreateCalendarAsync(account, "work", "Work", _cancellationToken);
        await Server.CreateAddressBookAsync(account, "contacts", "Contacts", null, _cancellationToken);
        var eventHref = new Uri(calendar, "meeting.ics");
        string etag = await Server.PutAsync(account, eventHref, DavTestSupport.Event("meeting", "Planning"), "text/calendar", _cancellationToken);
        DavConnector connector = DavTestSupport.Connector();

        DavDiscovery discovery = await connector.DiscoverAsync(
            new DavDiscoveryRequest(DavServiceKind.CalDav, new Uri(Server.BaseUri, ".well-known/caldav"), null)
            {
                CollectionProperties = [DavNames.DisplayName, DavNames.SupportedCalendarComponentSet, DavNames.GetCTag, DavNames.SyncToken],
            },
            account.Basic(),
            Server.Trusted(),
            _cancellationToken);

        Assert.Equal(account.Principal, discovery.Principal);
        Assert.Equal([account.Principal], discovery.Homes);

        // 只列出行事曆，同一個首頁中的通訊錄不在其中
        DavResponse listed = Assert.Single(discovery.Collections);
        Assert.Equal(calendar, listed.Href);
        Assert.Equal("Work", listed.Text(DavNames.DisplayName));
        Assert.NotEmpty(discovery.CalendarUserAddresses);
        Assert.Null(discovery.ScheduleOutbox);

        using DavClient client = connector.Open(DavServiceKind.CalDav, discovery.Start, account.Basic(), Server.Trusted());
        var fetched = new List<DavFetchedResource>();
        await foreach (IReadOnlyList<DavFetchedResource> batch in client.FetchAsync(calendar, [eventHref], batchSize: 50, _cancellationToken))
        {
            fetched.AddRange(batch);
        }

        DavFetchedResource item = Assert.Single(fetched);
        Assert.Equal(DavFetchStatus.Fetched, item.Status);
        Assert.Equal(etag, item.ETag);
        Assert.Contains("SUMMARY:Planning\r\n", item.Content, StringComparison.Ordinal);
        Assert.DoesNotMatch("(?<!\r)\n", item.Content!);
    }
}
