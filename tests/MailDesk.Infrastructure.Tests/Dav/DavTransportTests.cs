using System.Net.Http.Headers;
using System.Text;
using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Dav;

namespace MailDesk.Infrastructure.Tests.Dav;

/// <summary>
/// DAV 傳輸的安全規則與錯誤分類：只送往 https 與服務的來源（可註冊網域，IP 位址時是位址本身）、自己處理轉址、
/// 帳密只附在通過檢查的請求上、XML 禁止文件類型宣告、回應大小與逾時的上限。
/// </summary>
public sealed class DavTransportTests
{
    private static readonly string[] DisplayName = ["<d:displayname>Book</d:displayname>"];

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_http_url_is_refused_before_anything_is_sent()
    {
        var server = new FakeDavServer(_ => Replies.MultiStatus());
        DavConnector connector = DavTesting.Connector(server);

        DavException origin = Assert.Throws<DavException>(() => connector.Open(DavServiceKind.CardDav, new Uri("http://contacts.example.com/"), DavTesting.Basic()));
        using DavClient client = connector.Open(DavServiceKind.CardDav, DavTesting.Origin, DavTesting.Basic());
        DavException request = await Assert.ThrowsAsync<DavException>(() =>
            client.PropfindAsync(new Uri("http://contacts.example.com/book/"), 0, [DavNames.DisplayName], _cancellationToken));
        var dns = new FakeDns();
        DavException discovery = await Assert.ThrowsAsync<DavException>(() => DavTesting.Connector(server, dns: dns).DiscoverAsync(
            new DavDiscoveryRequest(DavServiceKind.CardDav, new Uri("http://contacts.example.com/"), "example.com"), DavTesting.Basic(), null, _cancellationToken));

        Assert.All([origin, request, discovery], ex => Assert.Equal(DavFailure.HttpsRequired, ex.Failure));
        Assert.Equal(MailErrorCategory.Policy, request.Error.Category);
        Assert.Empty(server.Requests);
        Assert.Empty(dns.Queries);
    }

    [Fact]
    public async Task A_redirect_to_http_is_not_followed_and_fails()
    {
        var server = new FakeDavServer(_ => Replies.Redirect("http://contacts.example.com/next/"));
        using DavClient client = DavTesting.Open(server);

        DavException error = await Assert.ThrowsAsync<DavException>(() => client.PropfindAsync(DavTesting.Origin, 0, [DavNames.DisplayName], _cancellationToken));

        Assert.Equal(DavFailure.HttpsRequired, error.Failure);
        FakeRequest only = Assert.Single(server.Requests);
        Assert.Equal(DavTesting.Origin, only.Uri);
    }

    [Theory]
    [InlineData("https://contacts.example.org/")]
    [InlineData("https://example.com.attacker.example.net/")]
    [InlineData("https://user:secret@contacts.example.com/")]
    public async Task A_redirect_outside_the_registrable_domain_fails_and_the_credentials_never_go_there(string location)
    {
        var server = new FakeDavServer(_ => Replies.Redirect(location, 302));
        using DavClient client = DavTesting.Open(server);

        DavException error = await Assert.ThrowsAsync<DavException>(() => client.PropfindAsync(DavTesting.Origin, 0, [DavNames.DisplayName], _cancellationToken));

        Assert.Equal(DavFailure.OutsideOrigin, error.Failure);
        Assert.Equal(MailErrorReason.AccessBlocked, error.Error.Reason);
        Assert.All(server.Requests, request => Assert.Equal("contacts.example.com", request.Uri.Host));
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task A_split_host_under_the_same_registrable_domain_is_followed_with_the_credentials()
    {
        var server = new FakeDavServer(request => request.Uri.Host == "contacts.example.com"
            ? Replies.Redirect("https://p12-contacts.example.com/home/", 307)
            : Replies.MultiStatus(Replies.Response("book/", DisplayName)));
        using DavClient client = DavTesting.Open(server);

        DavMultiStatus status = await client.PropfindAsync(DavTesting.Origin, 0, [DavNames.DisplayName], _cancellationToken);

        Assert.Equal(2, server.Requests.Count);
        Assert.Equal(new Uri("https://p12-contacts.example.com/home/"), server.Requests[1].Uri);
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("user@example.com:fictional-password")), server.Requests[1].Authorization);
        Assert.Equal("PROPFIND", server.Requests[1].Method);

