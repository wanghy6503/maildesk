using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Dav;

namespace MailDesk.Infrastructure.Tests.Dav;

/// <summary>
/// 資源的讀取與條件寫入：送出的條件標頭與內容、每一種狀態碼的結果分類、<c>Retry-After</c>、連線失敗與逾時、
/// 伺服器說明的條件、沒有可用 ETag 時需要讀回、單一資源的大小上限，以及新資源名稱的產生。
/// </summary>
public sealed class DavResourceTests
{
    private static readonly Uri Book = new("https://contacts.example.com/u/book/");
    private static readonly Uri Card = new("https://contacts.example.com/u/book/card.vcf");
    private const string Content = "BEGIN:VCARD\r\nVERSION:3.0\r\nUID:card\r\nFN:Card Example\r\nEND:VCARD\r\n";

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Creating_sends_if_none_match_to_the_named_resource_and_returns_the_new_etag()
    {
        var server = new FakeDavServer(_ => WithETag(Replies.Status(201), "\"v1\""));
        using DavClient client = DavTesting.Open(server);

        DavResourceResult result = await client.CreateAsync(Book, "new card.vcf", Content, _cancellationToken);

        Assert.Equal(DavResourceOutcome.Succeeded, result.Outcome);
        Assert.Equal("\"v1\"", result.ETag);
        Assert.False(result.NeedsReadBack);
        Assert.Equal(new Uri("https://contacts.example.com/u/book/new%20card.vcf"), result.Href);
        FakeRequest request = Assert.Single(server.Requests);
        Assert.Equal("PUT", request.Method);
        Assert.Equal(result.Href, request.Uri);
        Assert.Equal("*", request.Header("If-None-Match"));
        Assert.Null(request.Header("If-Match"));
        Assert.Equal("text/vcard; charset=utf-8", request.ContentType);
        Assert.Equal(Content, request.Body);
    }

    [Fact]
    public async Task Updating_and_deleting_send_the_etag_in_if_match()
    {
        var server = new FakeDavServer(request => request.Method == "PUT" ? WithETag(Replies.Status(204), "\"v3\"") : Replies.Status(204));
        using DavClient client = DavTesting.Open(server);

        DavResourceResult updated = await client.UpdateAsync(Card, "\"v2\"", Content, _cancellationToken);
        DavResourceResult deleted = await client.DeleteAsync(Card, "\"v3\"", _cancellationToken);

        Assert.Equal(DavResourceOutcome.Succeeded, updated.Outcome);
        Assert.Equal("\"v3\"", updated.ETag);
        Assert.Equal(DavResourceOutcome.Succeeded, deleted.Outcome);
        Assert.Equal(["\"v2\"", "\"v3\""], server.Requests.Select(r => r.Header("If-Match")));
        Assert.All(server.Requests, r => Assert.Null(r.Header("If-None-Match")));
        Assert.Equal(["PUT", "DELETE"], server.Requests.Select(r => r.Method));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("W/\"weak\"")]
    public async Task A_write_without_a_usable_etag_needs_a_read_back(string? etag)
    {
        var server = new FakeDavServer(_ => etag is null ? Replies.Status(204) : WithETag(Replies.Status(204), etag));
        using DavClient client = DavTesting.Open(server);

        DavResourceResult result = await client.UpdateAsync(Card, "\"v1\"", Content, _cancellationToken);

        Assert.Equal(DavResourceOutcome.Succeeded, result.Outcome);
        Assert.True(result.NeedsReadBack);
        Assert.Equal(etag, result.ETag);
    }

