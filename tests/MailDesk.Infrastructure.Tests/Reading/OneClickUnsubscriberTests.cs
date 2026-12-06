using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Reading;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Reading;

/// <summary>一鍵退訂對本機 HTTP 測試伺服器送出的請求與結果。</summary>
public sealed class OneClickUnsubscriberTests : IAsyncDisposable
{
    private const string Path = "/u/opaque-token-1";
    private const string Host = "lists.example.com";

    private readonly UnsubscribeTestServer _server = new();
    private readonly ManualTimeProvider _time = new(DateTimeOffset.UnixEpoch);
    private readonly RecordingLogger<OneClickUnsubscriber> _logger = new();
    private readonly ConcurrentQueue<IPEndPoint> _connectAttempts = new();
    private readonly OneClickUnsubscriber _unsubscriber;

    public OneClickUnsubscriberTests()
    {
        _unsubscriber = new OneClickUnsubscriber(OneClickUnsubscriber.CreateHttpClient(new RemoteImageNetwork(ResolveAsync, ConnectAsync)), _time, _logger);
    }

    public async ValueTask DisposeAsync()
    {
        _unsubscriber.Dispose();
        await _server.DisposeAsync();
    }

    [Fact]
    public async Task The_request_is_a_post_with_the_one_click_body_and_no_other_headers()
    {
        _server.Route(Path, new UnsubscribeResponse(200));

        OneClickUnsubscribeResult result = await _unsubscriber.UnsubscribeAsync(Url(_server.Port, Path), TestContext.Current.CancellationToken);

        Assert.Equal(new OneClickUnsubscribeResult(OneClickUnsubscribeOutcome.Succeeded, 200), result);
        UnsubscribeRequest request = Assert.Single(_server.Requests);
        Assert.Equal("POST", request.Method);
        Assert.Equal(Path, request.Path);
        Assert.Equal("List-Unsubscribe=One-Click", request.Body);
        Assert.Equal("application/x-www-form-urlencoded", request.Header("Content-Type"));
        Assert.Equal("26", request.Header("Content-Length"));
        Assert.Equal(RemoteImageFetcher.UserAgent, request.Header("User-Agent"));
        Assert.Equal(["content-length", "content-type", "host", "user-agent"], request.HeaderNames);
    }

    [Fact]
    public async Task A_cookie_set_by_the_server_is_never_sent_back()
    {
        _server.Route(Path, new UnsubscribeResponse(200) { Headers = [("Set-Cookie", "session=tracked; Path=/")] });

        await _unsubscriber.UnsubscribeAsync(Url(_server.Port, Path), TestContext.Current.CancellationToken);
        await _unsubscriber.UnsubscribeAsync(Url(_server.Port, Path), TestContext.Current.CancellationToken);

        Assert.Equal(2, _server.Requests.Count);
        Assert.All(_server.Requests, request => Assert.Null(request.Header("Cookie")));
    }

    [Theory]
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(303)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task A_redirect_is_not_followed_and_counts_as_a_failure(int status)
    {
        _server.Route(Path, new UnsubscribeResponse(status) { Headers = [("Location", "/landing")] });
        _server.Route("/landing", new UnsubscribeResponse(200));

        OneClickUnsubscribeResult result = await _unsubscriber.UnsubscribeAsync(Url(_server.Port, Path), TestContext.Current.CancellationToken);

        Assert.Equal(new OneClickUnsubscribeResult(OneClickUnsubscribeOutcome.Redirected, status), result);
        Assert.Equal([Path], _server.Requests.Select(request => request.Path));
    }

    [Theory]
    [InlineData(200, OneClickUnsubscribeOutcome.Succeeded)]
    [InlineData(202, OneClickUnsubscribeOutcome.Succeeded)]
    [InlineData(204, OneClickUnsubscribeOutcome.Succeeded)]
    [InlineData(400, OneClickUnsubscribeOutcome.Refused)]
    [InlineData(404, OneClickUnsubscribeOutcome.Refused)]
    [InlineData(410, OneClickUnsubscribeOutcome.Refused)]
    [InlineData(500, OneClickUnsubscribeOutcome.Refused)]
    [InlineData(503, OneClickUnsubscribeOutcome.Refused)]
    public async Task Only_a_2xx_status_is_a_success(int status, OneClickUnsubscribeOutcome expected)
    {
        _server.Route(Path, new UnsubscribeResponse(status));

        OneClickUnsubscribeResult result = await _unsubscriber.UnsubscribeAsync(Url(_server.Port, Path), TestContext.Current.CancellationToken);

        Assert.Equal(new OneClickUnsubscribeResult(expected, status), result);
    }