        // 回應中的相對網址以回應它的網址（轉址之後）為基底
        Assert.Equal(new Uri("https://p12-contacts.example.com/home/"), status.RequestUri);
        Assert.Equal(new Uri("https://p12-contacts.example.com/home/book/"), Assert.Single(status.Responses).Href);
    }

    [Fact]
    public async Task More_than_five_redirects_fail()
    {
        int hops = 0;
        var server = new FakeDavServer(_ => Replies.Redirect($"/loop{Interlocked.Increment(ref hops)}/", 302));
        using DavClient client = DavTesting.Open(server);

        DavException error = await Assert.ThrowsAsync<DavException>(() => client.PropfindAsync(DavTesting.Origin, 0, [DavNames.DisplayName], _cancellationToken));

        Assert.Equal(DavFailure.TooManyRedirects, error.Failure);
        Assert.Equal(6, server.Requests.Count);
    }

    [Fact]
    public async Task An_ip_address_origin_accepts_only_the_same_address()
    {
        // 兩個位址的最後兩段相同；以可註冊網域的規則比較會被誤判為同一個來源
        var server = new FakeDavServer(_ => Replies.Redirect("https://10.0.0.1/"));
        using DavClient client = DavTesting.Open(server, origin: new Uri("https://127.0.0.1:8443/"));

        DavException error = await Assert.ThrowsAsync<DavException>(() =>
            client.PropfindAsync(new Uri("https://127.0.0.1:8443/"), 0, [DavNames.DisplayName], _cancellationToken));

        Assert.Equal(DavFailure.OutsideOrigin, error.Failure);
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task A_response_with_a_document_type_declaration_is_rejected()
    {
        var server = new FakeDavServer(_ => Replies.Xml(
            System.Net.HttpStatusCode.MultiStatus,
            "<?xml version=\"1.0\"?><!DOCTYPE d:multistatus [<!ENTITY name \"expanded\">]><d:multistatus xmlns:d=\"DAV:\"><d:response><d:href>&name;</d:href></d:response></d:multistatus>"));
        using DavClient client = DavTesting.Open(server);

        DavException error = await Assert.ThrowsAsync<DavException>(() => client.PropfindAsync(DavTesting.Origin, 1, [DavNames.DisplayName], _cancellationToken));

        Assert.Equal(DavFailure.InvalidResponse, error.Failure);
        Assert.Equal(MailErrorCategory.Protocol, error.Error.Category);
    }

    [Fact]
    public async Task A_response_over_the_size_limit_is_aborted_as_a_data_error()
    {
        string[] many = [.. Enumerable.Range(0, 100).Select(i => Replies.Response($"/book/{i}.vcf", Replies.ETag(i.ToString(System.Globalization.CultureInfo.InvariantCulture))))];
        var server = new FakeDavServer(_ => Replies.MultiStatus(many));
        using DavClient client = DavTesting.Open(server, options: new DavOptions { MaxResponseBytes = 2048 });

        DavException error = await Assert.ThrowsAsync<DavException>(() => client.PropfindAsync(DavTesting.Origin, 1, [DavNames.GetETag], _cancellationToken));

        Assert.Equal(DavFailure.ResponseTooLarge, error.Failure);
        Assert.Equal(MailErrorCategory.Data, error.Error.Category);
    }

    [Fact]
    public async Task A_request_past_the_timeout_fails_as_a_network_timeout()
    {
        var server = new FakeDavServer(async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return Replies.MultiStatus();
        });
        using DavClient client = DavTesting.Open(server, options: new DavOptions { RequestTimeout = TimeSpan.FromMilliseconds(200) });

        DavException error = await Assert.ThrowsAsync<DavException>(() => client.PropfindAsync(DavTesting.Origin, 0, [DavNames.DisplayName], _cancellationToken));

        Assert.Equal(DavFailure.Network, error.Failure);
        Assert.Equal(MailErrorReason.TimedOut, error.Error.Reason);
    }

    [Fact]
    public async Task Every_request_asks_for_the_bearer_token_again_so_a_rejected_token_can_be_replaced()
    {
        var server = new FakeDavServer(request => request.Authorization == "Bearer token-2" ? Replies.MultiStatus() : Replies.Status(401));
        int issued = 0;
        var authentication = DavAuthentication.Bearer(_ => ValueTask.FromResult($"token-{Interlocked.Increment(ref issued)}"));
        using DavClient client = DavTesting.Connector(server).Open(DavServiceKind.CardDav, DavTesting.Origin, authentication);

        DavException rejected = await Assert.ThrowsAsync<DavException>(() => client.PropfindAsync(DavTesting.Origin, 0, [DavNames.DisplayName], _cancellationToken));
        await client.PropfindAsync(DavTesting.Origin, 0, [DavNames.DisplayName], _cancellationToken);

        Assert.Equal(DavFailure.CredentialRejected, rejected.Failure);
        Assert.Equal(MailErrorReason.CredentialRejected, rejected.Error.Reason);
        Assert.Equal(401, rejected.StatusCode);
        Assert.Equal(["Bearer token-1", "Bearer token-2"], server.Requests.Select(r => r.Authorization));
    }

    [Fact]
    public async Task A_server_error_is_retryable_and_carries_retry_after()
    {
        var server = new FakeDavServer(_ =>
        {
            HttpResponseMessage response = Replies.Status(503);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(120));
            return response;
        });
        using DavClient client = DavTesting.Open(server);

        DavException error = await Assert.ThrowsAsync<DavException>(() => client.PropfindAsync(DavTesting.Origin, 0, [DavNames.DisplayName], _cancellationToken));

        Assert.Equal(DavFailure.ServerUnavailable, error.Failure);
        Assert.Equal(MailErrorCategory.Server, error.Error.Category);
        Assert.Equal(TimeSpan.FromSeconds(120), error.RetryAfter);
    }

    [Fact]
    public async Task A_missing_collection_is_not_found()
    {
        var server = new FakeDavServer(_ => Replies.Status(404));
        using DavClient client = DavTesting.Open(server);

        DavException error = await Assert.ThrowsAsync<DavException>(() => client.PropfindAsync(new Uri(DavTesting.Origin, "gone/"), 0, [DavNames.DisplayName], _cancellationToken));

        Assert.Equal(DavFailure.NotFound, error.Failure);
        Assert.Equal(MailErrorCategory.Data, error.Error.Category);
    }

    [Fact]
    public async Task Escaped_and_unescaped_hrefs_name_the_same_resource()
    {
        var server = new FakeDavServer(_ => Replies.MultiStatus(Replies.Response("/user%40example.com/my%20book/", DisplayName)));
        using DavClient client = DavTesting.Open(server);

        DavMultiStatus status = await client.PropfindAsync(DavTesting.Origin, 1, [DavNames.DisplayName], _cancellationToken);

        DavResponse? found = status.Find(new Uri("https://contacts.example.com/user@example.com/my book"));
        Assert.NotNull(found);
        Assert.Equal("Book", found.Text(DavNames.DisplayName));
        Assert.Equal(new Uri("https://contacts.example.com/user%40example.com/my%20book/"), found.Href);
    }

    [Fact]
    public async Task Requests_carry_depth_and_an_xml_body()
    {
        var server = new FakeDavServer(_ => Replies.MultiStatus());
        using DavClient client = DavTesting.Open(server);

        await client.PropfindAsync(DavTesting.Origin, 1, [DavNames.DisplayName, DavNames.GetCTag], _cancellationToken);

        FakeRequest request = Assert.Single(server.Requests);
        Assert.Equal("1", request.Header("Depth"));
        Assert.Equal("application/xml; charset=utf-8", request.ContentType);
        Assert.Contains("propfind", request.Body, StringComparison.Ordinal);
        Assert.Contains("getctag", request.Body, StringComparison.Ordinal);
    }
}
