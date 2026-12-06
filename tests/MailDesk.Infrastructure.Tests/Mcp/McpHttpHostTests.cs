using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using MailDesk.Infrastructure.Mcp;

namespace MailDesk.Infrastructure.Tests.Mcp;

/// <summary>
/// MCP 端點的防護，以本機的 HTTP 請求驗證：只綁回送位址、<c>Host</c> 與 <c>Origin</c>、權杖、本文大小、方法、
/// 同時的工作階段數與回應時間的上限。被拒絕的請求不會到達工具。
/// </summary>
public sealed class McpHttpHostTests : IAsyncLifetime
{
    private const string Token = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private readonly RecordingMailboxTools _tools = new();
    private readonly HttpClient _client = McpHttp.Client();
    private McpHttpHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await McpHttp.StartHostAsync(_tools, () => Token);

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        _client.Dispose();
    }

    [Fact]
    public void The_server_listens_on_the_loopback_address_only()
    {
        IPEndPoint[] listeners = [.. IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Where(endpoint => endpoint.Port == _host.Port)];

        Assert.Equal(IPAddress.Loopback, Assert.Single(listeners).Address);
    }

    [Fact]
    public async Task A_request_with_the_loopback_host_the_token_and_no_origin_starts_a_session()
    {
        using HttpResponseMessage response = await _client.SendAsync(McpHttp.Post(_host.Port, McpHttp.Initialize, Token), McpHttp.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Single(response.Headers.GetValues("Mcp-Session-Id"));
        Assert.Contains("\"serverInfo\":{\"name\":\"MailDesk\"", await response.Content.ReadAsStringAsync(McpHttp.Token), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("localhost:{0}")]
    [InlineData("LOCALHOST:{0}")]
    public async Task The_localhost_name_with_the_port_is_an_accepted_host(string host)
    {
        using HttpRequestMessage request = McpHttp.Post(_host.Port, McpHttp.Initialize, Token);
        request.Headers.Host = string.Format(System.Globalization.CultureInfo.InvariantCulture, host, _host.Port);

        using HttpResponseMessage response = await _client.SendAsync(request, McpHttp.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("evil.example.com:{0}")]
    [InlineData("example.com")]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    [InlineData("127.0.0.1:1")]
    [InlineData("127.0.0.2:{0}")]
    [InlineData("[::1]:{0}")]
    public async Task Requests_with_any_other_host_are_rejected_before_they_reach_the_tools(string host)
    {
        using HttpRequestMessage request = McpHttp.Post(_host.Port, McpHttp.Initialize, Token);
        request.Headers.Host = string.Format(System.Globalization.CultureInfo.InvariantCulture, host, _host.Port);

        using HttpResponseMessage response = await _client.SendAsync(request, McpHttp.Token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.False(response.Headers.Contains("Mcp-Session-Id"));
        Assert.Equal(0, _host.Sessions);
    }

    [Theory]
    [InlineData("http://evil.example.com")]
    [InlineData("https://example.org")]
    [InlineData("http://192.168.1.20:3000")]
    [InlineData("http://localhost.example.net")]
    [InlineData("null")]
    [InlineData("file://")]
    public async Task Requests_from_a_web_page_that_is_not_on_this_computer_are_rejected(string origin)
    {
        using HttpRequestMessage request = McpHttp.Post(_host.Port, McpHttp.Initialize, Token);
        request.Headers.Add("Origin", origin);

        using HttpResponseMessage response = await _client.SendAsync(request, McpHttp.Token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, _host.Sessions);
    }

    [Theory]
    [InlineData("http://localhost:5173")]
    [InlineData("http://127.0.0.1")]
    [InlineData("https://127.0.0.5:8443")]
    [InlineData("http://[::1]:8080")]
    public async Task Requests_from_a_loopback_origin_are_accepted(string origin)
    {
        using HttpRequestMessage request = McpHttp.Post(_host.Port, McpHttp.Initialize, Token);
        request.Headers.Add("Origin", origin);

        using HttpResponseMessage response = await _client.SendAsync(request, McpHttp.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Bearer")]
    [InlineData("Bearer wrong")]
    [InlineData("Bearer 0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdee")]
    [InlineData("Bearer 0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0")]
    [InlineData("Basic 0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    public async Task Requests_without_the_right_bearer_token_are_rejected(string? authorization)
    {
        using HttpRequestMessage request = McpHttp.Post(_host.Port, McpHttp.Initialize, null);
        if (authorization is not null)
        {
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
        }

        using HttpResponseMessage response = await _client.SendAsync(request, McpHttp.Token);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
        Assert.Equal(0, _host.Sessions);
    }

    [Fact]
    public async Task The_token_is_read_for_every_request_so_a_new_token_replaces_the_old_one_at_once()
    {
        string current = Token;
        await using McpHttpHost host = await McpHttp.StartHostAsync(_tools, () => current);
        string session = await McpHttp.StartSessionAsync(_client, host.Port, Token);

        current = new string('a', 64);
        using HttpResponseMessage old = await _client.SendAsync(McpHttp.Post(host.Port, """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", Token, session), McpHttp.Token);
        using HttpResponseMessage renewed = await _client.SendAsync(McpHttp.Post(host.Port, """{"jsonrpc":"2.0","id":3,"method":"tools/list"}""", current, session), McpHttp.Token);

        Assert.Equal(HttpStatusCode.Unauthorized, old.StatusCode);
        Assert.Equal(HttpStatusCode.OK, renewed.StatusCode);
    }

    [Fact]
    public async Task Without_a_token_every_request_is_rejected()
    {
        await using McpHttpHost host = await McpHttp.StartHostAsync(_tools, () => null);

        using HttpResponseMessage response = await _client.SendAsync(McpHttp.Post(host.Port, McpHttp.Initialize, Token), McpHttp.Token);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_request_body_larger_than_one_mebibyte_is_rejected()
    {
        string session = await McpHttp.StartSessionAsync(_client, _host.Port, Token);
        string padding = new('x', 1024 * 1024);
        string body = """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"echo","arguments":{"text":""" + "\"" + padding + "\"}}}";

        using HttpResponseMessage response = await _client.SendAsync(McpHttp.Post(_host.Port, body, Token, session), McpHttp.Token);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Empty(_tools.Calls);
    }

    [Fact]
    public async Task A_streamed_request_body_larger_than_one_mebibyte_is_not_processed()
    {
        string session = await McpHttp.StartSessionAsync(_client, _host.Port, Token);
        string padding = new('x', 1024 * 1024);
        byte[] body = Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"echo","arguments":{"text":""" + "\"" + padding + "\"}}}");
        using HttpRequestMessage request = McpHttp.Post(_host.Port, "{}", Token, session);
        request.Content = new StreamContent(new MemoryStream(body));
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        request.Headers.TransferEncodingChunked = true;

        HttpStatusCode? status = null;
        try
        {
            using HttpResponseMessage response = await _client.SendAsync(request, McpHttp.Token);
            status = response.StatusCode;
        }
        catch (HttpRequestException)
        {
            // 伺服器讀到超過上限就中止：用戶端可能在送完之前看到連線被關閉
        }

        Assert.NotEqual(HttpStatusCode.OK, status);
        Assert.Empty(_tools.Calls);
    }

    [Fact]
    public async Task Get_is_not_offered_because_the_server_never_pushes_messages()
    {
        string session = await McpHttp.StartSessionAsync(_client, _host.Port, Token);
        using var request = new HttpRequestMessage(HttpMethod.Get, McpHttp.Endpoint(_host.Port));
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Token);
        request.Headers.Accept.ParseAdd("text/event-stream");
        request.Headers.Add("Mcp-Session-Id", session);

        using HttpResponseMessage response = await _client.SendAsync(request, McpHttp.Token);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.Equal(["DELETE", "POST"], response.Content.Headers.Allow.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task At_most_four_sessions_run_at_the_same_time_and_ending_one_frees_a_place()
    {
        string[] sessions = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => McpHttp.StartSessionAsync(_client, _host.Port, Token)));

        using HttpResponseMessage fifth = await _client.SendAsync(McpHttp.Post(_host.Port, McpHttp.Initialize, Token), McpHttp.Token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, fifth.StatusCode);
        Assert.Equal(4, _host.Sessions);
        Assert.Equal(4, sessions.Distinct(StringComparer.Ordinal).Count());

        await McpHttp.EndSessionAsync(_client, _host.Port, Token, sessions[0]);
        await WaitUntilAsync(() => _host.Sessions == 3);
        string again = await McpHttp.StartSessionAsync(_client, _host.Port, Token);

        Assert.DoesNotContain(again, sessions);
        Assert.Equal(4, _host.Sessions);
    }

    [Fact]
    public async Task A_tool_call_that_takes_too_long_is_stopped_and_answered_with_an_error()
    {
        _tools.WaitForCancellation = true;
        await using McpHttpHost host = await McpHttp.StartHostAsync(_tools, () => Token, new McpHttpLimits { ToolLimit = TimeSpan.FromMilliseconds(300) });
        string session = await McpHttp.StartSessionAsync(_client, host.Port, Token);

        using HttpResponseMessage response = await _client.SendAsync(
            McpHttp.Post(host.Port, """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"echo","arguments":{}}}""", Token, session),
            McpHttp.Token);
        string body = await response.Content.ReadAsStringAsync(McpHttp.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"isError\":true", body, StringComparison.Ordinal);
        Assert.Contains("took too long", body, StringComparison.Ordinal);
        Assert.Equal(1, _tools.Cancelled);
    }

    [Fact]
    public async Task A_response_still_running_at_the_limit_is_cut_off()
    {
        _tools.WaitForCancellation = true;
        await using McpHttpHost host = await McpHttp.StartHostAsync(
            _tools,
            () => Token,
            new McpHttpLimits { ResponseLimit = TimeSpan.FromMilliseconds(500), ToolLimit = TimeSpan.FromMinutes(5) });
        string session = await McpHttp.StartSessionAsync(_client, host.Port, Token);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            using HttpResponseMessage response = await _client.SendAsync(
                McpHttp.Post(host.Port, """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"echo","arguments":{}}}""", Token, session),
                McpHttp.Token);
            string body = await response.Content.ReadAsStringAsync(McpHttp.Token);
            Assert.Fail("The response completed: " + body);
        });

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"The response was cut off after {watch.Elapsed}.");
    }

    [Fact]
    public async Task Stopping_ends_every_session_and_closes_the_port()
    {
        await using McpHttpHost host = await McpHttp.StartHostAsync(_tools, () => Token);
        await McpHttp.StartSessionAsync(_client, host.Port, Token);
        Assert.Equal(1, host.Sessions);

        await host.StopAsync(McpHttp.Token);

        Assert.Equal(0, host.Sessions);
        Assert.False(await McpHttp.AcceptsConnectionsAsync(host.Port));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(20, timeout.Token);
        }
    }
}
