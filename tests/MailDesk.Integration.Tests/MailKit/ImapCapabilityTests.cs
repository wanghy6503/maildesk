using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Proxy;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;

namespace MailDesk.Integration.Tests.MailKit;

/// <summary>IMAP 連線與能力：能力集合的查詢方式、登入前後的變化、ENABLE，以及 MailKit 在登入後自動送出的命令。</summary>
public sealed class ImapCapabilityTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Capabilities_before_login_come_from_the_greeting_and_grow_after_authentication()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = fixture.StartProxy();
        using var client = new ImapClient();
        await client.ConnectAsync(proxy.Host, proxy.Port, SecureSocketOptions.None, _cancellationToken);

        // 歡迎訊息只宣告登入前的能力：沒有 MOVE、CONDSTORE、QRESYNC
        Assert.True(client.Capabilities.Contains(ImapCapability.Idle));
        Assert.False(client.Capabilities.Contains(ImapCapability.Move));
        Assert.False(client.Capabilities.Contains(ImapCapability.CondStore));
        Assert.Equal(["PLAIN", "LOGIN"], client.Capabilities.GetValues("AUTH"));
        Assert.Equal(["LOGIN", "PLAIN"], client.AuthenticationMechanisms.Order(StringComparer.Ordinal));

        await client.AuthenticateAsync(account.UserName, account.Password, _cancellationToken);

        // 登入回應的 [CAPABILITY ...] 取代整個集合；登入後的清單不再含 AUTH=
        Assert.True(client.Capabilities.Contains(ImapCapability.Move));
        Assert.True(client.Capabilities.Contains(ImapCapability.CondStore));
        Assert.True(client.Capabilities.Contains(ImapCapability.QuickResync));
        Assert.Empty(client.Capabilities.GetValues("AUTH"));

        // MailKit 只讀取歡迎訊息與登入回應中的能力，不另外送出 CAPABILITY 命令
        Assert.DoesNotContain("CAPABILITY", proxy.Transcript.ClientCommands());
    }

    [Fact]
    public async Task Raw_capability_names_include_atoms_mailkit_does_not_model()
    {
        using ImapClient client = await fixture.CreateAccount().ConnectAsync(_cancellationToken);

        // Names 保留伺服器宣告的原始字串與順序；Contains(string) 不分大小寫，但必須是完整的原子
        Assert.Equal("IMAP4rev1", client.Capabilities.Names[0]);
        Assert.Contains("SNIPPET=FUZZY", client.Capabilities.Names);
        Assert.True(client.Capabilities.Contains("snippet=fuzzy"));
        Assert.False(client.Capabilities.Contains("SNIPPET"));
        Assert.Equal(["FUZZY"], client.Capabilities.GetValues("SNIPPET"));
        Assert.Equal(["DISPLAY"], client.Capabilities.GetValues("SORT"));

        // 列舉只包含 MailKit 認得的能力；伺服器的 SNIPPET 沒有對應的 ImapCapability，只能從 Names 讀取
        Assert.Contains(ImapCapability.Preview, client.Capabilities);
        Assert.True(client.Capabilities.Count < client.Capabilities.Names.Count);
    }

    [Fact]
    public async Task Disabling_a_capability_changes_mailkit_behaviour_but_not_the_raw_names()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 1, _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);

        client.Capabilities.Disable(ImapCapability.Move);
        IMailFolder archive = await client.GetFolderAsync("Archive", _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadWrite, _cancellationToken);
        await client.Inbox.MoveToAsync([uids[0]], archive, _cancellationToken);

        Assert.False(client.Capabilities.Contains(ImapCapability.Move));
        Assert.Contains("MOVE", client.Capabilities.Names);
        Assert.True(client.Capabilities.Contains("MOVE"));
        IReadOnlyList<string> commands = proxy.Transcript.ClientCommands();
        Assert.DoesNotContain(commands, c => c.StartsWith("UID MOVE", StringComparison.Ordinal));
        Assert.Contains(commands, c => c.StartsWith("UID COPY", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Enable_quick_resync_sends_one_enable_and_repeating_it_sends_nothing()
    {
        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient client = await fixture.CreateAccount().ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);

        string[] before = [.. client.Capabilities.Names];
        await client.EnableAsync(ImapFeatures.QuickResync, _cancellationToken);
        await client.EnableAsync(ImapFeatures.QuickResync, _cancellationToken);

        Assert.Single(proxy.Transcript.ClientCommands(), c => c.StartsWith("ENABLE", StringComparison.Ordinal));
        Assert.Contains("ENABLE QRESYNC CONDSTORE", proxy.Transcript.ClientCommands());

        // ENABLE 不改變能力集合；是否已啟用只能從後續行為（例如 SELECT 帶 QRESYNC 參數）看出
        Assert.Equal(before, client.Capabilities.Names);
    }

    [Fact]
    public async Task Enable_after_selecting_a_folder_throws_invalid_operation()
    {
        using ImapClient client = await fixture.CreateAccount().ConnectAsync(_cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() => client.EnableAsync(ImapFeatures.QuickResync, _cancellationToken));

        Assert.Equal("Features need to be enabled immediately after authenticating.", exception.Message);
    }

    [Fact]
    public async Task Enable_of_a_feature_the_server_lacks_throws_not_supported_without_sending_a_command()
    {
        await using FaultProxy proxy = fixture.StartProxy();
        proxy.HideCapabilities("QRESYNC");
        using ImapClient client = await fixture.CreateAccount().ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);

        await Assert.ThrowsAsync<NotSupportedException>(() => client.EnableAsync(ImapFeatures.QuickResync, _cancellationToken));

        // Dovecot 沒有宣告 UTF8=ACCEPT
        await Assert.ThrowsAsync<NotSupportedException>(() => client.EnableAsync(ImapFeatures.UTF8Accept, _cancellationToken));
        Assert.DoesNotContain(proxy.Transcript.ClientCommands(), c => c.StartsWith("ENABLE", StringComparison.Ordinal));
        Assert.True(client.IsConnected);
    }

    [Theory]
    [InlineData(new string[0], new[] { "NAMESPACE", "LIST \"\" \"INBOX\" RETURN (SUBSCRIBED CHILDREN)", "LIST (SPECIAL-USE) \"\" \"*\" RETURN (SUBSCRIBED CHILDREN)" })]
    [InlineData(new[] { "SPECIAL-USE" }, new[] { "NAMESPACE", "LIST \"\" \"INBOX\" RETURN (SUBSCRIBED CHILDREN)" })]
    [InlineData(new[] { "NAMESPACE" }, new[] { "LIST \"\" \"\"", "LIST \"\" \"INBOX\" RETURN (SUBSCRIBED CHILDREN)", "LIST (SPECIAL-USE) \"\" \"*\" RETURN (SUBSCRIBED CHILDREN)" })]
    public async Task Login_is_followed_by_fixed_folder_discovery_commands(string[] hidden, string[] expected)
    {
        await using FaultProxy proxy = fixture.StartProxy();
        if (hidden.Length > 0)
        {
            proxy.HideCapabilities(hidden);
        }

        using ImapClient client = await fixture.CreateAccount().ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.DisconnectAsync(true, _cancellationToken);

        // 驗證之後、呼叫端的第一個命令之前，MailKit 自行送出這些命令；不送 ID、CAPABILITY 或 ENABLE，也沒有選項可以關閉
        Assert.Equal([.. expected, "LOGOUT"], proxy.Transcript.CommandsAfterLogin(1));
    }
}
