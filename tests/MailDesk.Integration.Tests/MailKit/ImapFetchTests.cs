using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;
using MailKit;
using MailKit.Net.Imap;
using MimeKit;

namespace MailDesk.Integration.Tests.MailKit;

/// <summary>抓取摘要：各種項目的內容與型別、標頭子集、預覽文字、批次大小，以及抓取途中斷線時呼叫端拿得到什麼。</summary>
public sealed class ImapFetchTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Summary_items_carry_envelope_flags_keywords_internal_date_64_bit_size_modseq_and_structure()
    {
        ImapTestAccount account = fixture.CreateAccount();
        DateTimeOffset internalDate = new(2026, 3, 4, 5, 6, 7, TimeSpan.FromHours(8));
        TestMessage message = new TestMessageBuilder(11)
            .WithSubject("季度報告草稿")
            .WithFrom("王小明", "xiaoming.wang@example.com")
            .WithHtmlBody("<p>內容</p>")
            .WithAttachment("data.bin", 1000)
            .Build();
        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        UniqueId? uid = await client.Inbox.AppendAsync(
            new AppendRequest(message.Message, MessageFlags.Seen, internalDate) { Keywords = new HashSet<string>(["$Project"]) },
            _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);

        IMessageSummary summary = Assert.Single(await client.Inbox.FetchAsync(
            [uid!.Value],
            MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.Flags | MessageSummaryItems.InternalDate
                | MessageSummaryItems.Size | MessageSummaryItems.ModSeq | MessageSummaryItems.BodyStructure,
            _cancellationToken));

        Assert.Contains($"UID FETCH {uid} (UID FLAGS INTERNALDATE RFC822.SIZE ENVELOPE BODYSTRUCTURE MODSEQ)", proxy.Transcript.ClientCommands());
        Assert.Equal("季度報告草稿", summary.Envelope?.Subject);
        Assert.Equal("王小明", summary.Envelope?.From.Mailboxes.Single().Name);
        Assert.Equal("seed-11@example.com", summary.Envelope?.MessageId);
        Assert.Equal(MessageFlags.Seen, summary.Flags);
        Assert.Equal(["$Project"], summary.Keywords);
        Assert.Equal(internalDate, summary.InternalDate);
        long? size = summary.Size;
        Assert.Equal(MimeBytes.Of(message.Message).LongLength, size);
        Assert.True(summary.ModSeq > 0);
        Assert.Equal("multipart/mixed", summary.Body?.ContentType.MimeType);
        Assert.Equal("1.2", summary.HtmlBody?.PartSpecifier);
        Assert.Equal("data.bin", summary.Attachments.Single().FileName);
    }

    [Fact]
    public async Task Header_subset_is_fetched_with_header_fields_and_absent_headers_are_simply_missing()
    {
        ImapTestAccount account = fixture.CreateAccount();
        MimeMessage reply = new TestMessageBuilder(12)
            .WithMessageId("reply-12@example.com")
            .WithInReplyTo("original-11@example.com")
            .WithReferences("root-1@example.com", "original-11@example.com")
            .Build()
            .Message;
        reply.Headers.Add("List-Unsubscribe", "<mailto:leave@example.org>");
        IReadOnlyList<UniqueId> uids = await account.SeedAsync(
            "INBOX",
            [new TestMessage(reply, MessageFlags.None, reply.Date), new TestMessageBuilder(13).Build()],
            _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        var request = new FetchRequest(MessageSummaryItems.UniqueId | MessageSummaryItems.References)
        {
            Headers = new HeaderSet(["In-Reply-To", "Message-ID", "List-Unsubscribe"]),
        };

        IList<IMessageSummary> summaries = await client.Inbox.FetchAsync([.. uids], request, _cancellationToken);

        Assert.Contains(proxy.Transcript.ClientCommands(), c => c.StartsWith("UID FETCH 1:2 (UID BODY.PEEK[HEADER.FIELDS (", StringComparison.Ordinal));
        IMessageSummary withThread = summaries.Single(s => s.UniqueId == uids[0]);
        Assert.Equal(["root-1@example.com", "original-11@example.com"], withThread.References);
        Assert.Equal("<original-11@example.com>", withThread.Headers![HeaderId.InReplyTo]);
        Assert.Equal("<mailto:leave@example.org>", withThread.Headers![HeaderId.ListUnsubscribe]);
        IMessageSummary plain = summaries.Single(s => s.UniqueId == uids[1]);
        Assert.Empty(plain.References!);
        Assert.Null(plain.Headers![HeaderId.InReplyTo]);
        Assert.Equal("<seed-13@example.com>", plain.Headers![HeaderId.MessageId]);
    }

    [Fact]
    public async Task Preview_text_uses_the_server_preview_when_advertised_and_downloads_the_text_part_otherwise()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync(
            "INBOX",
            [new TestMessageBuilder(14).WithTextBody("第一段文字。\r\n第二段文字。\r\n").WithHtmlBody("<p>HTML 版本</p>").Build()],
            _cancellationToken);
        await using FaultProxy withPreview = fixture.StartProxy();
        await using FaultProxy withoutPreview = fixture.StartProxy();
        withoutPreview.HideCapabilities("PREVIEW", "PREVIEW=FUZZY", "SNIPPET=FUZZY");

        string? server = await FetchPreviewAsync(account, withPreview, uids[0]);
        string? local = await FetchPreviewAsync(account, withoutPreview, uids[0]);

        Assert.Contains($"UID FETCH {uids[0]} (UID PREVIEW)", withPreview.Transcript.ClientCommands());
        Assert.DoesNotContain(withoutPreview.Transcript.ClientCommands(), c => c.Contains("PREVIEW", StringComparison.Ordinal));
        Assert.Equal("第一段文字。 第二段文字。", server);
        Assert.Equal("第一段文字。 第二段文字。", local);
    }

    [Fact]
    public async Task Whole_folder_fetch_is_one_command_and_a_long_uid_list_is_not_split()
    {
        ImapTestAccount account = fixture.CreateAccount();
        await account.SeedAsync("INBOX", 3, _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);

        IList<IMessageSummary> all = await client.Inbox.FetchAsync(0, -1, MessageSummaryItems.UniqueId, _cancellationToken);

        // 不存在的 UID 不影響結果，用來產生一個不連續、很長的 UID 集合
        UniqueId[] scattered = [.. Enumerable.Range(0, 5000).Select(i => new UniqueId((uint)(2 * i) + 1))];
        IList<IMessageSummary> some = await client.Inbox.FetchAsync(scattered, MessageSummaryItems.Flags, _cancellationToken);

        Assert.Equal(3, all.Count);
        Assert.Equal([new UniqueId(1), new UniqueId(3)], some.Select(s => s.UniqueId));
        IReadOnlyList<string> commands = proxy.Transcript.ClientCommands();
        Assert.Contains("FETCH 1:* UID", commands);
        string uidFetch = Assert.Single(commands, c => c.StartsWith("UID FETCH ", StringComparison.Ordinal));
        Assert.True(uidFetch.Length > 20_000, $"The UID set was {uidFetch.Length} characters.");
    }

    [Fact]
    public async Task Connection_cut_mid_fetch_delivers_earlier_summaries_only_through_the_fetched_event()
    {
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", 10, _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        proxy.AddRule(new ProxyRule("UID FETCH", ProxyAction.CutAfterReplyLines(4)));
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        var delivered = new List<UniqueId>();
        client.Inbox.MessageSummaryFetched += (_, e) => delivered.Add(e.Message.UniqueId);
        var request = new RecordingFetchRequest(MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope);

        ImapProtocolException exception = await Assert.ThrowsAsync<ImapProtocolException>(
            () => client.Inbox.FetchAsync([.. uids], request, _cancellationToken));

        // 回傳值整個遺失；斷線前收到的四封只能從事件取得，請求的完成回呼不會被呼叫
        Assert.Equal(ProtocolErrorType.UnexpectedDisconnect, exception.ErrorType);
        Assert.Equal(uids.Take(4), delivered);
        Assert.Equal(["started 1:10"], request.Log);
        Assert.False(client.IsConnected);
    }

    private async Task<string?> FetchPreviewAsync(ImapTestAccount account, FaultProxy proxy, UniqueId uid)
    {
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        IList<IMessageSummary> summaries = await client.Inbox.FetchAsync([uid], MessageSummaryItems.UniqueId | MessageSummaryItems.PreviewText, _cancellationToken);
        return summaries.Single().PreviewText;
    }

    private sealed class RecordingFetchRequest(MessageSummaryItems items) : FetchRequest(items)
    {
        public List<string> Log { get; } = [];

        public override void OnStarted(IMailFolder folder, IList<UniqueId> uids) => Log.Add($"started {new UniqueIdSet(uids)}");

        public override void OnCompleted(IMailFolder folder, IList<UniqueId> uids) => Log.Add($"completed {new UniqueIdSet(uids)}");
    }
}