    [Theory]
    [InlineData(412, DavResourceOutcome.VersionConflict)]
    [InlineData(404, DavResourceOutcome.NotFound)]
    [InlineData(410, DavResourceOutcome.NotFound)]
    [InlineData(403, DavResourceOutcome.Rejected)]
    [InlineData(400, DavResourceOutcome.Rejected)]
    [InlineData(405, DavResourceOutcome.Rejected)]
    [InlineData(409, DavResourceOutcome.Rejected)]
    [InlineData(413, DavResourceOutcome.Rejected)]
    [InlineData(415, DavResourceOutcome.Rejected)]
    [InlineData(422, DavResourceOutcome.Rejected)]
    [InlineData(500, DavResourceOutcome.Transient)]
    [InlineData(502, DavResourceOutcome.Transient)]
    [InlineData(503, DavResourceOutcome.Transient)]
    [InlineData(507, DavResourceOutcome.Transient)]
    [InlineData(408, DavResourceOutcome.Transient)]
    [InlineData(429, DavResourceOutcome.Transient)]
    [InlineData(401, DavResourceOutcome.CredentialRejected)]
    public async Task Each_status_of_a_conditional_write_has_its_outcome(int status, DavResourceOutcome expected)
    {
        var server = new FakeDavServer(_ => Replies.Status(status));
        using DavClient client = DavTesting.Open(server);

        DavResourceResult update = await client.UpdateAsync(Card, "\"v1\"", Content, _cancellationToken);
        DavResourceResult delete = await client.DeleteAsync(Card, "\"v1\"", _cancellationToken);

        Assert.All([update, delete], result =>
        {
            Assert.Equal(expected, result.Outcome);
            Assert.Equal(status, result.StatusCode);
            Assert.NotNull(result.Error);
            Assert.Null(result.ETag);
        });
    }

    [Fact]
    public async Task Retry_after_is_read_as_seconds_or_as_a_date()
    {
        var now = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
        var server = new FakeDavServer(request =>
        {
            HttpResponseMessage response = Replies.Status(request.Method == "PUT" ? 503 : 429);
            response.Headers.RetryAfter = request.Method == "PUT"
                ? new RetryConditionHeaderValue(TimeSpan.FromSeconds(30))
                : new RetryConditionHeaderValue(now.AddSeconds(90));
            return response;
        });
        using DavClient client = DavTesting.Open(server, time: new FixedNow(now));

        DavResourceResult seconds = await client.UpdateAsync(Card, "\"v1\"", Content, _cancellationToken);
        DavResourceResult date = await client.DeleteAsync(Card, "\"v1\"", _cancellationToken);

        Assert.Equal(DavResourceOutcome.Transient, seconds.Outcome);
        Assert.Equal(TimeSpan.FromSeconds(30), seconds.RetryAfter);
        Assert.Equal(DavResourceOutcome.Transient, date.Outcome);
        Assert.Equal(TimeSpan.FromSeconds(90), date.RetryAfter);
        Assert.Equal(MailErrorCategory.Server, date.Error?.Category);
    }

    [Fact]
    public async Task Connection_failures_and_timeouts_are_transient()
    {
        var refused = new FakeDavServer(_ => throw new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused (contacts.example.com:443)"));
        var stalled = new FakeDavServer(async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return Replies.Status(204);
        });
        using DavClient refusing = DavTesting.Open(refused);
        using DavClient stalling = DavTesting.Open(stalled, options: new DavOptions { RequestTimeout = TimeSpan.FromMilliseconds(200) });

        DavResourceResult unreachable = await refusing.UpdateAsync(Card, "\"v1\"", Content, _cancellationToken);
        DavResourceResult timedOut = await stalling.DeleteAsync(Card, "\"v1\"", _cancellationToken);

        Assert.Equal(DavResourceOutcome.Transient, unreachable.Outcome);
        Assert.Equal(MailErrorReason.Unreachable, unreachable.Error?.Reason);
        Assert.Null(unreachable.StatusCode);
        Assert.Equal(DavResourceOutcome.Transient, timedOut.Outcome);
        Assert.Equal(MailErrorReason.TimedOut, timedOut.Error?.Reason);
    }