    [Fact]
    public async Task No_response_within_ten_seconds_is_a_timeout()
    {
        var never = new TaskCompletionSource();
        _server.Route(Path, new UnsubscribeResponse(200) { Hold = never.Task });
        CancellationToken token = TestContext.Current.CancellationToken;

        Task<OneClickUnsubscribeResult> pending = _unsubscriber.UnsubscribeAsync(Url(_server.Port, Path), token);
        await _server.WaitForRequestAsync(token);
        _time.Advance(OneClickUnsubscriber.Timeout - TimeSpan.FromMilliseconds(1));
        Assert.False(pending.IsCompleted);
        _time.Advance(TimeSpan.FromMilliseconds(1));

        Assert.Equal(new OneClickUnsubscribeResult(OneClickUnsubscribeOutcome.TimedOut), await pending.WaitAsync(token));
        Assert.Equal(TimeSpan.FromSeconds(10), OneClickUnsubscriber.Timeout);
        never.SetResult();
    }

    [Fact]
    public async Task A_server_that_cannot_be_reached_is_reported_as_unreachable()
    {
        int closedPort;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            closedPort = ((IPEndPoint)probe.LocalEndpoint).Port;
        }

        OneClickUnsubscribeResult result = await _unsubscriber.UnsubscribeAsync(Url(closedPort, "/u"), TestContext.Current.CancellationToken);

        Assert.Equal(new OneClickUnsubscribeResult(OneClickUnsubscribeOutcome.Unreachable), result);
    }

    [Theory]
    [InlineData("http://127.0.0.1:{0}/u")]
    [InlineData("http://10.0.0.8:{0}/u")]
    [InlineData("http://internal.example.com:{0}/u")]
    public async Task A_target_on_a_private_or_loopback_address_is_never_contacted(string template)
    {
        _server.Route("/u", new UnsubscribeResponse(200));

        OneClickUnsubscribeResult result = await _unsubscriber.UnsubscribeAsync(
            new Uri(string.Format(CultureInfo.InvariantCulture, template, _server.Port)),
            TestContext.Current.CancellationToken);

        Assert.Equal(new OneClickUnsubscribeResult(OneClickUnsubscribeOutcome.Unreachable), result);
        Assert.Empty(_connectAttempts);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task The_caller_can_cancel_while_waiting()
    {
        var never = new TaskCompletionSource();
        _server.Route(Path, new UnsubscribeResponse(200) { Hold = never.Task });
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        Task<OneClickUnsubscribeResult> pending = _unsubscriber.UnsubscribeAsync(Url(_server.Port, Path), cancellation.Token);
        await _server.WaitForRequestAsync(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        never.SetResult();
    }

    [Theory]
    [InlineData("ftp://lists.example.com/u")]
    [InlineData("mailto:leave@example.com")]
    [InlineData("https://user:secret@lists.example.com/u")]
    public async Task A_target_that_is_not_a_plain_web_address_is_rejected(string target)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _unsubscriber.UnsubscribeAsync(new Uri(target), TestContext.Current.CancellationToken));

        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task The_log_has_the_outcome_but_never_the_address()
    {
        _server.Route(Path, new UnsubscribeResponse(410));

        await _unsubscriber.UnsubscribeAsync(Url(_server.Port, Path), TestContext.Current.CancellationToken);

        string message = Assert.Single(_logger.Entries).Message;
        Assert.Contains("Refused", message, StringComparison.Ordinal);
        Assert.Contains("410", message, StringComparison.Ordinal);
        Assert.DoesNotContain("opaque-token", message, StringComparison.Ordinal);
        Assert.DoesNotContain(Host, message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_registration_provides_one_shared_unsubscriber()
    {
        var services = new ServiceCollection();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddOneClickUnsubscribe();
        using ServiceProvider provider = services.BuildServiceProvider();

        IOneClickUnsubscriber first = provider.GetRequiredService<IOneClickUnsubscriber>();

        Assert.IsType<OneClickUnsubscriber>(first);
        Assert.Same(first, provider.GetRequiredService<IOneClickUnsubscriber>());
    }
    /// <summary>
    /// 退訂網址：主機名稱解析成公開的測試位址，連線時導向本機的測試伺服器，所以位址的檢查照常進行。
    /// </summary>
    private static Uri Url(int port, string path) => new($"http://{Host}:{port.ToString(CultureInfo.InvariantCulture)}{path}");

    private static ValueTask<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken) => host switch
    {
        Host => ValueTask.FromResult<IPAddress[]>([IPAddress.Parse("203.0.113.20")]),
        "internal.example.com" => ValueTask.FromResult<IPAddress[]>([IPAddress.Parse("203.0.113.21"), IPAddress.Parse("192.168.1.5")]),
        _ => ValueTask.FromException<IPAddress[]>(new SocketException((int)SocketError.HostNotFound)),
    };

    private async ValueTask<Stream> ConnectAsync(IPEndPoint endpoint, CancellationToken cancellationToken)
    {
        _connectAttempts.Enqueue(endpoint);
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, endpoint.Port), cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
