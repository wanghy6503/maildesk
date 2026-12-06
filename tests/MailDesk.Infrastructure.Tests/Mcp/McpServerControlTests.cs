using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using MailDesk.Core.Accounts;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Mcp;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Mcp;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Tests.Conversion;
using MailDesk.Infrastructure.Tests.OAuth;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Mcp;

/// <summary>
/// MCP 伺服器的控制：預設關閉不監聽、啟用與停用、改變連接埠、無法監聽的原因、權杖只在機密儲存與重新產生、
/// 機密清理認得權杖的參照、外部用戶端的命令列。
/// </summary>
public sealed class McpServerControlTests : IDisposable
{
    private const string Profile = @"C:\Users\Example\AppData\Local\MailDesk";
    private const string Executable = @"C:\Program Files\MailDesk\MailDesk.exe";

    private readonly MemorySettingsStore _settings = new();
    private readonly InMemorySecretStore _secrets = new();
    private readonly RecordingMailboxTools _tools = new();
    private readonly HttpClient _client = McpHttp.Client();
    private readonly McpServerControl _control;

    public McpServerControlTests()
    {
        _control = new McpServerControl(_settings, _secrets, _tools, Profile, Executable, NullLoggerFactory.Instance);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _control.Dispose();
        _client.Dispose();
    }

    [Fact]
    public async Task By_default_the_server_is_off_and_no_token_is_created()
    {
        await _control.StartAsync(Token);
        await _control.StopAsync(Token);

        Assert.Equal(McpServerSettings.Default, _control.Settings);
        Assert.Equal(new McpServerStatus(McpServerState.Stopped, McpServerSettings.DefaultPort, null, 0), _control.Status);
        Assert.Empty(_secrets.Values);
        Assert.Equal(0, _settings.Writes);
    }

    [Fact]
    public async Task A_disabled_server_does_not_listen_on_its_configured_port()
    {
        int port = McpHttp.FreePort();
        await _control.ApplyAsync(new McpServerSettings(false, port), Token);
        await _control.StartAsync(Token);
        await _control.StopAsync(Token);

        Assert.Equal(McpServerState.Stopped, _control.Status.State);
        Assert.False(await McpHttp.AcceptsConnectionsAsync(port));
    }

