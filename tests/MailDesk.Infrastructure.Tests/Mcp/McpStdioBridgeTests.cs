using System.IO.Pipelines;
using System.Text;
using System.Text.Json.Nodes;
using MailDesk.Core.Ai.Mcp;
using MailDesk.Infrastructure.Mcp;
using MailDesk.Infrastructure.Settings;
using MailDesk.Infrastructure.Tests.OAuth;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace MailDesk.Infrastructure.Tests.Mcp;

/// <summary>
/// 標準輸入輸出模式的轉送：官方 SDK 的用戶端經由它使用執行中的伺服器；MailDesk 沒有執行、MCP 沒有啟用或權杖讀不到時以 JSON-RPC 錯誤說明並結束；
/// 權杖重新產生與工作階段結束後自動接上；標準輸出只有協定的內容。另驗證從設定檔目錄讀取端點時不寫入任何檔案。
/// </summary>
public sealed class McpStdioBridgeTests : IAsyncLifetime
{
    private const string Token = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";

    private readonly RecordingMailboxTools _tools = new();
    private readonly StringWriter _diagnostics = new();
    private string _token = Token;
    private McpHttpHost _host = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _host = await McpHttp.StartHostAsync(_tools, () => _token);

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task The_official_client_uses_the_running_server_through_the_bridge_and_the_session_ends_with_stdin()
    {
        var source = new FixedEndpointSource(() => McpEndpointLookup.Available(McpHttp.Endpoint(_host.Port), _token));
        await using Bridged bridged = Bridged.Start(source, _diagnostics);

        await using (McpClient client = await bridged.ConnectAsync("Stdio agent"))
        {
            IList<McpClientTool> tools = await client.ListToolsAsync(cancellationToken: Cancel);
            CallToolResult result = await client.CallToolAsync(RecordingMailboxTools.Echo, new Dictionary<string, object?> { ["text"] = "hello" }, cancellationToken: Cancel);

            Assert.Equal("MailDesk", client.ServerInfo?.Name);
            Assert.Equal([RecordingMailboxTools.Echo, "list_accounts"], tools.Select(tool => tool.Name));
            Assert.Equal("""echo {"text":"hello"}""", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
            Assert.Equal(1, _host.Sessions);
            (Core.Ai.Proposals.AiProposalOrigin origin, _, _) = Assert.Single(_tools.Calls);
            Assert.Equal("Stdio agent", origin.DisplayName);
            Assert.Equal(Core.Ai.Access.AiClientKind.Mcp, origin.Client);
        }

        // 用戶端結束時關閉轉送的標準輸入；轉送結束工作階段後結束
        await bridged.CloseInputAsync();
        Assert.Equal(McpStdioOutcome.Completed, await bridged.Finished.WaitAsync(TimeSpan.FromSeconds(10), Cancel));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (_host.Sessions != 0)
        {
            await Task.Delay(20, timeout.Token);
        }
    }

    [Fact]
    public async Task When_MailDesk_is_not_running_the_first_request_is_answered_with_an_error_and_the_bridge_ends()
    {
        int closed = McpHttp.FreePort();
        var source = new FixedEndpointSource(() => McpEndpointLookup.Available(McpHttp.Endpoint(closed), Token));

        (McpStdioOutcome outcome, IReadOnlyList<JsonObject> output) = await RunRawAsync(source, McpHttp.Initialize, """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");

        Assert.Equal(McpStdioOutcome.Unavailable, outcome);
        JsonObject error = Assert.Single(output);
        Assert.Equal(1, (int)error["id"]!);
        Assert.Equal(-32000, (int)error["error"]!["code"]!);
        Assert.StartsWith("MailDesk is not running for this profile", (string)error["error"]!["message"]!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task When_the_server_is_not_turned_on_the_client_is_told_so()
    {
        (McpStdioOutcome outcome, IReadOnlyList<JsonObject> output) = await RunRawAsync(new FixedEndpointSource(() => McpEndpointLookup.NotEnabled), McpHttp.Initialize);

        Assert.Equal(McpStdioOutcome.Unavailable, outcome);
        Assert.StartsWith("The MCP server is not turned on in MailDesk", (string)Assert.Single(output)["error"]!["message"]!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task When_the_token_cannot_be_read_the_client_is_told_to_regenerate_it()
    {
        (McpStdioOutcome outcome, IReadOnlyList<JsonObject> output) = await RunRawAsync(new FixedEndpointSource(() => McpEndpointLookup.TokenUnavailable), McpHttp.Initialize);

        Assert.Equal(McpStdioOutcome.Unavailable, outcome);
        Assert.Contains("Regenerate the token", (string)Assert.Single(output)["error"]!["message"]!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_protocol_messages_are_written_to_standard_output()
    {
        var source = new FixedEndpointSource(() => McpEndpointLookup.Available(McpHttp.Endpoint(_host.Port), Token));

        (McpStdioOutcome outcome, IReadOnlyList<JsonObject> output) = await RunRawAsync(
            source,
            McpHttp.Initialize,
            "not json",
            """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
            """{"jsonrpc":"2.0","id":"list","method":"tools/list"}""");

        Assert.Equal(McpStdioOutcome.Completed, outcome);
        Assert.Equal(3, output.Count);
        Assert.All(output, message => Assert.Equal("2.0", (string)message["jsonrpc"]!));
        Assert.Contains(output, message => (int?)message["error"]?["code"] == -32700);
        Assert.Contains(output, message => message["id"]?.GetValueKind() == System.Text.Json.JsonValueKind.String && (string)message["id"]! == "list" && message["result"]?["tools"] is JsonArray);
    }

    [Fact]
    public async Task A_regenerated_token_is_read_again_without_restarting_the_client()
    {
        var source = new FixedEndpointSource(() => McpEndpointLookup.Available(McpHttp.Endpoint(_host.Port), _token));
        await using Bridged bridged = Bridged.Start(source, _diagnostics);
        await using McpClient client = await bridged.ConnectAsync("Stdio agent");

        _token = new string('7', 64);
        IList<McpClientTool> tools = await client.ListToolsAsync(cancellationToken: Cancel);

        Assert.Equal(2, tools.Count);
        Assert.True(source.Reads >= 2);
    }

    [Fact]
    public async Task An_ended_session_is_started_again_without_the_client_noticing()
    {
        var source = new FixedEndpointSource(() => McpEndpointLookup.Available(McpHttp.Endpoint(_host.Port), Token));
        await using Bridged bridged = Bridged.Start(source, _diagnostics);
        await using McpClient client = await bridged.ConnectAsync("Stdio agent");
        await client.ListToolsAsync(cancellationToken: Cancel);

        // 模擬閒置逾時或 MailDesk 重新啟動：伺服器上的工作階段已經不存在
        using (HttpClient http = McpHttp.Client())
        {
            string session = Assert.IsType<string>(bridged.LastSession(_host));
            await McpHttp.EndSessionAsync(http, _host.Port, Token, session);
        }

        CallToolResult result = await client.CallToolAsync(RecordingMailboxTools.Echo, new Dictionary<string, object?>(), cancellationToken: Cancel);

        Assert.False(result.IsError);
        Assert.Contains("a new session was started", _diagnostics.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_profile_source_reads_the_settings_and_the_secret_without_changing_any_file()
    {
        string directory = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string file = Path.Combine(directory, "settings.json");
            var secrets = new InMemorySecretStore();
            var settings = JsonSettingsStore.Open(file, TimeProvider.System, NullLogger.Instance);
            using (var control = new McpServerControl(settings, secrets, _tools, directory, "MailDesk.exe", NullLoggerFactory.Instance))
            {
                settings.Write("mcpServer", new { enabled = true, port = 47321 });
                Assert.IsType<string>(control.GetToken());
            }

            byte[] before = File.ReadAllBytes(file);
            DateTime written = File.GetLastWriteTimeUtc(file);
            string[] files = Directory.GetFiles(directory);
            var source = new McpProfileEndpointSource(file, secrets);

            McpEndpointLookup lookup = source.Read();

            Assert.Equal(McpEndpointAvailability.Available, lookup.Availability);
            Assert.Equal(McpEndpoints.For(47321), lookup.Endpoint);
            Assert.Equal(Assert.Single(secrets.Values).Value, lookup.Token);
            Assert.DoesNotContain(lookup.Token!, lookup.ToString(), StringComparison.Ordinal);
            Assert.Equal(before, File.ReadAllBytes(file));
            Assert.Equal(written, File.GetLastWriteTimeUtc(file));
            Assert.Equal(files, Directory.GetFiles(directory));
            Assert.Equal(["create:" + Assert.Single(secrets.Values).Key.LogPrefix], secrets.Operations);

            settings.Write("mcpServer", new { enabled = false, port = 47321 });
            Assert.Equal(McpEndpointAvailability.NotEnabled, source.Read().Availability);
            Assert.Equal(McpEndpointAvailability.NotEnabled, new McpProfileEndpointSource(Path.Combine(directory, "missing.json"), secrets).Read().Availability);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>把每一行送進轉送並讀出標準輸出的每一則訊息。</summary>
    private async Task<(McpStdioOutcome Outcome, IReadOnlyList<JsonObject> Output)> RunRawAsync(IMcpEndpointSource source, params string[] lines)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(string.Join("\n", lines) + "\n"));
        using var output = new MemoryStream();
        using var bridge = new McpStdioBridge(source, _diagnostics);

        McpStdioOutcome outcome = await bridge.RunAsync(input, output, Cancel);

        string text = Encoding.UTF8.GetString(output.ToArray());
        Assert.EndsWith("\n", text, StringComparison.Ordinal);
        return (outcome, [.. text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => Assert.IsType<JsonObject>(JsonNode.Parse(line)))]);
    }

    /// <summary>固定的端點來源，記錄讀取次數。</summary>
    private sealed class FixedEndpointSource(Func<McpEndpointLookup> read) : IMcpEndpointSource
    {
        private int _reads;

        public int Reads => Volatile.Read(ref _reads);

        public McpEndpointLookup Read()
        {
            Interlocked.Increment(ref _reads);
            return read();
        }
    }

    /// <summary>以記憶體中的管線執行的轉送：用戶端寫進它的標準輸入、讀它的標準輸出。</summary>
    private sealed class Bridged : IAsyncDisposable
    {
        private readonly Pipe _stdin = new();
        private readonly Pipe _stdout = new();
        private readonly McpStdioBridge _bridge;
        private int _closed;

        private Bridged(IMcpEndpointSource source, TextWriter diagnostics)
        {
            _bridge = new McpStdioBridge(source, diagnostics, new RecordingHandler(this));
            Finished = RunAsync();
        }

        public Task<McpStdioOutcome> Finished { get; }

        public string? Session { get; set; }

        public static Bridged Start(IMcpEndpointSource source, TextWriter diagnostics) => new(source, diagnostics);

        public Task<McpClient> ConnectAsync(string name) => McpClient.CreateAsync(
            new StreamClientTransport(_stdin.Writer.AsStream(), _stdout.Reader.AsStream()),
            new McpClientOptions { ClientInfo = new Implementation { Name = name, Version = "1.0" }, DiscoverProbeTimeout = TimeSpan.FromSeconds(1) },
            NullLoggerFactory.Instance,
            Cancel);

        public string? LastSession(McpHttpHost host) => host.Sessions > 0 ? Session : null;

        /// <summary>關閉轉送的標準輸入，如同用戶端結束。</summary>
        public async Task CloseInputAsync()
        {
            if (Interlocked.Exchange(ref _closed, 1) == 0)
            {
                await _stdin.Writer.CompleteAsync();
            }
        }

        public async ValueTask DisposeAsync()
        {
            await CloseInputAsync();
            try
            {
                await Finished.WaitAsync(TimeSpan.FromSeconds(10));
            }
            finally
            {
                _bridge.Dispose();
            }
        }

        private async Task<McpStdioOutcome> RunAsync()
        {
            McpStdioOutcome outcome = await _bridge.RunAsync(_stdin.Reader.AsStream(), _stdout.Writer.AsStream(), CancellationToken.None);
            await _stdout.Writer.CompleteAsync();
            return outcome;
        }

        /// <summary>記下伺服器發給轉送的工作階段識別（測試用來模擬工作階段結束）。</summary>
        private sealed class RecordingHandler(Bridged owner) : DelegatingHandler(new SocketsHttpHandler { UseProxy = false })
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                HttpResponseMessage response = await base.SendAsync(request, cancellationToken);
                if (response.Headers.TryGetValues("Mcp-Session-Id", out IEnumerable<string>? values))
                {
                    owner.Session = values.First();
                }

                return response;
            }
        }
    }
}
