using System.Text;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MimeKit;

namespace MailDesk.Integration.Tests.MailKit;

/// <summary>APPEND：APPENDUID、旗標與 INTERNALDATE、MULTIAPPEND、大型 literal、凍結位元組是否原樣保存、回覆遺失與 [TRYCREATE]。</summary>
public sealed class ImapAppendTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Append_returns_the_appenduid_and_keeps_flags_keywords_and_internal_date()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await account.SeedAsync("Sent", 2, _cancellationToken);
        DateTimeOffset internalDate = new(2026, 6, 7, 8, 9, 10, TimeSpan.FromHours(8));
        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        IMailFolder sent = await client.GetFolderAsync("Sent", _cancellationToken);
        var request = new RecordingAppendRequest(new TestMessageBuilder(80).Build().Message, MessageFlags.Seen, internalDate)
        {
            Keywords = new HashSet<string>(["$Sent"]),
        };

        UniqueId? uid = await sent.AppendAsync(request, _cancellationToken);

        Assert.Equal(new UniqueId(3), uid);
        Assert.Equal(["started", "completed 3"], request.Log);
        Assert.Contains(proxy.Transcript.Entries, e => e.Text.Contains("[APPENDUID ", StringComparison.Ordinal));
        await sent.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        IMessageSummary summary = (await sent.FetchAsync([uid!.Value], MessageSummaryItems.Flags | MessageSummaryItems.InternalDate, _cancellationToken)).Single();
        Assert.Equal(MessageFlags.Seen, summary.Flags & ~MessageFlags.Recent);
        Assert.Equal(["$Sent"], summary.Keywords);
        Assert.Equal(internalDate, summary.InternalDate);
    }

    [Fact]
    public async Task Several_messages_go_in_one_multiappend_command_and_one_by_one_without_it()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<TestMessage> messages = TestMessageBuilder.CreateMany(3, 81);
        await using FaultProxy multi = fixture.StartProxy();
        await using FaultProxy single = fixture.StartProxy();
        single.HideCapabilities("MULTIAPPEND");

        IList<UniqueId> first = await AppendAllAsync(account, multi, messages);
        IList<UniqueId> second = await AppendAllAsync(account, single, messages);

        Assert.Equal([new UniqueId(1), new UniqueId(2), new UniqueId(3)], first);
        Assert.Equal([new UniqueId(4), new UniqueId(5), new UniqueId(6)], second);
        Assert.Single(multi.Transcript.ClientCommands(), c => c.StartsWith("APPEND INBOX", StringComparison.Ordinal));
        Assert.Equal(3, single.Transcript.ClientCommands().Count(c => c.StartsWith("APPEND INBOX", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Large_message_is_sent_as_one_non_synchronizing_literal_and_stored_intact()
    {
        ImapTestAccount account = fixture.CreateAccount();
        TestMessage message = new TestMessageBuilder(82).WithAttachment("large.bin", 3 * 1024 * 1024).Build();
        byte[] expected = MimeBytes.Of(message.Message);
        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);

        UniqueId? uid = await client.Inbox.AppendAsync(message.ToAppendRequest(), _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        using Stream stored = await client.Inbox.GetStreamAsync(uid!.Value, _cancellationToken);
        using var copy = new MemoryStream();
        await stored.CopyToAsync(copy, _cancellationToken);

        Assert.Contains(proxy.Transcript.ClientCommands(), c => c.StartsWith("APPEND INBOX", StringComparison.Ordinal) && c.EndsWith($"{{{expected.Length}+}}", StringComparison.Ordinal));
        Assert.Equal(expected, copy.ToArray());
    }

    [Fact]
    public async Task Message_parsed_from_frozen_bytes_is_stored_byte_for_byte()
    {
        ImapTestAccount account = fixture.CreateAccount();

        // 刻意不標準但合法的寫法：小寫標頭名稱、折行的主旨、多餘空白、8 位元的 UTF-8 內文
        byte[] frozen = Encoding.UTF8.GetBytes(
            "from: \"王小明\"   <xiaoming.wang@example.com>\r\n"
            + "to: xiaohua.li@example.org\r\n"
            + "subject: =?utf-8?b?5a2j5bqm5aCx5ZGK?=\r\n"
            + "\t=?utf-8?b?6I2J56i/?=\r\n"
            + "date: Mon, 05 Jan 2026 09:00:00 +0800\r\n"
            + "message-id: <frozen-1@example.com>\r\n"
            + "mime-version: 1.0\r\n"
            + "content-type: text/plain;  charset=utf-8\r\n"
            + "content-transfer-encoding: 8bit\r\n"
            + "\r\n"
            + "第一行內容\r\n"
            + ".以點開頭的一行\r\n");
        using ImapClient client = await account.ConnectAsync(_cancellationToken);
        IMailFolder sent = await client.GetFolderAsync("Sent", _cancellationToken);

        UniqueId? uid = await sent.AppendAsync(new AppendRequest(MimeMessage.Load(new MemoryStream(frozen), _cancellationToken), MessageFlags.Seen), _cancellationToken);
        await sent.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        using Stream stored = await sent.GetStreamAsync(uid!.Value, _cancellationToken);
        using var copy = new MemoryStream();
        await stored.CopyToAsync(copy, _cancellationToken);

        Assert.Equal(frozen, copy.ToArray());
    }

    [Fact]
    public async Task Frozen_bytes_with_bare_line_feeds_or_without_a_final_newline_are_not_stored_identically()
    {
        ImapTestAccount account = fixture.CreateAccount();
        const string Headers = "From: alice@example.com\nTo: bob@example.org\nSubject: Line endings\nMessage-ID: <lf-1@example.com>\n\n";
        byte[] lineFeeds = Encoding.ASCII.GetBytes(Headers + "Body line\n");
        byte[] noFinalNewline = Encoding.ASCII.GetBytes((Headers + "Body line").Replace("\n", "\r\n", StringComparison.Ordinal));
        using ImapClient client = await account.ConnectAsync(_cancellationToken);

        byte[] storedLineFeeds = await AppendAndReadAsync(client, lineFeeds);
        byte[] storedNoFinalNewline = await AppendAndReadAsync(client, noFinalNewline);

        // 協定一律使用 CRLF；結尾沒有換行的內容會被補上 CRLF。凍結時就要用 CRLF 並以換行結尾，副本才會逐位元組相同
        Assert.Equal(Encoding.ASCII.GetBytes((Headers + "Body line\n").Replace("\n", "\r\n", StringComparison.Ordinal)), storedLineFeeds);
        Assert.Equal([.. noFinalNewline, .. "\r\n"u8.ToArray()], storedNoFinalNewline);
    }

    [Fact]
    public async Task Lost_append_reply_is_resolved_by_searching_the_message_id_instead_of_appending_again()
    {
        ImapTestAccount account = fixture.CreateAccount();
        TestMessage message = new TestMessageBuilder(83).WithMessageId("sent-83@example.com").Build();
        await using FaultProxy proxy = fixture.StartProxy();
        proxy.AddRule(new ProxyRule("APPEND", ProxyAction.CutBeforeReply));
        using (ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken))
        {
            IMailFolder sent = await client.GetFolderAsync("Sent", _cancellationToken);
            await Assert.ThrowsAsync<ImapProtocolException>(() => sent.AppendAsync(message.ToAppendRequest(), _cancellationToken));
        }

        using ImapClient check = await account.ConnectAsync(_cancellationToken);
        IMailFolder folder = await check.GetFolderAsync("Sent", _cancellationToken);
        await folder.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        IList<UniqueId> candidates = await folder.SearchAsync(SearchQuery.HeaderContains("Message-ID", "sent-83@example.com"), _cancellationToken);
        IList<IMessageSummary> verified = await folder.FetchAsync(candidates, MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope, _cancellationToken);

        Assert.Equal(["sent-83@example.com"], verified.Select(s => s.Envelope?.MessageId));
    }

    [Fact]
    public async Task Append_to_a_folder_deleted_meanwhile_throws_folder_not_found_after_a_trycreate_reply()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.CreateFolderAsync("Doomed", _cancellationToken);
        }

        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        IMailFolder doomed = await client.GetFolderAsync("Doomed", _cancellationToken);
        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(account, _cancellationToken))
        {
            await seeder.DeleteFolderAsync("Doomed", _cancellationToken);
        }

        FolderNotFoundException exception = await Assert.ThrowsAsync<FolderNotFoundException>(
            () => doomed.AppendAsync(new TestMessageBuilder(84).Build().ToAppendRequest(), _cancellationToken));

        Assert.Equal("Doomed", exception.FolderName);
        Assert.Contains(proxy.Transcript.Entries, e => e.Text.Contains("NO [TRYCREATE]", StringComparison.Ordinal));
        Assert.True(client.IsConnected);
    }

    private async Task<IList<UniqueId>> AppendAllAsync(ImapTestAccount account, FaultProxy proxy, IReadOnlyList<TestMessage> messages)
    {
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        return await client.Inbox.AppendAsync([.. messages.Select(m => (IAppendRequest)m.ToAppendRequest())], _cancellationToken);
    }

    private async Task<byte[]> AppendAndReadAsync(ImapClient client, byte[] frozen)
    {
        UniqueId? uid = await client.Inbox.AppendAsync(new AppendRequest(MimeMessage.Load(new MemoryStream(frozen), _cancellationToken)), _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        using Stream stored = await client.Inbox.GetStreamAsync(uid!.Value, _cancellationToken);
        using var copy = new MemoryStream();
        await stored.CopyToAsync(copy, _cancellationToken);
        return copy.ToArray();
    }

    private sealed class RecordingAppendRequest(MimeMessage message, MessageFlags flags, DateTimeOffset internalDate)
        : AppendRequest(message, flags, internalDate)
    {
        public List<string> Log { get; } = [];

        public override void OnStarted(IMailFolder folder) => Log.Add("started");

        public override void OnCompleted(IMailFolder folder, UniqueId? uid) => Log.Add($"completed {uid}");
    }
}
