using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Infrastructure.Mcp;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Mcp;

/// <summary>
/// 記錄每次呼叫的信箱工具：兩個固定的工具，回傳呼叫的名稱與參數；可以讓呼叫等到被取消，模擬很慢的工具。
/// </summary>
internal sealed class RecordingMailboxTools : IMailboxTools
{
    public const string Echo = "echo";

    public ConcurrentQueue<(AiProposalOrigin Origin, string Tool, string Arguments)> Calls { get; } = new();

    /// <summary>為真時每次呼叫都等到被取消。</summary>
    public bool WaitForCancellation { get; set; }

    /// <summary>被取消的呼叫數。</summary>
    public int Cancelled => Volatile.Read(ref _cancelled);

    private int _cancelled;

    public IReadOnlyList<AiToolDefinition> GetTools(AiClientKind client) =>
    [
        new(Echo, "Returns the arguments.", """{"type":"object","properties":{"text":{"type":"string"}},"additionalProperties":false}"""),
        new(MailboxToolNames.ListAccounts, "Lists the granted accounts.", """{"type":"object","properties":{},"additionalProperties":false}"""),
    ];

    public async ValueTask<MailboxToolResult> InvokeAsync(AiProposalOrigin origin, string toolName, string argumentsJson, CancellationToken cancellationToken)
    {
        Calls.Enqueue((origin, toolName, argumentsJson));
        if (WaitForCancellation)
        {
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                Interlocked.Increment(ref _cancelled);
                throw;
            }
        }

        return new MailboxToolResult(MailboxToolOutcome.Allowed, $"{toolName} {argumentsJson}", 1, [], [], null);
    }
}

/// <summary>以原始的 HTTP 請求操作 MCP 端點（測試伺服器的檢查，不經過 MCP 的用戶端）。</summary>
internal static class McpHttp
{
    public const string Initialize =
        """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"Raw test","version":"1.0"}}}""";

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    public static Uri Endpoint(int port) => new($"http://127.0.0.1:{port}/mcp");

    /// <summary>不經過代理伺服器、不重複使用連線的用戶端，讓每個請求的 Host 與 Origin 都是測試指定的值。</summary>
    public static HttpClient Client() => new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.Zero });

    public static HttpRequestMessage Post(int port, string body, string? token, string? session = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Endpoint(port)) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (session is not null)
        {
            request.Headers.Add("Mcp-Session-Id", session);
            request.Headers.Add("MCP-Protocol-Version", "2025-06-18");
        }

        return request;
    }

    /// <summary>以原始的請求開始一個工作階段，送出 <c>notifications/initialized</c>，傳回工作階段識別。</summary>
    public static async Task<string> StartSessionAsync(HttpClient client, int port, string token)
    {
        using HttpResponseMessage response = await client.SendAsync(Post(port, Initialize, token), Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string session = Assert.Single(response.Headers.GetValues("Mcp-Session-Id"));
        await response.Content.ReadAsStringAsync(Token);
        using HttpResponseMessage initialized = await client.SendAsync(Post(port, """{"jsonrpc":"2.0","method":"notifications/initialized"}""", token, session), Token);
        Assert.Equal(HttpStatusCode.Accepted, initialized.StatusCode);
        return session;
    }

    /// <summary>結束工作階段。</summary>
    public static async Task EndSessionAsync(HttpClient client, int port, string token, string session)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, Endpoint(port));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("Mcp-Session-Id", session);
        request.Headers.Add("MCP-Protocol-Version", "2025-06-18");
        using HttpResponseMessage response = await client.SendAsync(request, Token);
        Assert.True(response.IsSuccessStatusCode, $"DELETE returned {response.StatusCode}");
    }

    /// <summary>在 127.0.0.1 上目前沒有使用的連接埠。</summary>
    public static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <summary>對連接埠建立 TCP 連線；沒有任何程式在監聽時傳回 <see langword="false"/>。</summary>
    public static async Task<bool> AcceptsConnectionsAsync(int port)
    {
        using var socket = new TcpClient();
        try
        {
            await socket.ConnectAsync(IPAddress.Loopback, port, Token);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    /// <summary>以記錄的工具在作業系統選的連接埠上啟動伺服器。</summary>
    public static Task<McpHttpHost> StartHostAsync(IMailboxTools tools, Func<string?> token, McpHttpLimits? limits = null) =>
        McpHttpHost.StartAsync(0, tools, token, NullLoggerFactory.Instance, limits, Token);
}
