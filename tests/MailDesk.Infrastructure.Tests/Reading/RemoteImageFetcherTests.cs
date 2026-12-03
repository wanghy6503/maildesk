using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Reading;
using MailDesk.Infrastructure.Tests.Storage.Core;

namespace MailDesk.Infrastructure.Tests.Reading;

public sealed class RemoteImageFetcherTests : IAsyncLifetime
{
    private static readonly MessageId Message = new(41);
    private static readonly MessageId OtherMessage = new(42);

    private readonly TestImageServer _server = new();
    private readonly TestNetwork _network;
    private readonly ManualTimeProvider _time = new(DateTimeOffset.UnixEpoch);
    private readonly RecordingLogger<RemoteImageFetcher> _logger = new();
    private readonly RemoteImageFetcher _fetcher;

    public RemoteImageFetcherTests()
    {
        _network = new TestNetwork(_server);
        _network.Map("images.example.com", "203.0.113.10");
        _network.Map("cdn.example.org", "203.0.113.11");
        _fetcher = new RemoteImageFetcher(_network.Network, _time, _logger);
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        _fetcher.Dispose();
        await _server.DisposeAsync();
    }

    [Fact]
    public async Task An_image_is_fetched_and_its_format_comes_from_the_content_not_the_declared_type()
    {
        byte[] png = ImageBytes.Png(300);
        _server.Route("/logo", TestResponse.Image(png, "image/jpeg"));

        RemoteImageResult result = await FetchAsync("http://images.example.com/logo");

        Assert.Equal(RemoteImageOutcome.Fetched, result.Outcome);
        Assert.Equal("image/png", result.Image!.MediaType);
        Assert.Equal(png, result.Image.Bytes.ToArray());
    }

    [Theory]
    [InlineData("loopback", "127.0.0.1")]
    [InlineData("loopback-v6", "::1")]
    [InlineData("private-10", "10.1.2.3")]
    [InlineData("private-172", "172.20.0.5")]
    [InlineData("private-192", "192.168.1.20")]
    [InlineData("private-v6", "fd12:3456::1")]
    [InlineData("link-local", "169.254.169.254")]
    [InlineData("link-local-v6", "fe80::1")]
    [InlineData("cgnat", "100.64.0.1")]
    [InlineData("multicast", "224.0.0.251")]
    [InlineData("multicast-v6", "ff02::1")]
    [InlineData("broadcast", "255.255.255.255")]
    [InlineData("unspecified", "0.0.0.0")]
    [InlineData("unspecified-v6", "::")]
    [InlineData("mapped", "::ffff:10.0.0.1")]
    [InlineData("mapped-public", "::ffff:203.0.113.10")]
    public async Task A_name_that_resolves_to_a_refused_address_is_refused_without_connecting(string name, string address)
    {
        string host = $"{name}.example.net";
        _network.Map(host, address);

        RemoteImageResult result = await FetchAsync($"http://{host}/pixel.png");

        Assert.Equal(RemoteImageOutcome.Refused, result.Outcome);
        Assert.Empty(_network.ConnectAttempts);
        Assert.Equal(0, _server.Connections);
    }

    [Theory]
    [InlineData("http://127.0.0.1/pixel.png")]
    [InlineData("http://[::1]/pixel.png")]
    [InlineData("http://10.0.0.1/pixel.png")]
    [InlineData("https://169.254.169.254/latest/meta-data")]
    [InlineData("http://[::ffff:192.168.0.1]/pixel.png")]
    public async Task An_address_written_in_the_url_is_checked_the_same_way(string url)
    {
        RemoteImageResult result = await FetchAsync(url);

        Assert.Equal(RemoteImageOutcome.Refused, result.Outcome);
        Assert.Empty(_network.ConnectAttempts);
    }

    [Fact]
    public async Task A_name_that_resolves_to_both_public_and_private_addresses_is_refused()
    {
        _network.Map("mixed.example.net", "203.0.113.20", "192.168.1.5");

        RemoteImageResult result = await FetchAsync("http://mixed.example.net/pixel.png");

        Assert.Equal(RemoteImageOutcome.Refused, result.Outcome);
        Assert.Empty(_network.ConnectAttempts);
    }

