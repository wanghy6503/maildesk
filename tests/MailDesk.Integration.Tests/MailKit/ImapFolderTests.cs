using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Proxy;
using MailDesk.ProtocolTesting.Replay;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;

namespace MailDesk.Integration.Tests.MailKit;

/// <summary>資料夾：列出與特殊用途屬性、命名空間與分隔字元、建立、改名、訂閱、刪除，以及非 ASCII 名稱的編碼方式。</summary>
public sealed class ImapFolderTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Folder_list_carries_special_use_attributes_under_the_personal_namespace()
    {
        using ImapClient client = await fixture.CreateAccount().ConnectAsync(_cancellationToken);

        FolderNamespace personal = Assert.Single(client.PersonalNamespaces);
        IMailFolder root = client.GetFolder(personal);
        IList<IMailFolder> folders = await root.GetSubfoldersAsync(false, _cancellationToken);

        Assert.Equal(("", '/'), (personal.Path, personal.DirectorySeparator));
        Assert.Empty(client.OtherNamespaces);
        Assert.Empty(client.SharedNamespaces);
        Assert.Equal(["Archive", "Drafts", "INBOX", "Junk", "Sent", "Trash"], folders.Select(f => f.FullName).Order(StringComparer.Ordinal));
        Assert.True(folders.Single(f => f.FullName == "Sent").Attributes.HasFlag(FolderAttributes.Sent));
        Assert.Same(client.GetFolder(SpecialFolder.Sent), folders.Single(f => f.FullName == "Sent"));
        Assert.Equal('/', client.Inbox.DirectorySeparator);
    }

    [Fact]
    public async Task Create_rename_subscribe_and_delete_a_folder()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        IMailFolder root = client.GetFolder(client.PersonalNamespaces[0]);

        IMailFolder? projects = await root.CreateAsync("Projects", true, _cancellationToken);
        Assert.NotNull(projects);
        IMailFolder? north = await projects.CreateAsync("North", true, _cancellationToken);
        Assert.NotNull(north);
        await north.RenameAsync(projects, "South", _cancellationToken);
        await north.SubscribeAsync(_cancellationToken);
        IList<IMailFolder> subscribed = await projects.GetSubfoldersAsync(true, _cancellationToken);
        await north.DeleteAsync(_cancellationToken);
        IList<IMailFolder> remaining = await projects.GetSubfoldersAsync(false, _cancellationToken);

        Assert.Equal("Projects/South", north.FullName);
        Assert.Equal(["Projects/South"], subscribed.Select(f => f.FullName));
        Assert.Empty(remaining);
        IReadOnlyList<string> commands = proxy.Transcript.ClientCommands();
        Assert.Contains("CREATE Projects", commands);
        Assert.Contains("CREATE Projects/North", commands);
        Assert.Contains("RENAME Projects/North Projects/South", commands);
        Assert.Contains("SUBSCRIBE Projects/South", commands);
        Assert.Contains("DELETE Projects/South", commands);
    }

    [Fact]
    public async Task Non_ascii_folder_names_travel_as_modified_utf7_when_utf8_accept_is_not_advertised()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        IMailFolder root = client.GetFolder(client.PersonalNamespaces[0]);

        IMailFolder? created = await root.CreateAsync("專案", true, _cancellationToken);
        IList<IMailFolder> listed = await root.GetSubfoldersAsync(false, _cancellationToken);

        Assert.Contains("CREATE &XAhoSA-", proxy.Transcript.ClientCommands());
        Assert.Equal("專案", created?.FullName);
        Assert.Contains(listed, f => f.FullName == "專案");
        Assert.Contains(proxy.Transcript.Entries, e => e.Text.EndsWith("\"/\" &XAhoSA-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task With_utf8_accept_enabled_folder_names_are_sent_as_utf8()
    {
        ImapScript script = ImapScript.Parse(
            """
            S: * OK [CAPABILITY IMAP4rev1 LITERAL+ ENABLE UTF8=ACCEPT] Scripted server ready
            C: <tag> LOGIN alice@example.com <any>
            S: <tag> OK [CAPABILITY IMAP4rev1 LITERAL+ ENABLE UTF8=ACCEPT] Logged in
            C: <tag> LIST "" ""
            S: * LIST (\Noselect) "/" ""
            S: <tag> OK Success
            C: <tag> LIST "" "INBOX"
            S: * LIST (\HasNoChildren) "/" "INBOX"
            S: <tag> OK Success
            C: <tag> ENABLE UTF8=ACCEPT
            S: * ENABLED UTF8=ACCEPT
            S: <tag> OK Enabled
            C: <tag> CREATE "專案"
            S: <tag> OK Create completed
            C: <tag> LIST "" "專案"
            S: * LIST (\HasNoChildren) "/" "專案"
            S: <tag> OK List completed
            C: <tag> LOGOUT
            S: * BYE Logging out
            S: <tag> OK Logout completed
            """);
        await using ScriptedImapServer server = ScriptedImapServer.Start(script);
        using var client = new ImapClient();
        await client.ConnectAsync(server.Host, server.Port, SecureSocketOptions.None, _cancellationToken);
        client.AuthenticationMechanisms.Clear();
        await client.AuthenticateAsync("alice@example.com", "fictional-password", _cancellationToken);
        await client.EnableAsync(ImapFeatures.UTF8Accept, _cancellationToken);

        IMailFolder? created = await client.GetFolder(client.PersonalNamespaces[0]).CreateAsync("專案", true, _cancellationToken);
        await client.DisconnectAsync(true, _cancellationToken);
        await server.Completion;

        Assert.Equal("專案", created?.FullName);
    }
}
