using MailDesk.Core.Ai.Mcp;
using MailDesk.Infrastructure.Mcp;
using MailDesk.Infrastructure.Tests.Conversion;
using MailDesk.Infrastructure.Tests.Mcp;
using MailDesk.Infrastructure.Tests.OAuth;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Restore;

/// <summary>
/// MCP 伺服器的閘門：還原後的暫停中，保存為啟用的伺服器（以及暫停中才啟用的）不監聽；解除時依保存的設定開始監聽。
/// </summary>
public sealed class McpServerRestoreGateTests : IDisposable
{
    private const string Profile = @"C:\Users\Example\AppData\Local\MailDesk";
    private const string Executable = @"C:\Program Files\MailDesk\MailDesk.exe";

    private readonly MemorySettingsStore _settings = new();
    private readonly InMemorySecretStore _secrets = new();
    private readonly RecordingMailboxTools _tools = new();
    private readonly List<McpServerControl> _controls = [];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (McpServerControl control in _controls)
        {
            control.Dispose();
        }
    }

    [Fact]
    public async Task While_held_an_enabled_server_does_not_listen_and_the_release_starts_it()
    {
        int port = McpHttp.FreePort();
        await Control(new TestRestoreHold(held: false)).ApplyAsync(new McpServerSettings(true, port), Token);
        _controls[0].Dispose();
        Assert.False(await McpHttp.AcceptsConnectionsAsync(port));
        var hold = new TestRestoreHold();
        McpServerControl control = Control(hold);

        await control.StartAsync(Token);
        await Task.Delay(300, Token);

        Assert.Equal(McpServerState.Stopped, control.Status.State);
        Assert.False(await McpHttp.AcceptsConnectionsAsync(port));

        hold.Release(DateTimeOffset.UtcNow);
        await WaitUntilAsync(() => control.Status.State == McpServerState.Running);

        Assert.True(await McpHttp.AcceptsConnectionsAsync(port));
        await control.StopAsync(Token);
        Assert.False(await McpHttp.AcceptsConnectionsAsync(port));
    }

    [Fact]
    public async Task Enabling_the_server_while_held_saves_the_setting_without_listening()
    {
        int port = McpHttp.FreePort();
        McpServerControl control = Control(new TestRestoreHold());
        await control.StartAsync(Token);

        await control.ApplyAsync(new McpServerSettings(true, port), Token);

        Assert.Equal(new McpServerSettings(true, port), control.Settings);
        Assert.Equal(McpServerState.Stopped, control.Status.State);
        Assert.False(await McpHttp.AcceptsConnectionsAsync(port));
        await control.StopAsync(Token);
    }

    private McpServerControl Control(TestRestoreHold hold)
    {
        var control = new McpServerControl(_settings, _secrets, _tools, Profile, Executable, NullLoggerFactory.Instance, restoreHold: hold);
        _controls.Add(control);
        return control;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow + StorageScratch.Timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The MCP server did not start after the release.");
            await Task.Delay(20, Token);
        }
    }
}
