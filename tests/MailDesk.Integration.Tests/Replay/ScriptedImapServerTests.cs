using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;
using MailDesk.ProtocolTesting.Replay;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;
using MimeKit;

namespace MailDesk.Integration.Tests.Replay;

public sealed class ScriptedImapServerTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Gmail_like_session_exposes_gmail_extensions_to_mailkit()
    {
        ImapScript script = ImapScript.Load(Path.Combine(AppContext.BaseDirectory, "Replay", "Scripts", "gmail-like-session.txt"));
        await using ScriptedImapServer server = ScriptedImapServer.Start(script);
        using var client = new ImapClient();

        await client.ConnectAsync(server.Host, server.Port, SecureSocketOptions.None, _cancellationToken);
        client.AuthenticationMechanisms.Clear();
        await client.AuthenticateAsync("alice@example.com", "fictional-password", _cancellationToken);

        Assert.True(client.Capabilities.Contains(ImapCapability.GMailExt1));
        Assert.Equal("[Gmail]/All Mail", client.GetFolder(SpecialFolder.All)?.FullName);
        Assert.Equal("[Gmail]/Trash", client.GetFolder(SpecialFolder.Trash)?.FullName);
        Assert.Equal("[Gmail]/Spam", client.GetFolder(SpecialFolder.Junk)?.FullName);

        IMailFolder allMail = client.GetFolder(SpecialFolder.All)!;
        await allMail.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        IList<IMessageSummary> summaries = await allMail.FetchAsync(
            [new UniqueId(1), new UniqueId(2)],
            MessageSummaryItems.UniqueId | MessageSummaryItems.GMailMessageId | MessageSummaryItems.GMailThreadId | MessageSummaryItems.GMailLabels,
            _cancellationToken);
        await client.DisconnectAsync(true, _cancellationToken);
        await server.Completion;

        Assert.Collection(
            summaries,
            first =>
            {
                Assert.Equal(1u, first.UniqueId.Id);
                Assert.Equal(1_802_345_678_901_234_567UL, first.GMailMessageId);
                Assert.Equal(1_802_345_678_901_234_567UL, first.GMailThreadId);
                Assert.Equal(["\\Inbox", "\\Important", "專案"], first.GMailLabels);
            },
            second =>
            {
                Assert.Equal(2u, second.UniqueId.Id);
                Assert.Equal(1_802_345_699_000_000_001UL, second.GMailMessageId);
                Assert.Equal(1_802_345_678_901_234_567UL, second.GMailThreadId);
                Assert.Equal(["Receipts"], second.GMailLabels);
            });
    }

    [Fact]
    public async Task Client_deviating_from_the_script_fails_with_line_number_expected_and_actual()
    {
        ImapScript script = ImapScript.Parse(
            """
            # 只接受 alice 登入
            S: * OK [CAPABILITY IMAP4rev1 LITERAL+] Scripted server ready
            C: <tag> LOGIN alice@example.com <any>
            S: <tag> OK Logged in
            """);
        await using ScriptedImapServer server = ScriptedImapServer.Start(script);
        using var client = new ImapClient();
        await client.ConnectAsync(server.Host, server.Port, SecureSocketOptions.None, _cancellationToken);

        Exception? clientError = await Record.ExceptionAsync(() => client.AuthenticateAsync("bob@example.com", "fictional-password", _cancellationToken));

        Assert.NotNull(clientError);
        Assert.Contains("Script mismatch at line 3", clientError.Message, StringComparison.Ordinal);
        ImapScriptMismatchException mismatch = await Assert.ThrowsAsync<ImapScriptMismatchException>(() => server.Completion);
        Assert.Equal(3, mismatch.LineNumber);
        Assert.Equal("C: <tag> LOGIN alice@example.com <any>", mismatch.Expected);
        Assert.Matches(@"^\S+ LOGIN bob@example\.com ", mismatch.Actual);
        Assert.Contains("Script mismatch at line 3.", mismatch.Message, StringComparison.Ordinal);
        Assert.Contains("Expected: C: <tag> LOGIN alice@example.com <any>", mismatch.Message, StringComparison.Ordinal);
        Assert.Contains("LOGIN bob@example.com", mismatch.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Conversation_recorded_through_the_proxy_replays_against_the_same_client_code()
    {
        ImapTestAccount account = fixture.CreateAccount();
        TestMessage message = new TestMessageBuilder(41).InTraditionalChinese().WithAttachment("data.bin", 600).Build();
        MimeMessage recorded;
        string script;
        await using (FaultProxy proxy = FaultProxy.Start(fixture.Server.Host, fixture.Server.Port, ProxyProtocol.Imap))
        {
            recorded = await AppendAndFetchAsync(proxy.Host, proxy.Port, account, message);
            script = proxy.Transcript.ToImapScript(1);
        }

        Assert.Contains("C: <tag> AUTHENTICATE PLAIN <any>", script, StringComparison.Ordinal);
        Assert.Contains("\nC| ", script, StringComparison.Ordinal);
        Assert.Contains("\nS| ", script, StringComparison.Ordinal);
        Assert.DoesNotContain(account.Password, script, StringComparison.Ordinal);

        await using ScriptedImapServer replay = ScriptedImapServer.Start(ImapScript.Parse(script));
        MimeMessage replayed = await AppendAndFetchAsync(replay.Host, replay.Port, account, message);
        await replay.Completion;

        Assert.Equal(MimeBytes.Of(message.Message), MimeBytes.Of(recorded));
        Assert.Equal(MimeBytes.Of(recorded), MimeBytes.Of(replayed));
    }

    private async Task<MimeMessage> AppendAndFetchAsync(string host, int port, ImapTestAccount account, TestMessage message)
    {
        using ImapClient client = await account.ConnectAsync(host, port, _cancellationToken);
        UniqueId? uid = await client.Inbox.AppendAsync(message.ToAppendRequest(), _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        MimeMessage fetched = await client.Inbox.GetMessageAsync(uid!.Value, _cancellationToken);
        await client.DisconnectAsync(true, _cancellationToken);
        return fetched;
    }
}