    [Fact]
    public async Task Enabling_starts_listening_and_disabling_stops_and_ends_the_sessions()
    {
        int port = McpHttp.FreePort();
        var states = new List<McpServerStatus>();
        _control.StatusChanged += (_, _) => states.Add(_control.Status);

        await _control.ApplyAsync(new McpServerSettings(true, port), Token);
        string token = Assert.IsType<string>(_control.GetToken());
        string session = await McpHttp.StartSessionAsync(_client, port, token);
        await WaitUntilAsync(() => _control.Status.Sessions == 1);

        Assert.Equal(new McpServerStatus(McpServerState.Running, port, null, 1), _control.Status);
        Assert.Equal(McpEndpoints.For(port), _control.Status.Endpoint);
        Assert.Contains(states, status => status.State == McpServerState.Starting);

        await _control.ApplyAsync(new McpServerSettings(false, port), Token);

        Assert.Equal(new McpServerStatus(McpServerState.Stopped, port, null, 0), _control.Status);
        Assert.Null(_control.Status.Endpoint);
        Assert.False(await McpHttp.AcceptsConnectionsAsync(port));
        await Assert.ThrowsAsync<HttpRequestException>(() => _client.SendAsync(
            McpHttp.Post(port, """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", token, session), Token));
        Assert.Equal(new McpServerSettings(false, port), _control.Settings);
    }

    [Fact]
    public async Task A_saved_enabled_setting_starts_the_server_when_the_application_starts_and_stops_with_it()
    {
        int port = McpHttp.FreePort();
        await _control.ApplyAsync(new McpServerSettings(true, port), Token);
        await _control.StopAsync(Token);
        Assert.False(await McpHttp.AcceptsConnectionsAsync(port));

        using var restarted = new McpServerControl(_settings, _secrets, _tools, Profile, Executable, NullLoggerFactory.Instance);
        await restarted.StartAsync(Token);
        await WaitUntilAsync(() => restarted.Status.State == McpServerState.Running);

        Assert.True(await McpHttp.AcceptsConnectionsAsync(port));
        await restarted.StopAsync(Token);
        Assert.False(await McpHttp.AcceptsConnectionsAsync(port));
    }

    [Fact]
    public async Task Changing_the_port_moves_the_listener()
    {
        int first = McpHttp.FreePort();
        await _control.ApplyAsync(new McpServerSettings(true, first), Token);
        int second = McpHttp.FreePort();

        await _control.ApplyAsync(new McpServerSettings(true, second), Token);

        Assert.Equal(new McpServerStatus(McpServerState.Running, second, null, 0), _control.Status);
        Assert.False(await McpHttp.AcceptsConnectionsAsync(first));
        Assert.True(await McpHttp.AcceptsConnectionsAsync(second));
    }

    [Fact]
    public async Task A_port_used_by_another_program_is_reported_and_can_be_retried()
    {
        using var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        int port = ((IPEndPoint)other.LocalEndpoint).Port;

        await _control.ApplyAsync(new McpServerSettings(true, port), Token);
        Assert.Equal(new McpServerStatus(McpServerState.Failed, port, McpServerFailure.PortInUse, 0), _control.Status);

        other.Stop();
        await _control.ApplyAsync(new McpServerSettings(true, port), Token);
        Assert.Equal(McpServerState.Running, _control.Status.State);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(80)]
    [InlineData(1023)]
    [InlineData(65536)]
    public async Task Ports_outside_the_allowed_range_are_rejected_and_nothing_is_saved(int port)
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _control.ApplyAsync(new McpServerSettings(true, port), Token));

        Assert.Equal(McpServerSettings.Default, _control.Settings);
        Assert.Equal(0, _settings.Writes);
    }

    [Fact]
    public async Task The_token_is_256_random_bits_kept_only_in_the_secret_store()
    {
        await _control.ApplyAsync(new McpServerSettings(true, McpHttp.FreePort()), Token);

        string token = Assert.IsType<string>(_control.GetToken());
        string section = JsonSerializer.Serialize(_settings.Read<JsonElement>("mcpServer", default));

        Assert.Matches("^[0-9a-f]{64}$", token);
        Assert.Equal(token, _control.GetToken());
        Assert.Equal(token, Assert.Single(_secrets.Values).Value);
        Assert.DoesNotContain(token, section, StringComparison.Ordinal);
        Assert.Contains(Assert.Single(_secrets.Values).Key.Value, section, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Regenerating_the_token_replaces_it_in_place_and_the_old_token_stops_working()
    {
        int port = McpHttp.FreePort();
        await _control.ApplyAsync(new McpServerSettings(true, port), Token);
        string old = Assert.IsType<string>(_control.GetToken());
        SecretId secret = Assert.Single(_secrets.Values).Key;

        string renewed = _control.RegenerateToken();

        Assert.NotEqual(old, renewed);
        Assert.Equal(renewed, _control.GetToken());
        Assert.Equal(renewed, _secrets.ValueOf(secret));
        Assert.Single(_secrets.Values);
        using HttpResponseMessage rejected = await _client.SendAsync(McpHttp.Post(port, McpHttp.Initialize, old), Token);
        using HttpResponseMessage accepted = await _client.SendAsync(McpHttp.Post(port, McpHttp.Initialize, renewed), Token);
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
    }

    [Fact]
    public async Task A_token_that_cannot_be_decrypted_keeps_the_server_off_until_it_is_regenerated()
    {
        int port = McpHttp.FreePort();
        await _control.ApplyAsync(new McpServerSettings(true, port), Token);
        await _control.StopAsync(Token);
        SecretId secret = Assert.Single(_secrets.Values).Key;
        _secrets.MakeUndecryptable(secret);
        using var other = new McpServerControl(_settings, _secrets, _tools, Profile, Executable, NullLoggerFactory.Instance);

        await other.ApplyAsync(new McpServerSettings(true, port), Token);

        Assert.Equal(new McpServerStatus(McpServerState.Failed, port, McpServerFailure.TokenUnavailable, 0), other.Status);
        Assert.Null(other.GetToken());
        Assert.False(await McpHttp.AcceptsConnectionsAsync(port));

        string token = other.RegenerateToken();
        await other.ApplyAsync(other.Settings, Token);

        Assert.Equal(McpServerState.Running, other.Status.State);
        Assert.Equal(token, _secrets.ValueOf(secret));
        await other.StopAsync(Token);
    }

    [Fact]
    public async Task The_secret_cleanup_sees_the_token_reference()
    {
        string token = Assert.IsType<string>(_control.GetToken());
        var source = new McpServerSecretSource(_settings);

        IReadOnlySet<SecretId> referenced = await source.ListReferencedSecretsAsync(Token);

        Assert.Equal(token, _secrets.ValueOf(Assert.Single(referenced)));
    }

    [Fact]
    public async Task A_token_reference_in_a_section_that_cannot_be_read_is_still_kept()
    {
        SecretId secret = _secrets.Create("x");
        _settings.Put("mcpServer", $$"""{"enabled":"maybe","tokenSecret":"{{secret.Value}}"}""");

        IReadOnlySet<SecretId> referenced = await new McpServerSecretSource(_settings).ListReferencedSecretsAsync(Token);

        Assert.Equal(secret, Assert.Single(referenced));
        Assert.Equal(McpServerSettings.Default, _control.Settings);
    }

    [Fact]
    public void The_client_setup_launches_this_executable_in_stdio_mode_for_this_profile_without_the_token()
    {
        McpClientSetup setup = _control.GetClientSetup();

        Assert.Equal(Executable, setup.Executable);
        Assert.Equal(["--mcp-stdio", "--profile", Profile], setup.Arguments);
        Assert.Empty(_secrets.Values);
    }

    [Fact]
    public async Task The_registration_provides_one_control_that_is_also_a_hosted_service_and_a_secret_source()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton<ISettingsStore>(_settings);
        services.AddSingleton<ISecretStore>(_secrets);
        services.AddSingleton<IMailboxTools>(_tools);
        services.AddSingleton(ProfileLayout.Resolve(Path.Combine(Path.GetTempPath(), "maildesk-tests", "mcp-profile")));
        services.AddMcpServerControl();
        services.AddMcpServerControl();
        using ServiceProvider provider = services.BuildServiceProvider();

        McpServerControl control = provider.GetRequiredService<McpServerControl>();
        string token = Assert.IsType<string>(control.GetToken());
        ISecretReferenceSource source = Assert.Single(provider.GetServices<ISecretReferenceSource>());

        Assert.Same(control, provider.GetRequiredService<IMcpServerControl>());
        Assert.Same(control, Assert.Single(provider.GetServices<IHostedService>()));
        Assert.Equal(token, _secrets.ValueOf(Assert.Single(await source.ListReferencedSecretsAsync(Token))));
        Assert.Equal(["--mcp-stdio", "--profile", Path.Combine(Path.GetTempPath(), "maildesk-tests", "mcp-profile")], control.GetClientSetup().Arguments);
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
