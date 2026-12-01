using System.Text;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;
using MailKit;
using MailKit.Net.Imap;
using MimeKit;

namespace MailDesk.Integration.Tests.MailKit;

/// <summary>
/// 依結構按部分下載：巢狀部分的定位、文字與附件的解碼分工、部分標頭、完整原始內容、分段下載與進度，
/// 以及 Big5、GB18030、UTF-8 與宣告錯誤的字元集。
/// </summary>
public sealed class ImapBodyDownloadTests(DovecotFixture fixture)
{
    private const string PlainText = "這是純文字內容。\r\n第二行。\r\n";
    private const string Html = "<p>這是 HTML 內容 <img src=\"cid:logo@example.com\"></p>";

    private static readonly byte[] ImageBytes = [.. Enumerable.Range(0, 700).Select(i => (byte)(i * 7))];
    private static readonly byte[] PdfBytes = [.. Enumerable.Range(0, 5000).Select(i => (byte)(i * 13))];

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Body_structure_gives_part_specifiers_for_alternative_inside_related_inside_mixed()
    {
        (ImapClient client, FaultProxy proxy, IMessageSummary summary, _) = await AppendNestedAsync();
        await using (proxy)
        using (client)
        {
            Assert.Equal("multipart/mixed", summary.Body?.ContentType.MimeType);
            Assert.Equal("1.1.1", summary.TextBody?.PartSpecifier);
            Assert.Equal("1.1.2", summary.HtmlBody?.PartSpecifier);
            BodyPartBasic attachment = Assert.Single(summary.Attachments);
            Assert.Equal(("2", "季度報告.pdf"), (attachment.PartSpecifier, attachment.FileName));
            BodyPartBasic image = summary.BodyParts.Single(p => p.ContentType.MimeType == "image/png");

            // BODYSTRUCTURE 的 Content-ID 保留角括號，MimeKit 的 MimePart.ContentId 則沒有；比對 cid: 參照前要先去掉
            Assert.Equal(("1.2", "<logo@example.com>", false), (image.PartSpecifier, image.ContentId, image.IsAttachment));
            Assert.Equal(["1.1.1", "1.1.2", "1.2", "2"], summary.BodyParts.Select(p => p.PartSpecifier));
        }
    }

    [Fact]
    public async Task Text_part_download_fetches_its_mime_headers_and_body_and_mimekit_decodes_the_text()
    {
        (ImapClient client, FaultProxy proxy, IMessageSummary summary, _) = await AppendNestedAsync();
        await using (proxy)
        using (client)
        {
            TextPart text = Assert.IsType<TextPart>(await client.Inbox.GetBodyPartAsync(summary.UniqueId, summary.TextBody!, _cancellationToken));
            TextPart html = Assert.IsType<TextPart>(await client.Inbox.GetBodyPartAsync(summary.UniqueId, summary.HtmlBody!, _cancellationToken));

            Assert.Contains($"UID FETCH {summary.UniqueId} (BODY.PEEK[1.1.1.MIME] BODY.PEEK[1.1.1])", proxy.Transcript.ClientCommands());
            Assert.Contains($"UID FETCH {summary.UniqueId} (BODY.PEEK[1.1.2.MIME] BODY.PEEK[1.1.2])", proxy.Transcript.ClientCommands());
            Assert.Equal(ContentEncoding.QuotedPrintable, text.ContentTransferEncoding);
            Assert.Equal(PlainText, text.Text);
            Assert.Equal(Html, html.Text);
        }
    }

