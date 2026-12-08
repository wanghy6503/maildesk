using System.Text;
using MailDesk.Infrastructure.Contacts.CardDav;
using MailDesk.Infrastructure.Dav;

namespace MailDesk.Infrastructure.Tests.Dav;

/// <summary>
/// DAV 的日誌與例外只含方法、狀態碼、耗時與失敗的種類：不含網址的路徑、帳密、權杖與資源的內容，
/// 成功與失敗的情境都一樣。
/// </summary>
public sealed class DavLoggingTests
{
    private const string Password = "pa55-word-never-logged";
    private const string SecretSegment = "private-segment-91f3";
    private const string CardName = "Hidden Person Example";

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Logs_and_errors_never_contain_paths_credentials_or_content()
    {
        string home = $"/{SecretSegment}/home/";
        string book = home + "book/";
        string card = $"BEGIN:VCARD\r\nVERSION:3.0\r\nUID:{SecretSegment}\r\nFN:{CardName}\r\nEND:VCARD\r\n";
        var server = new FakeDavServer(request => (request.Method, request.Uri.AbsolutePath) switch
        {
            ("PROPFIND", "/") => Replies.MultiStatus(Replies.Response("/", Replies.Href("d:current-user-principal", home))),
            ("PROPFIND", var path) when path == home && request.Header("Depth") == "0" =>
                Replies.MultiStatus(Replies.Response(home, Replies.Href("card:addressbook-home-set", home))),
            ("PROPFIND", var path) when path == home => Replies.MultiStatus(Replies.Response(book, Replies.AddressBookType, $"<d:displayname>{CardName}</d:displayname>")),
            ("REPORT", _) when request.Body!.Contains("multiget", StringComparison.Ordinal) =>
                Replies.MultiStatus(Replies.Response(book + "card.vcf", Replies.ETag("1"), $"<card:address-data>{card}</card:address-data>")),
            ("REPORT", _) => Replies.MultiStatusWithToken("token-1", Replies.Response(book + "card.vcf", Replies.ETag("1"))),
            ("PUT", _) => Replies.Error(409, "card:no-uid-conflict"),
            ("DELETE", _) => Replies.Status(412),
            ("GET", _) => Replies.Redirect($"https://elsewhere.example.org/{SecretSegment}/"),
            _ => Replies.Status(404),
        });
        var logs = new RecordingLoggerFactory();
        DavConnector connector = DavTesting.Connector(server, loggerFactory: logs);
        var authentication = DavAuthentication.Basic("user@example.com", Password);
        var service = new CardDavService(connector);
        var errors = new List<Exception>();

        CardDavDiscovery discovery = await service.DiscoverAsync(new Uri("https://contacts.example.com/"), null, authentication, null, _cancellationToken);
        using CardDavClient client = service.Open(discovery.Service.Start, authentication);
        CardDavAddressBook addressBook = Assert.Single(discovery.AddressBooks);
        DavChanges changes = await client.GetChangesAsync(new DavCollectionState(addressBook.Href, null, null), new Dictionary<Uri, string>(), _cancellationToken);
        await foreach (IReadOnlyList<DavFetchedResource> batch in client.FetchAsync(addressBook.Href, [.. changes.Changed.Select(m => m.Href)], _cancellationToken))
        {
            Assert.Equal(DavFetchStatus.Fetched, Assert.Single(batch).Status);
        }

        Assert.Equal(DavResourceOutcome.Rejected, (await client.CreateAsync(addressBook.Href, CardDavClient.NewResourceName(), card, _cancellationToken)).Outcome);
        Assert.Equal(DavResourceOutcome.VersionConflict, (await client.DeleteAsync(changes.Changed[0].Href, "\"1\"", _cancellationToken)).Outcome);
        errors.Add(await Assert.ThrowsAsync<DavException>(() => client.GetAsync(changes.Changed[0].Href, _cancellationToken)));
        errors.Add(await Assert.ThrowsAsync<DavException>(() => client.ListAddressBooksAsync(new Uri($"https://contacts.example.com/{SecretSegment}/missing/"), _cancellationToken)));

        string encodedCredentials = Convert.ToBase64String(Encoding.UTF8.GetBytes("user@example.com:" + Password));
        string[] forbidden = [SecretSegment, Password, encodedCredentials, CardName, "BEGIN:VCARD", "elsewhere"];
        Assert.NotEmpty(logs.Entries);
        Assert.Contains(logs.Entries, entry => entry.Contains("OutsideOrigin", StringComparison.Ordinal));
        Assert.Contains(logs.Entries, entry => entry.Contains("NotFound", StringComparison.Ordinal));
        foreach (string text in logs.Entries.Concat(errors.Select(error => error.ToString())))
        {
            Assert.All(forbidden, value => Assert.DoesNotContain(value, text, StringComparison.OrdinalIgnoreCase));
        }
    }
}