    [Fact]
    public async Task A_rejected_write_names_the_condition_the_server_gave()
    {
        var server = new FakeDavServer(_ => Replies.Error(409, "card:no-uid-conflict"));
        using DavClient client = DavTesting.Open(server);

        DavResourceResult result = await client.CreateAsync(Book, "card.vcf", Content, _cancellationToken);

        Assert.Equal(DavResourceOutcome.Rejected, result.Outcome);
        Assert.Equal("no-uid-conflict", result.Condition);
    }

    [Fact]
    public async Task A_redirect_answering_a_write_is_not_followed()
    {
        var server = new FakeDavServer(_ => Replies.Redirect("https://contacts.example.com/elsewhere/card.vcf"));
        using DavClient client = DavTesting.Open(server);

        DavException error = await Assert.ThrowsAsync<DavException>(() => client.UpdateAsync(Card, "\"v1\"", Content, _cancellationToken));

        Assert.Equal(DavFailure.UnexpectedStatus, error.Failure);
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task A_write_outside_the_origin_is_refused_without_sending_it()
    {
        var server = new FakeDavServer(_ => Replies.Status(204));
        using DavClient client = DavTesting.Open(server);

        DavException error = await Assert.ThrowsAsync<DavException>(() => client.DeleteAsync(new Uri("https://contacts.example.org/card.vcf"), "\"v1\"", _cancellationToken));

        Assert.Equal(DavFailure.OutsideOrigin, error.Failure);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task Reading_returns_the_content_with_crlf_line_endings_and_the_etag()
    {
        var server = new FakeDavServer(_ => WithETag(Replies.Text(200, "\uFEFFBEGIN:VCARD\nVERSION:3.0\rFN:Line\u2028Separator\r\nEND:VCARD\n"), "\"v7\""));
        using DavClient client = DavTesting.Open(server);

        DavResourceResult result = await client.GetAsync(Card, _cancellationToken);

        Assert.Equal(DavResourceOutcome.Succeeded, result.Outcome);
        Assert.Equal("\"v7\"", result.ETag);

        // 只改 CR 與 LF；其他 Unicode 的換行字元是內容的一部分
        Assert.Equal("BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Line\u2028Separator\r\nEND:VCARD\r\n", result.Content);
    }

    [Fact]
    public async Task A_resource_over_the_size_limit_is_too_large_and_has_no_content()
    {
        var server = new FakeDavServer(_ => Replies.Text(200, new string('x', 500)));
        using DavClient client = DavTesting.Open(server, options: new DavOptions { MaxResourceBytes = 100 });

        DavResourceResult result = await client.GetAsync(Card, _cancellationToken);

        Assert.Equal(DavResourceOutcome.TooLarge, result.Outcome);
        Assert.Null(result.Content);
    }

    [Fact]
    public void New_resource_names_are_random_version_4_uuids_with_the_service_extension()
    {
        string card = DavResourceNames.Create(DavServiceKind.CardDav);
        string another = DavResourceNames.Create(DavServiceKind.CardDav);
        string calendar = DavResourceNames.Create(DavServiceKind.CalDav);

        Assert.Matches(new Regex("^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}\\.vcf$"), card);
        Assert.Matches(new Regex("^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}\\.ics$"), calendar);
        Assert.NotEqual(card, another);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a/b.vcf")]
    [InlineData("a\\b.vcf")]
    [InlineData("..")]
    [InlineData(".")]
    public async Task A_resource_name_must_be_a_single_path_segment(string name)
    {
        var server = new FakeDavServer(_ => Replies.Status(201));
        using DavClient client = DavTesting.Open(server);

        await Assert.ThrowsAnyAsync<ArgumentException>(() => client.CreateAsync(Book, name, Content, _cancellationToken));

        Assert.Empty(server.Requests);
    }

    private static HttpResponseMessage WithETag(HttpResponseMessage response, string etag)
    {
        response.Headers.TryAddWithoutValidation("ETag", etag);
        return response;
    }
}
