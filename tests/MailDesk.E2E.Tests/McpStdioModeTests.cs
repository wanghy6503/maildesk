using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using MailDesk.Core.Accounts;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Proposals;
using MailDesk.E2E.Tests.Harness;
using MailDesk.Infrastructure.Mcp;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Secrets;
using MailDesk.Infrastructure.SingleInstance;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace MailDesk.E2E.Tests;

/// <summary>
/// 以真正的執行檔驗證 MCP 的標準輸入輸出模式（不需要前景、不顯示任何視窗）：官方 SDK 的用戶端以子程序連到執行中的伺服器；
/// MailDesk 沒有執行時以 JSON-RPC 錯誤說明並結束；這個模式不建立視窗、不取得單一執行個體的鎖、不在設定檔目錄建立任何檔案。
/// 伺服器在測試的程序中以同一個設定檔的權杖執行，代替執行中的 MailDesk。
/// </summary>
public sealed class McpStdioModeTests : IDisposable
{
    private const string Token = "6d63702d737464696f2d746573742d746f6b656e2d666f722d6532652d303031";

    private readonly string _profile = Path.Combine(Path.GetTempPath(), "MailDesk.E2E", Guid.NewGuid().ToString("N"));

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_profile))
        {
            Directory.Delete(_profile, recursive: true);
        }
    }

    [Fact]
    public async Task The_official_client_connects_through_the_stdio_mode_to_the_running_server()
    {
        int port = FreePort();
        PrepareProfile(enabled: true, port);
        var tools = new EchoTools();
        await using McpHttpHost server = await McpHttpHost.StartAsync(port, tools, () => Token, NullLoggerFactory.Instance, null, Cancel);

        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Command = BuildOutput.ExecutablePath,
            Arguments = ["--mcp-stdio", "--profile", _profile],
            WorkingDirectory = Path.GetDirectoryName(BuildOutput.ExecutablePath),
            Name = "MailDesk stdio",
        });
        await using (McpClient client = await McpClient.CreateAsync(transport, new McpClientOptions { ClientInfo = new Implementation { Name = "E2E agent", Version = "1.0" } }, NullLoggerFactory.Instance, Cancel))
        {
            IList<McpClientTool> list = await client.ListToolsAsync(cancellationToken: Cancel);
            CallToolResult result = await client.CallToolAsync("echo", new Dictionary<string, object?> { ["text"] = "hello" }, cancellationToken: Cancel);

            Assert.Equal("MailDesk", client.ServerInfo?.Name);
            Assert.Equal(["echo"], list.Select(tool => tool.Name));
            Assert.Equal("""echo {"text":"hello"}""", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
            Assert.Equal(1, server.Sessions);
            Assert.Equal((AiClientKind.Mcp, "E2E agent"), (tools.Origin!.Client, tools.Origin.DisplayName));
        }

        await WaitUntilAsync(() => server.Sessions == 0);
        Assert.Equal(["secrets", "settings.json"], Entries());
    }

    [Fact]
    public async Task The_stdio_mode_shows_no_window_and_does_not_hold_the_single_instance_lock()
    {
        int port = FreePort();
        PrepareProfile(enabled: true, port);
        await using McpHttpHost server = await McpHttpHost.StartAsync(port, new EchoTools(), () => Token, NullLoggerFactory.Instance, null, Cancel);
        using Process process = StartStdio();
        try
        {
            await process.StandardInput.WriteLineAsync(Initialize.AsMemory(), Cancel);
            await process.StandardInput.FlushAsync(Cancel);
            JsonObject reply = Assert.IsType<JsonObject>(JsonNode.Parse((await process.StandardOutput.ReadLineAsync(Cancel))!));
            Assert.Equal("MailDesk", (string)reply["result"]!["serverInfo"]!["name"]!);

            // 已經連上而仍在執行：沒有任何視窗，同一個設定檔的應用程式照常可以成為主要的執行個體
            process.Refresh();
            Assert.False(process.HasExited);
            Assert.Equal(IntPtr.Zero, process.MainWindowHandle);
            using (SingleInstanceGuard guard = SingleInstanceGuard.Acquire(ProfileLayout.Resolve(_profile).Root))
            {
                Assert.True(guard.IsPrimary);
            }

            process.StandardInput.Close();
            Assert.True(process.WaitForExit(TimeSpan.FromSeconds(15)), "The stdio mode did not end after its input closed.");
            Assert.Equal(0, process.ExitCode);
            Assert.Equal(string.Empty, await process.StandardOutput.ReadToEndAsync(Cancel));
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }

        await WaitUntilAsync(() => server.Sessions == 0);
    }

    [Fact]
    public async Task Without_a_running_MailDesk_the_stdio_mode_answers_with_an_error_and_exits()
    {
        PrepareProfile(enabled: true, FreePort());

        (int exitCode, JsonObject reply, string error) = await RunOnceAsync();

        Assert.Equal(1, exitCode);
        Assert.Equal(1, (int)reply["id"]!);
        Assert.StartsWith("MailDesk is not running for this profile", (string)reply["error"]!["message"]!, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, error, StringComparison.Ordinal);
        Assert.Equal(["secrets", "settings.json"], Entries());
    }

    [Fact]
    public async Task For_a_profile_that_does_not_exist_the_error_says_the_server_is_off_and_nothing_is_created()
    {
        (int exitCode, JsonObject reply, _) = await RunOnceAsync();

        Assert.Equal(1, exitCode);
        Assert.StartsWith("The MCP server is not turned on in MailDesk", (string)reply["error"]!["message"]!, StringComparison.Ordinal);
        Assert.False(Directory.Exists(_profile), "The stdio mode must not create the profile directory.");
    }

    private const string Initialize =
        """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"Raw E2E","version":"1.0"}}}""";

    /// <summary>以產品的機密儲存保存權杖，設定檔只放它的參照（與 MailDesk 寫入的格式相同）。</summary>
    private void PrepareProfile(bool enabled, int port)
    {
        Directory.CreateDirectory(_profile);
        var secrets = new DpapiSecretStore(ProfileLayout.Resolve(_profile), NullLogger<DpapiSecretStore>.Instance);
        SecretId token = secrets.Create(Token);
        File.WriteAllText(
            Path.Combine(_profile, "settings.json"),
            $$"""{ "version": 1, "sections": { "mcpServer": { "enabled": {{(enabled ? "true" : "false")}}, "port": {{port}}, "tokenSecret": "{{token.Value}}" } } }""");
    }

    private Process StartStdio()
    {
        var start = new ProcessStartInfo(BuildOutput.ExecutablePath)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(BuildOutput.ExecutablePath)!,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
        };
        start.ArgumentList.Add("--mcp-stdio");
        start.ArgumentList.Add("--profile");
        start.ArgumentList.Add(_profile);
        return Process.Start(start) ?? throw new InvalidOperationException("Process.Start returned no process.");
    }

    /// <summary>送出 <c>initialize</c>，讀取唯一的回應並等待程序自己結束。</summary>
    private async Task<(int ExitCode, JsonObject Reply, string Error)> RunOnceAsync()
    {
        using Process process = StartStdio();
        try
        {
            await process.StandardInput.WriteLineAsync(Initialize.AsMemory(), Cancel);
            await process.StandardInput.FlushAsync(Cancel);
            string output = await process.StandardOutput.ReadToEndAsync(Cancel);
            string error = await process.StandardError.ReadToEndAsync(Cancel);
            Assert.True(process.WaitForExit(TimeSpan.FromSeconds(15)), "The stdio mode did not end on its own.");
            string line = Assert.Single(output.Split('\n', StringSplitOptions.RemoveEmptyEntries));
            return (process.ExitCode, Assert.IsType<JsonObject>(JsonNode.Parse(line)), error);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    private string[] Entries() => [.. Directory.EnumerateFileSystemEntries(_profile).Select(Path.GetFileName).Order(StringComparer.Ordinal)!];

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(20, timeout.Token);
        }
    }

    /// <summary>一個工具：回傳呼叫的名稱與參數，記下呼叫的來源。</summary>
    private sealed class EchoTools : IMailboxTools
    {
        public AiProposalOrigin? Origin { get; private set; }

        public IReadOnlyList<AiToolDefinition> GetTools(AiClientKind client) =>
            [new("echo", "Returns the arguments.", """{"type":"object","properties":{"text":{"type":"string"}},"additionalProperties":false}""")];

        public ValueTask<MailboxToolResult> InvokeAsync(AiProposalOrigin origin, string toolName, string argumentsJson, CancellationToken cancellationToken)
        {
            Origin = origin;
            return ValueTask.FromResult(new MailboxToolResult(MailboxToolOutcome.Allowed, $"{toolName} {argumentsJson}", 1, [], [], null));
        }
    }
}
