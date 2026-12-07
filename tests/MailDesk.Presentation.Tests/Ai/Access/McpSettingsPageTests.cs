using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Mcp;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Ai.Access;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Ai.Access;

/// <summary>
/// 「MCP」分頁：啟用與連接埠的套用、狀態與無法啟動的原因、權杖的顯示、複製與重新產生、外部代理的授權、
/// 外部用戶端的設定協助（只供複製、不含權杖）。
/// </summary>
public sealed class McpSettingsPageTests : IDisposable
{
    private readonly AiHarness _harness = new();
    private readonly FakeMcpServer _server = new();
    private readonly RecordingClipboard _clipboard = new();
    private readonly GrantHarness _grants = new();

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task The_page_shows_the_server_off_the_token_hidden_and_the_setup_for_this_profile()
    {
        McpSettingsPageViewModel page = await OpenAsync();

        Assert.Equal(AiSettingsPageIds.Mcp, page.Id);
        Assert.Equal("MCP", page.Title);
        Assert.False(page.IsEnabled);
        Assert.Equal("2588", page.PortText);
        Assert.Null(page.PortError);
        Assert.False(page.ApplyPortCommand.CanExecute(null));
        Assert.Equal("已停止：沒有任何連接埠在監聽。", page.StatusText);
        Assert.Equal("以 HTTP 連線的端點：http://127.0.0.1:2588/mcp", page.EndpointText);
        Assert.Equal("••••••••••••••••••••••••", page.TokenText);
        Assert.Equal(0, _server.TokenReads);
        Assert.Equal(@"""C:\Program Files\MailDesk\MailDesk.exe"" --mcp-stdio --profile C:\Users\Example\AppData\Local\MailDesk", page.CommandLine);
        Assert.Contains("\"mcpServers\"", page.ConfigJson, StringComparison.Ordinal);
        Assert.DoesNotContain(_server.Token!, page.CommandLine + page.ConfigJson, StringComparison.Ordinal);
        Assert.Equal(AiClientKind.Mcp, page.Access.Editor.Client);
        Assert.True(page.Access.Editor.IsLoaded);
    }

    [Fact]
    public async Task Turning_the_server_on_and_off_applies_at_once_and_shows_the_running_state()
    {
        McpSettingsPageViewModel page = await OpenAsync();

        page.IsEnabled = true;
        await page.CurrentApply;

        Assert.Equal(new McpServerSettings(true, 2588), Assert.Single(_server.Applied));
        Assert.Equal("執行中：http://127.0.0.1:2588/mcp（0 個工作階段，最多 4 個）", page.StatusText);

        _server.Change(new McpServerStatus(McpServerState.Running, 2588, null, 2));
        Assert.Equal("執行中：http://127.0.0.1:2588/mcp（2 個工作階段，最多 4 個）", page.StatusText);

        page.IsEnabled = false;
        await page.CurrentApply;

        Assert.Equal(new McpServerSettings(false, 2588), _server.Applied[^1]);
        Assert.Equal("已停止：沒有任何連接埠在監聽。", page.StatusText);
    }

    [Fact]
    public async Task While_applying_the_server_settings_cannot_be_changed_again()
    {
        McpSettingsPageViewModel page = await OpenAsync();
        _server.Gate = new TaskCompletionSource();

        page.IsEnabled = true;
        Assert.True(page.IsApplying);
        Assert.False(page.CanEditServer);
        page.IsEnabled = false;
        _server.Gate.SetResult();
        await page.CurrentApply;

        Assert.Equal(new McpServerSettings(true, 2588), Assert.Single(_server.Applied));
        Assert.True(page.IsEnabled);
        Assert.True(page.CanEditServer);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("80")]
    [InlineData("70000")]
    [InlineData("-3000")]
    public async Task A_port_outside_the_range_is_explained_and_cannot_be_applied(string text)
    {
        McpSettingsPageViewModel page = await OpenAsync();

        page.PortText = text;

        Assert.Equal("連接埠必須是 1024 到 65535 之間的整數。", page.PortError);
        Assert.False(page.ApplyPortCommand.CanExecute(null));
    }

    [Fact]
    public async Task Applying_a_new_port_keeps_the_enabled_state_and_updates_the_endpoint()
    {
        _server.Settings = new McpServerSettings(true, 2588);
        McpSettingsPageViewModel page = await OpenAsync();

        page.PortText = "3001";
        Assert.True(page.ApplyPortCommand.CanExecute(null));
        await page.ApplyPortCommand.ExecuteAsync(null);

        Assert.Equal(new McpServerSettings(true, 3001), Assert.Single(_server.Applied));
        Assert.Equal("以 HTTP 連線的端點：http://127.0.0.1:3001/mcp", page.EndpointText);
        Assert.False(page.ApplyPortCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(McpServerFailure.PortInUse, "無法啟動：連接埠 2588 已被其他程式使用。請改用其他連接埠。")]
    [InlineData(McpServerFailure.PortUnavailable, "無法啟動：系統不允許使用連接埠 2588。請改用其他連接埠。")]
    [InlineData(McpServerFailure.TokenUnavailable, "無法啟動：權杖無法讀取（可能是由另一位 Windows 使用者建立）。請重新產生權杖。")]
    [InlineData(McpServerFailure.TokenNotRestored, "無法啟動：這個設定檔由備份還原，權杖是機密，不在備份中。請重新產生權杖，並把新的權杖設定到外部用戶端。")]
    [InlineData(McpServerFailure.Unexpected, "無法啟動，原因已記錄在日誌中。")]
    public async Task A_server_that_cannot_start_shows_why(McpServerFailure failure, string text)
    {
        McpSettingsPageViewModel page = await OpenAsync();

        _server.Change(new McpServerStatus(McpServerState.Failed, 2588, failure, 0));

        Assert.True(page.HasFailed);
        Assert.Equal(text, page.StatusText);
    }

    [Fact]
    public async Task The_token_is_read_only_when_shown_or_copied_and_hidden_again()
    {
        McpSettingsPageViewModel page = await OpenAsync();

        page.ToggleTokenCommand.Execute(null);
        Assert.Equal(_server.Token, page.TokenText);
        Assert.Equal("隱藏", page.ToggleTokenLabel);

        page.ToggleTokenCommand.Execute(null);
        Assert.Equal("••••••••••••••••••••••••", page.TokenText);
        Assert.Equal("顯示", page.ToggleTokenLabel);

        page.CopyTokenCommand.Execute(null);
        Assert.Equal([_server.Token!], _clipboard.Texts);
        Assert.Equal("已複製。", page.Message);
        Assert.Equal("••••••••••••••••••••••••", page.TokenText);
        Assert.Equal(2, _server.TokenReads);
    }

    [Fact]
    public async Task A_token_that_cannot_be_read_is_explained_instead_of_copied()
    {
        _server.Token = null;
        McpSettingsPageViewModel page = await OpenAsync();

        page.ToggleTokenCommand.Execute(null);
        page.CopyTokenCommand.Execute(null);

        Assert.Equal("權杖無法讀取，重新產生之後才能使用。", page.TokenText);
        Assert.Equal("權杖無法讀取，重新產生之後才能使用。", page.Message);
        Assert.Empty(_clipboard.Texts);
    }

    [Fact]
    public async Task Regenerating_the_token_asks_first_and_cancelling_keeps_it()
    {
        McpSettingsPageViewModel page = await OpenAsync();

        Task regenerate = page.RegenerateTokenCommand.ExecuteAsync(null);
        ConfirmationDialog dialog = _harness.Dialogs.Shown[^1].Dialog;
        Assert.Equal("要重新產生權杖嗎？", dialog.Title);
        Assert.Equal(ConfirmationChoice.Cancel, dialog.DefaultChoice);
        _harness.Answer(ConfirmationChoice.Cancel);
        await regenerate;

        Assert.Equal(0, _server.Regenerated);
    }

    [Theory]
    [InlineData(McpServerFailure.TokenUnavailable)]
    [InlineData(McpServerFailure.TokenNotRestored)]
    public async Task Regenerating_shows_the_new_token_and_restarts_a_server_that_could_not_read_the_old_one(McpServerFailure failure)
    {
        _server.Settings = new McpServerSettings(true, 2588);
        _server.Status = new McpServerStatus(McpServerState.Failed, 2588, failure, 0);
        _server.Token = null;
        McpSettingsPageViewModel page = await OpenAsync();
        page.ToggleTokenCommand.Execute(null);

        Task regenerate = page.RegenerateTokenCommand.ExecuteAsync(null);
        _harness.Answer(ConfirmationChoice.Primary);
        await regenerate;

        Assert.Equal(1, _server.Regenerated);
        Assert.Equal(_server.Token, page.TokenText);
        Assert.Equal(new McpServerSettings(true, 2588), Assert.Single(_server.Applied));
        Assert.Equal(McpServerState.Running, _server.Status.State);
        Assert.Equal("已產生新的權杖。", page.Message);
    }

    [Fact]
    public async Task The_setup_can_be_copied_and_a_busy_clipboard_is_explained()
    {
        McpSettingsPageViewModel page = await OpenAsync();

        page.CopyCommandLineCommand.Execute(null);
        page.CopyConfigCommand.Execute(null);
        Assert.Equal([page.CommandLine, page.ConfigJson], _clipboard.Texts);

        _clipboard.Busy = true;
        page.CopyConfigCommand.Execute(null);
        Assert.Equal("剪貼簿正被其他程式使用，無法複製。請再試一次。", page.Message);
    }

    [Fact]
    public async Task The_access_of_external_agents_is_saved_only_when_asked_and_unsaved_changes_are_offered_on_leave()
    {
        McpSettingsPageViewModel page = await OpenAsync();
        MailboxGrantAccountViewModel work = page.Access.Editor.Accounts[0];

        work.IsGranted = true;
        await page.Access.Editor.CurrentWork;
        Assert.Empty(_grants.Grants.Saved);
        Assert.True(page.Access.IsDirty);

        Task<bool> leaving = page.ConfirmLeaveAsync();
        Assert.Equal("外部代理（MCP）的信箱存取有尚未儲存的變更。", _harness.Dialogs.Shown[^1].Dialog.Message);
        _harness.Answer(ConfirmationChoice.Primary);

        Assert.True(await leaving);
        (AiClientKind client, MailboxGrant grant) = Assert.Single(_grants.Grants.Saved);
        Assert.Equal(AiClientKind.Mcp, client);
        AccountGrant account = Assert.Single(grant.Accounts);
        Assert.Equal(Mail.Work, account.Account);
        Assert.Equal([GrantHarness.Junk, GrantHarness.Trash], account.ExcludedFolders);
        Assert.False(page.Access.IsDirty);
    }

    [Fact]
    public async Task Saving_and_discarding_the_access_from_the_page()
    {
        McpSettingsPageViewModel page = await OpenAsync();
        page.Access.Editor.Accounts[0].IsGranted = true;
        await page.Access.Editor.CurrentWork;

        page.SaveAccessCommand.Execute(null);
        Assert.Equal("已儲存存取範圍，下一次工具呼叫就會套用。", page.Message);
        Assert.Single(_grants.Grants.Saved);

        page.Access.Editor.Accounts[1].IsGranted = true;
        await page.Access.Editor.CurrentWork;
        await page.RevertAccessCommand.ExecuteAsync(null);

        Assert.False(page.Access.IsDirty);
        Assert.False(page.Access.Editor.Accounts[1].IsGranted);
        Assert.True(await page.ConfirmLeaveAsync());
        Assert.Empty(_harness.Dialogs.Shown);
    }

    [Fact]
    public async Task After_the_window_closes_status_changes_are_ignored()
    {
        McpSettingsPageViewModel page = await OpenAsync();
        int changes = 0;
        page.PropertyChanged += (_, _) => changes++;

        page.Dispose();
        _server.Change(new McpServerStatus(McpServerState.Running, 2588, null, 1));

        Assert.Equal(0, changes);
    }

    private async Task<McpSettingsPageViewModel> OpenAsync()
    {
        var page = new McpSettingsPageViewModel(_harness.Services, new McpSettingsServices(_server, _grants.Services, _clipboard), _harness.Context);
        await page.LoadAsync();
        return page;
    }
}