    [Fact]
    public async Task Attachment_download_returns_the_still_encoded_part_and_decoding_is_done_by_mimekit()
    {
        (ImapClient client, FaultProxy proxy, IMessageSummary summary, _) = await AppendNestedAsync();
        await using (proxy)
        using (client)
        {
            MimePart part = Assert.IsType<MimePart>(await client.Inbox.GetBodyPartAsync(summary.UniqueId, summary.Attachments.Single(), _cancellationToken));
            using var decoded = new MemoryStream();
            await part.Content!.DecodeToAsync(decoded, _cancellationToken);

            // MailKit 不使用伺服器的 BINARY 擴充；收到的是 base64 原文，由 MimeKit 在 DecodeTo 時解碼
            Assert.Equal(ContentEncoding.Base64, part.Content.Encoding);
            Assert.Equal("季度報告.pdf", part.FileName);
            Assert.Equal(PdfBytes, decoded.ToArray());
            Assert.DoesNotContain(proxy.Transcript.ClientCommands(), c => c.Contains("BINARY", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Part_headers_are_fetched_from_the_mime_section_with_rfc2231_file_names()
    {
        (ImapClient client, FaultProxy proxy, IMessageSummary summary, _) = await AppendNestedAsync();
        await using (proxy)
        using (client)
        {
            HeaderList headers = await client.Inbox.GetHeadersAsync(summary.UniqueId, summary.Attachments.Single(), _cancellationToken);

            Assert.Contains($"UID FETCH {summary.UniqueId} (BODY.PEEK[2.MIME])", proxy.Transcript.ClientCommands());
            Assert.True(ContentDisposition.TryParse(headers[HeaderId.ContentDisposition], out ContentDisposition? disposition));
            Assert.Equal("季度報告.pdf", disposition.FileName);
            Assert.Contains("filename*=utf-8''%E5%AD%A3%E5%BA%A6%E5%A0%B1%E5%91%8A.pdf", headers[HeaderId.ContentDisposition], StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Complete_raw_message_arrives_in_a_memory_buffer_identical_to_the_appended_bytes()
    {
        (ImapClient client, FaultProxy proxy, IMessageSummary summary, byte[] appended) = await AppendNestedAsync();
        await using (proxy)
        using (client)
        {
            var progress = new RecordingProgress();
            using Stream raw = await client.Inbox.GetStreamAsync(summary.UniqueId, _cancellationToken, progress);
            using var copy = new MemoryStream();
            await raw.CopyToAsync(copy, _cancellationToken);

            // 整封內容先完整讀進記憶體才交給呼叫端，進度回報的總量是整封大小
            Assert.Equal("MemoryBlockStream", raw.GetType().Name);
            Assert.Equal(appended, copy.ToArray());
            Assert.Equal((appended.LongLength, appended.LongLength), progress.Reports[^1]);
            Assert.All(progress.Reports, r => Assert.Equal(appended.LongLength, r.Total));
            Assert.Contains($"UID FETCH {summary.UniqueId} (BODY.PEEK[])", proxy.Transcript.ClientCommands());
        }
    }

    [Fact]
    public async Task Streams_callback_receives_each_message_already_buffered_for_copying_to_a_caller_stream()
    {
        (ImapClient client, FaultProxy proxy, IMessageSummary summary, byte[] appended) = await AppendNestedAsync();
        await using (proxy)
        using (client)
        {
            using var destination = new MemoryStream();
            string? streamType = null;
            await ((ImapFolder)client.Inbox).GetStreamsAsync(
                [summary.UniqueId],
                async (folder, index, uid, stream, token) =>
                {
                    streamType = stream.GetType().Name;
                    await stream.CopyToAsync(destination, token);
                },
                _cancellationToken);

            Assert.Equal("MemoryBlockStream", streamType);
            Assert.Equal(appended, destination.ToArray());
        }
    }

    [Fact]
    public async Task Partial_ranges_download_a_section_in_chunks_that_reassemble_exactly()
    {
        (ImapClient client, FaultProxy proxy, IMessageSummary summary, _) = await AppendNestedAsync();
        await using (proxy)
        using (client)
        {
            using Stream whole = await client.Inbox.GetStreamAsync(summary.UniqueId, "2", _cancellationToken);
            using var expected = new MemoryStream();
            await whole.CopyToAsync(expected, _cancellationToken);

            // 每次最多取 4096 位元組；最後一段較短，超過結尾的範圍回傳空的資料流，可據此續傳
            using var assembled = new MemoryStream();
            const int chunk = 4096;
            long offset = 0;
            while (true)
            {
                using Stream piece = await client.Inbox.GetStreamAsync(summary.UniqueId, "2", offset, chunk, _cancellationToken);
                await piece.CopyToAsync(assembled, _cancellationToken);
                offset += piece.Length;
                if (piece.Length < chunk)
                {
                    break;
                }
            }

            using Stream beyond = await client.Inbox.GetStreamAsync(summary.UniqueId, "2", offset + 10, chunk, _cancellationToken);

            Assert.Equal(expected.ToArray(), assembled.ToArray());
            Assert.Equal(0, beyond.Length);
            Assert.Contains($"UID FETCH {summary.UniqueId} (BODY.PEEK[2]<0.4096>)", proxy.Transcript.ClientCommands());
            Assert.Contains($"UID FETCH {summary.UniqueId} (BODY.PEEK[2]<4096.4096>)", proxy.Transcript.ClientCommands());
        }
    }

    [Theory]
    [InlineData("big5")]
    [InlineData("gb18030")]
    [InlineData("utf-8")]
    public async Task Traditional_chinese_text_and_subject_decode_by_the_declared_charset(string charset)
    {
        const string text = "測試繁體中文：郵件內容與主旨。\r\n";
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("王小明", "xiaoming.wang@example.com"));
        message.To.Add(new MailboxAddress("李小華", "xiaohua.li@example.org"));
        message.Headers.Replace(HeaderId.Subject, Encoding.GetEncoding(charset), "季度報告草稿");
        message.MessageId = $"{charset}@example.com";
        var body = new TextPart("plain");
        body.SetText(charset, text);
        message.Body = body;
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", [new TestMessage(message, MessageFlags.None, DateTimeOffset.Now)], _cancellationToken);
        using ImapClient client = await account.ConnectAsync(_cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);

        IMessageSummary summary = (await client.Inbox.FetchAsync([uids[0]], MessageSummaryItems.Envelope | MessageSummaryItems.BodyStructure, _cancellationToken)).Single();
        TextPart fetched = Assert.IsType<TextPart>(await client.Inbox.GetBodyPartAsync(uids[0], summary.TextBody!, _cancellationToken));

        Assert.Equal(charset, ((BodyPartText)summary.TextBody!).ContentType.Charset);
        Assert.Equal("季度報告草稿", summary.Envelope?.Subject);
        Assert.Equal(text, fetched.Text);
        Assert.StartsWith($"=?{charset}?b?", EncodedSubject(message), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Wrongly_declared_charsets_decode_to_garbage_and_get_text_with_the_right_encoding_recovers()
    {
        const string text = "測試繁體中文";
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        byte[] big5 = Encoding.GetEncoding("big5").GetBytes(text);
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync(
            "INBOX",
            [Mislabeled("declared-big5", utf8, "big5"), Mislabeled("declared-utf8", big5, "utf-8")],
            _cancellationToken);
        using ImapClient client = await account.ConnectAsync(_cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);

        TextPart utf8AsBig5 = await GetTextAsync(client, uids[0]);
        TextPart big5AsUtf8 = await GetTextAsync(client, uids[1]);

        // MimeKit 完全信任宣告的字元集；UTF-8 位元組當成 Big5 解出亂碼，Big5 位元組當成 UTF-8 解出替代字元
        Assert.NotEqual(text, utf8AsBig5.Text);
        Assert.DoesNotContain('�', utf8AsBig5.Text);
        Assert.Contains('�', big5AsUtf8.Text);
        Assert.Equal(text, utf8AsBig5.GetText(Encoding.UTF8));
        Assert.Equal(text, big5AsUtf8.GetText(Encoding.GetEncoding("big5")));
    }

    [Fact]
    public async Task Header_longer_than_16_kb_breaks_message_parsing_and_wipes_summary_headers_unless_the_limit_is_raised_before_connecting()
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Alice Example", "alice@example.com"));
        message.To.Add(new MailboxAddress("Bob Example", "bob@example.org"));
        message.Subject = "Very long References header";
        message.MessageId = "long-header@example.com";
        foreach (int i in Enumerable.Range(0, 600))
        {
            message.References.Add($"thread-message-{i:D4}@example.com");
        }

        message.Body = new TextPart("plain") { Text = "Body\r\n" };
        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", [new TestMessage(message, MessageFlags.None, DateTimeOffset.Now)], _cancellationToken);
        using ImapClient client = await account.ConnectAsync(_cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);

        // MimeKit 5 預設單一標頭上限 16 KB（ParserOptions.MaxHeaderLength）。超過時 GetMessageAsync 擲出 FormatException；
        // 摘要中的標頭則是整段靜默遺失：References 是空的，連同一段的 Message-ID 也拿不到
        Assert.Equal(16 * 1024, ParserOptions.Default.MaxHeaderLength);
        FormatException exception = await Assert.ThrowsAsync<FormatException>(() => client.Inbox.GetMessageAsync(uids[0], _cancellationToken));
        IMessageSummary summary = (await client.Inbox.FetchAsync(
            [uids[0]],
            new FetchRequest(MessageSummaryItems.UniqueId | MessageSummaryItems.References | MessageSummaryItems.Envelope)
            {
                Headers = new HeaderSet(["Message-ID"]),
            },
            _cancellationToken)).Single();
        Assert.StartsWith("Header at offset ", exception.Message, StringComparison.Ordinal);
        Assert.Empty(summary.References!);
        Assert.Empty(summary.Headers!);
        Assert.Equal("long-header@example.com", summary.Envelope?.MessageId);

        // 原始內容仍可下載，以放寬上限的 ParserOptions 自行解析
        using Stream raw = await client.Inbox.GetStreamAsync(uids[0], _cancellationToken);
        MimeMessage parsed = await MimeMessage.LoadAsync(new ParserOptions { MaxHeaderLength = 1024 * 1024 }, raw, _cancellationToken);
        Assert.Equal(600, parsed.References.Count);

        // ParserOptions.Default 是用戶端第一次開啟資料夾、解析郵件時取用的，之後就固定下來：
        // 放寬期間才開始使用的用戶端採用新上限，之前已經用過的用戶端仍是 16 KB。所以要在程式啟動、建立任何用戶端之前設定
        int defaultLimit = ParserOptions.Default.MaxHeaderLength;
        using ImapClient relaxed = await account.ConnectAsync(_cancellationToken);
        Exception? oldClient;
        try
        {
            ParserOptions.Default.MaxHeaderLength = 1024 * 1024;
            await relaxed.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
            Assert.Equal(600, (await relaxed.Inbox.GetMessageAsync(uids[0], _cancellationToken)).References.Count);
            oldClient = await Record.ExceptionAsync(() => client.Inbox.GetMessageAsync(uids[0], _cancellationToken));
        }
        finally
        {
            ParserOptions.Default.MaxHeaderLength = defaultLimit;
        }

        Assert.IsType<FormatException>(oldClient);
        Assert.Equal(600, (await relaxed.Inbox.GetMessageAsync(uids[0], _cancellationToken)).References.Count);
        Assert.Equal(600, (await relaxed.Inbox.FetchAsync([uids[0]], MessageSummaryItems.References, _cancellationToken)).Single().References?.Count);
    }

    [Fact]
    public void Without_registering_code_pages_mimekit_cannot_encode_big5_and_decodes_it_as_latin_1()
    {
        // 這些結果在任何測試執行之前，以另一份尚未登錄 CodePagesEncodingProvider 的 MimeKit 記錄；MimeKit 5 不會自行登錄
        NotSupportedException exception = Assert.IsType<NotSupportedException>(CodePageEncodings.SetTextBeforeRegistration);
        Assert.Equal("The 'big5' encoding is not supported.", exception.Message);
        Assert.Equal(Encoding.Latin1.GetString(CodePageEncodings.Big5Sample), CodePageEncodings.TextBeforeRegistration);
    }

    [Fact]
    public void Registering_code_pages_after_mimekit_first_used_a_charset_has_no_effect_on_it()
    {
        // MimeKit 在第一次用到字元集時建立自己的字元集對照表，之後才登錄的編碼它看不到；登錄必須在程式啟動時最先完成
        Assert.IsType<NotSupportedException>(CodePageEncodings.SetTextAfterLateRegistration);
        Assert.Equal("big5", Encoding.GetEncoding("big5").WebName);
    }

    private static string EncodedSubject(MimeMessage message) =>
        Encoding.ASCII.GetString(message.Headers[message.Headers.IndexOf(HeaderId.Subject)].RawValue).Trim();

    private static TestMessage Mislabeled(string id, byte[] bytes, string declaredCharset)
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Alice Example", "alice@example.com"));
        message.To.Add(new MailboxAddress("Bob Example", "bob@example.org"));
        message.Subject = id;
        message.MessageId = $"{id}@example.com";
        var body = new TextPart("plain")
        {
            Content = new MimeContent(new MemoryStream(bytes)),
            ContentTransferEncoding = ContentEncoding.Base64,
        };
        body.ContentType.Charset = declaredCharset;
        message.Body = body;
        return new TestMessage(message, MessageFlags.None, DateTimeOffset.Now);
    }

    private async Task<TextPart> GetTextAsync(ImapClient client, UniqueId uid)
    {
        IMessageSummary summary = (await client.Inbox.FetchAsync([uid], MessageSummaryItems.BodyStructure, _cancellationToken)).Single();
        return Assert.IsType<TextPart>(await client.Inbox.GetBodyPartAsync(uid, summary.TextBody!, _cancellationToken));
    }

    /// <summary>附加一封 mixed(related(alternative(text, html), image), pdf) 的郵件，透過代理開啟收件匣並取得結構。</summary>
    private async Task<(ImapClient Client, FaultProxy Proxy, IMessageSummary Summary, byte[] Appended)> AppendNestedAsync()
    {
        var text = new TextPart("plain");
        text.SetText(Encoding.UTF8, PlainText);
        text.ContentTransferEncoding = ContentEncoding.QuotedPrintable;
        var html = new TextPart("html");
        html.SetText(Encoding.UTF8, Html);
        var image = new MimePart("image", "png")
        {
            Content = new MimeContent(new MemoryStream(ImageBytes)),
            ContentId = "logo@example.com",
            ContentDisposition = new ContentDisposition(ContentDisposition.Inline),
            ContentTransferEncoding = ContentEncoding.Base64,
        };
        var attachment = new MimePart("application", "pdf")
        {
            Content = new MimeContent(new MemoryStream(PdfBytes)),
            ContentDisposition = new ContentDisposition(ContentDisposition.Attachment),
            ContentTransferEncoding = ContentEncoding.Base64,
            FileName = "季度報告.pdf",
        };
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("王小明", "xiaoming.wang@example.com"));
        message.To.Add(new MailboxAddress("李小華", "xiaohua.li@example.org"));
        message.Subject = "巢狀結構";
        message.MessageId = "nested@example.com";
        message.Body = new Multipart("mixed") { new MultipartRelated { new MultipartAlternative { text, html }, image }, attachment };
        byte[] appended = MimeBytes.Of(message);

        ImapTestAccount account = fixture.CreateAccount();
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", [new TestMessage(message, MessageFlags.None, DateTimeOffset.Now)], _cancellationToken);
        FaultProxy proxy = fixture.StartProxy();
        ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);
        IMessageSummary summary = (await client.Inbox.FetchAsync([uids[0]], MessageSummaryItems.UniqueId | MessageSummaryItems.BodyStructure, _cancellationToken)).Single();
        return (client, proxy, summary, appended);
    }

    private sealed class RecordingProgress : ITransferProgress
    {
        public List<(long Transferred, long Total)> Reports { get; } = [];

        public void Report(long bytesTransferred, long totalSize) => Reports.Add((bytesTransferred, totalSize));

        public void Report(long bytesTransferred) => Reports.Add((bytesTransferred, -1));
    }
}