    [Theory]
    [InlineData("ftp://images.example.com/pixel.png")]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("http://user:secret@images.example.com/pixel.png")]
    public async Task Other_protocols_and_addresses_with_credentials_are_refused(string url)
    {
        RemoteImageResult result = await FetchAsync(url);

        Assert.Equal(RemoteImageOutcome.Refused, result.Outcome);
        Assert.Empty(_network.ConnectAttempts);
    }

    [Fact]
    public async Task A_redirect_to_a_private_address_is_refused_after_the_first_hop()
    {
        _network.Map("intranet.example.net", "10.20.30.40");
        _server.Route("/start", TestResponse.Redirect("http://intranet.example.net/admin.png"));

        RemoteImageResult result = await FetchAsync("http://images.example.com/start");

        Assert.Equal(RemoteImageOutcome.Refused, result.Outcome);
        Assert.Equal(["/start"], _server.Requests.Select(request => request.Path));
        Assert.All(_network.ConnectAttempts, attempt => Assert.Equal("203.0.113.10", attempt.Address.ToString()));
    }

    [Theory]
    [InlineData("ftp://images.example.com/pixel.png")]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("http://127.0.0.1/pixel.png")]
    public async Task A_redirect_to_another_protocol_or_a_literal_private_address_is_refused(string location)
    {
        _server.Route("/start", TestResponse.Redirect(location));

        RemoteImageResult result = await FetchAsync("http://images.example.com/start");

        Assert.Equal(RemoteImageOutcome.Refused, result.Outcome);
        Assert.Single(_server.Requests);
    }

    [Fact]
    public async Task Three_redirects_are_followed_and_relative_locations_resolve_against_the_current_address()
    {
        _server.Route("/1", TestResponse.Redirect("http://cdn.example.org/2"));
        _server.Route("/2", TestResponse.Redirect("/3"));
        _server.Route("/3", TestResponse.Redirect("4"));
        _server.Route("/4", TestResponse.Image(ImageBytes.Gif89, "image/gif"));

        RemoteImageResult result = await FetchAsync("http://images.example.com/1");

        Assert.Equal(RemoteImageOutcome.Fetched, result.Outcome);
        Assert.Equal(["/1", "/2", "/3", "/4"], _server.Requests.Select(request => request.Path));
        Assert.Equal(["images.example.com", "cdn.example.org", "cdn.example.org", "cdn.example.org"], _server.Requests.Select(request => request.Host));
    }

    [Fact]
    public async Task A_fourth_redirect_is_refused()
    {
        _server.Route("/1", TestResponse.Redirect("/2"));
        _server.Route("/2", TestResponse.Redirect("/3"));
        _server.Route("/3", TestResponse.Redirect("/4"));
        _server.Route("/4", TestResponse.Redirect("/5"));
        _server.Route("/5", TestResponse.Image(ImageBytes.Png()));

        RemoteImageResult result = await FetchAsync("http://images.example.com/1");

        Assert.Equal(RemoteImageOutcome.Refused, result.Outcome);
        Assert.Equal(["/1", "/2", "/3", "/4"], _server.Requests.Select(request => request.Path));
    }

    public static TheoryData<string, string> SupportedFormats() => new()
    {
        { "png", "image/png" },
        { "jpeg", "image/jpeg" },
        { "gif87", "image/gif" },
        { "gif89", "image/gif" },
        { "webp", "image/webp" },
    };

    [Theory]
    [MemberData(nameof(SupportedFormats))]
    public async Task The_four_raster_formats_are_accepted(string format, string mediaType)
    {
        byte[] content = format switch
        {
            "png" => ImageBytes.Png(),
            "jpeg" => ImageBytes.Jpeg,
            "gif87" => ImageBytes.Gif87,
            "gif89" => ImageBytes.Gif89,
            _ => ImageBytes.WebP,
        };
        _server.Route("/image", TestResponse.Image(content, "image/x-anything"));

        RemoteImageResult result = await FetchAsync("http://images.example.com/image");

        Assert.Equal(RemoteImageOutcome.Fetched, result.Outcome);
        Assert.Equal(mediaType, result.Image!.MediaType);
    }

    public static TheoryData<string, string> RejectedContent() => new()
    {
        { "html", "image/png" },
        { "svg", "image/png" },
        { "svg", "image/svg+xml" },
        { "png", "image/svg+xml" },
        { "png", "text/html" },
        { "png", "application/octet-stream" },
        { "empty", "image/png" },
    };

    [Theory]
    [MemberData(nameof(RejectedContent))]
    public async Task Content_that_is_not_one_of_the_four_formats_or_not_declared_as_an_image_is_refused(string content, string declared)
    {
        byte[] body = content switch
        {
            "html" => ImageBytes.Html,
            "svg" => ImageBytes.Svg,
            "png" => ImageBytes.Png(),
            _ => [],
        };
        _server.Route("/image", TestResponse.Image(body, declared));

        RemoteImageResult result = await FetchAsync("http://images.example.com/image");

        Assert.Equal(RemoteImageOutcome.Refused, result.Outcome);
        Assert.Null(result.Image);
    }

    [Fact]
    public async Task An_image_of_exactly_five_megabytes_is_accepted()
    {
        _server.Route("/big", TestResponse.Image(ImageBytes.Png(RemoteImageFetcher.MaxBytes)));

        RemoteImageResult result = await FetchAsync("http://images.example.com/big");

        Assert.Equal(RemoteImageOutcome.Fetched, result.Outcome);
        Assert.Equal(RemoteImageFetcher.MaxBytes, result.Image!.Bytes.Length);
    }

    [Fact]
    public async Task A_body_that_grows_past_five_megabytes_is_abandoned_while_reading()
    {
        const long offered = 64L * 1024 * 1024;
        _server.Route("/endless", new TestResponse(200, [], "image/png") { StreamBytes = offered });

        RemoteImageResult result = await FetchAsync("http://images.example.com/endless");

        Assert.Equal(RemoteImageOutcome.Refused, result.Outcome);

        // 伺服器在用戶端中止後寫入失敗；作業系統的傳送與接收緩衝區還能吸收一些，但遠少於全部的內容
        await WaitUntilAsync(() => _server.ActiveRequests == 0);
        Assert.InRange(_server.StreamedBytes, RemoteImageFetcher.MaxBytes - (64 * 1024), offered / 4);
    }

    [Fact]
    public async Task A_declared_length_over_five_megabytes_is_refused_before_reading()
    {
        _server.Route("/declared", TestResponse.Image(ImageBytes.Png()) with { DeclaredLength = RemoteImageFetcher.MaxBytes + 1L });

        RemoteImageResult result = await FetchAsync("http://images.example.com/declared");

        Assert.Equal(RemoteImageOutcome.Refused, result.Outcome);
    }

    [Fact]
    public async Task A_server_that_does_not_answer_within_fifteen_seconds_times_out()
    {
        var never = new TaskCompletionSource();
        _server.Route("/slow", TestResponse.Image(ImageBytes.Png()) with { Hold = never.Task });

        Task<RemoteImageResult> fetch = FetchAsync("http://images.example.com/slow");
        await WaitUntilAsync(() => _server.ActiveRequests == 1);
        _time.Advance(TimeSpan.FromSeconds(14));
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(fetch.IsCompleted);

        _time.Advance(TimeSpan.FromSeconds(1));
        RemoteImageResult result = await fetch;

        Assert.Equal(RemoteImageOutcome.TimedOut, result.Outcome);
        never.SetResult();
    }

    [Fact]
    public async Task A_server_error_is_a_failure()
    {
        _server.Route("/broken", new TestResponse(500, [], "text/plain"));

        Assert.Equal(RemoteImageOutcome.Failed, (await FetchAsync("http://images.example.com/broken")).Outcome);
        Assert.Equal(RemoteImageOutcome.Failed, (await FetchAsync("http://unknown.example.com/pixel.png")).Outcome);
    }

    [Fact]
    public async Task The_same_address_for_the_same_message_is_fetched_once_and_other_messages_fetch_their_own()
    {
        _server.Route("/logo", TestResponse.Image(ImageBytes.Png()));

        RemoteImageResult first = await FetchAsync("http://images.example.com/logo");
        RemoteImageResult again = await FetchAsync("http://images.example.com/logo");
        RemoteImageResult other = await _fetcher.FetchAsync(OtherMessage, new Uri("http://images.example.com/logo"), TestContext.Current.CancellationToken);

        Assert.Equal(RemoteImageOutcome.Fetched, again.Outcome);
        Assert.Equal(first.Image!.Bytes.ToArray(), again.Image!.Bytes.ToArray());
        Assert.Equal(RemoteImageOutcome.Fetched, other.Outcome);
        Assert.Equal(2, _server.Requests.Count);
    }

    [Fact]
    public async Task Simultaneous_requests_for_the_same_image_share_one_fetch()
    {
        var release = new TaskCompletionSource();
        _server.Route("/logo", TestResponse.Image(ImageBytes.Png()) with { Hold = release.Task });

        Task<RemoteImageResult>[] fetches = [.. Enumerable.Range(0, 5).Select(_ => FetchAsync("http://images.example.com/logo"))];
        await WaitUntilAsync(() => _server.ActiveRequests == 1);
        release.SetResult();
        RemoteImageResult[] results = await Task.WhenAll(fetches);

        Assert.All(results, result => Assert.Equal(RemoteImageOutcome.Fetched, result.Outcome));
        Assert.Single(_server.Requests);
    }

    [Fact]
    public async Task Refusals_are_remembered_but_failures_are_fetched_again()
    {
        _server.Route("/vector", TestResponse.Image(ImageBytes.Svg, "image/svg+xml"));
        _server.Route("/broken", new TestResponse(503, [], "text/plain"));

        await FetchAsync("http://images.example.com/vector");
        await FetchAsync("http://images.example.com/vector");
        await FetchAsync("http://images.example.com/broken");
        await FetchAsync("http://images.example.com/broken");

        Assert.Equal(["/vector", "/broken", "/broken"], _server.Requests.Select(request => request.Path));
    }

    [Fact]
    public async Task No_cookie_credential_or_origin_information_is_sent_and_the_user_agent_is_fixed()
    {
        _server.Route("/first", TestResponse.Image(ImageBytes.Png()) with { Headers = [("Set-Cookie", "tracker=abc123; Path=/")] });
        _server.Route("/second", TestResponse.Image(ImageBytes.Png()));

        await FetchAsync("http://images.example.com/first");
        await FetchAsync("http://images.example.com/second");

        Assert.Equal(2, _server.Requests.Count);
        Assert.All(_server.Requests, request =>
        {
            Assert.Null(request.Header("Cookie"));
            Assert.Null(request.Header("Authorization"));
            Assert.Null(request.Header("Referer"));
            Assert.Null(request.Header("Origin"));
            Assert.Equal(RemoteImageFetcher.UserAgent, request.Header("User-Agent"));
            Assert.Equal("image/png, image/jpeg, image/gif, image/webp", request.Header("Accept"));
        });
    }

    [Fact]
    public async Task At_most_six_images_are_fetched_at_the_same_time()
    {
        var release = new TaskCompletionSource();
        for (int i = 0; i < 10; i++)
        {
            _server.Route($"/image-{i}", TestResponse.Image(ImageBytes.Png()) with { Hold = release.Task });
        }

        Task<RemoteImageResult>[] fetches = [.. Enumerable.Range(0, 10).Select(i => FetchAsync($"http://images.example.com/image-{i}"))];
        await WaitUntilAsync(() => _server.ActiveRequests == RemoteImageFetcher.MaxConcurrentFetches);
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Equal(RemoteImageFetcher.MaxConcurrentFetches, _server.ActiveRequests);

        release.SetResult();
        RemoteImageResult[] results = await Task.WhenAll(fetches);

        Assert.All(results, result => Assert.Equal(RemoteImageOutcome.Fetched, result.Outcome));
        Assert.Equal(RemoteImageFetcher.MaxConcurrentFetches, _server.MaxConcurrentRequests);
        Assert.Equal(10, _server.Requests.Count);
    }

    [Fact]
    public async Task A_cancelled_wait_throws_and_does_not_affect_others_waiting_for_the_same_image()
    {
        var release = new TaskCompletionSource();
        _server.Route("/logo", TestResponse.Image(ImageBytes.Png()) with { Hold = release.Task });
        using var cancellation = new CancellationTokenSource();

        Task<RemoteImageResult> cancelled = _fetcher.FetchAsync(Message, new Uri("http://images.example.com/logo"), cancellation.Token);
        Task<RemoteImageResult> other = FetchAsync("http://images.example.com/logo");
        await WaitUntilAsync(() => _server.ActiveRequests == 1);
        await cancellation.CancelAsync();
        release.SetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.Equal(RemoteImageOutcome.Fetched, (await other).Outcome);
    }

    [Fact]
    public async Task The_log_names_the_message_and_the_reason_but_never_the_address()
    {
        _network.Map("intranet.example.net", "10.20.30.40");

        await FetchAsync("http://intranet.example.net/secret-path.png");

        LogEntry entry = Assert.Single(_logger.Entries);
        Assert.Contains("41", entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("intranet", entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-path", entry.Message, StringComparison.Ordinal);
    }

    private Task<RemoteImageResult> FetchAsync(string url) =>
        _fetcher.FetchAsync(Message, new Uri(url), TestContext.Current.CancellationToken);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("The condition was not reached within 10 seconds.");
            }

            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }
}
