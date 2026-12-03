using System.Security.Cryptography;
using System.Text;
using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Downloads;
using MailDesk.Infrastructure.Storage.Reading;
using MailDesk.Integration.Tests.MailKit;
using MailDesk.Integration.Tests.Mime;
using MailDesk.Integration.Tests.Sync;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;
using MailKit;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using MimeKit.Text;

namespace MailDesk.Integration.Tests.Downloads;

/// <summary>
/// 內文與附件的下載在真實的 IMAP 伺服器上，經由同步執行者的下載連線：M17（50 MB 附件只下載內文、離線時匯出回報需要連線並列出附件、
/// 恢復後匯出的位元組與伺服器相同）、傳輸編碼的解碼、舊式中文字元集的摘要、預抓、換副本與取消。
/// 每個測試最後確認所有連線只送出讀取類的命令，內容一律以 <c>BODY.PEEK</c> 抓取。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
public sealed class ContentDownloadDovecotTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task M17_a_message_with_a_50_mb_attachment_reads_with_its_body_alone_and_exports_the_server_bytes_once_connected()
    {
        const int AttachmentSize = 50 * 1024 * 1024;
        const string Text = "請在週五前確認附件中的數字。";
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        TestMessage seeded = new TestMessageBuilder(1).WithTextBody(Text).WithAttachment("archive.bin", AttachmentSize).Build();
        UniqueId uid = Assert.Single(await harness.Account.SeedAsync("INBOX", [seeded], _cancellationToken));
        harness.StartActor();
        await harness.WaitForSyncedAsync();
        MessageId message = await DownloadIntegration.MessageAsync(harness, "seed-1@example.com");
        MessageContentDownloader downloader = DownloadIntegration.Downloader(harness);

        // 只下載內文：可以閱讀，附件沒有被下載
        IReadOnlyList<MessageContentResult> bodies = await downloader.RequestBodiesAsync(new BodyRequest([message]), _cancellationToken);
        Assert.Equal(ContentOutcome.Completed, Assert.Single(bodies).Outcome);
        Assert.Equal(1, await DownloadIntegration.DownloadStateAsync(harness, message));
        var reader = new StorageThreadReader(harness.Reader, harness.Writer, harness.Store, harness.Content, NullLogger<StorageThreadReader>.Instance);
        MessageBody body = Assert.IsType<MessageBody>(await reader.GetBodyAsync(message, _cancellationToken));
        Assert.Equal(Text, body.Content.TrimEnd());
        Assert.Null(await DownloadIntegration.PartContentAsync(harness, message, "2"));
        Assert.DoesNotContain(harness.Proxy.Transcript.ClientCommands(), command => command.Contains("BODY.PEEK[2]", StringComparison.Ordinal));

        // 連線中斷：匯出回報需要連線，列出尚未下載的附件與它的大小
        ProxyRule cut = harness.Proxy.AddRule(new ProxyRule(command => command.Contains("BODY.PEEK[]", StringComparison.Ordinal), ProxyAction.CutBeforeCommand));
        using (var offline = new MemoryStream())
        {
            RawExportResult unavailable = await downloader.ExportRawAsync(message, offline, cancellationToken: _cancellationToken);
            await cut.Fired.WaitAsync(_cancellationToken);
            Assert.Equal(ContentOutcome.NeedsConnection, unavailable.Outcome);
            MissingPart missing = Assert.Single(unavailable.MissingParts);
            Assert.Equal(("2", ContentPartKind.Attachment, "archive.bin"), (missing.Section, missing.Kind, missing.FileName));
            Assert.InRange(missing.Size ?? 0, AttachmentSize, AttachmentSize + (AttachmentSize / 20));
            Assert.Equal(0, offline.Length);
        }

        Assert.Equal(1, await DownloadIntegration.DownloadStateAsync(harness, message));
        Assert.Equal(["1"], await harness.QueryAsync<string>("SELECT section FROM message_part WHERE message_id = @Id AND content_hash IS NOT NULL", new { Id = message.Value }));

        // 恢復連線：下載完整原始內容，完整性成為完整原始內容，匯出的位元組與伺服器上的原始郵件相同
        string exported = Path.Combine(harness.Root, "exported.eml");
        var progress = new ProgressRecorder();
        RawExportResult result;
        await using (FileStream file = File.Create(exported))
        {
            result = await downloader.ExportRawAsync(message, file, progress, _cancellationToken);
        }

        Assert.Equal(ContentOutcome.Completed, result.Outcome);
        Assert.Empty(result.MissingParts);
        Assert.Equal(2, await DownloadIntegration.DownloadStateAsync(harness, message));
        await using (FileStream file = File.OpenRead(exported))
        {
            Assert.Equal(await DownloadIntegration.ServerRawHashAsync(harness.Account, "INBOX", uid, _cancellationToken), await SHA256.HashDataAsync(file, _cancellationToken));
        }

        long length = new FileInfo(exported).Length;
        Assert.True(length > AttachmentSize, $"The export has only {length} bytes.");
        Assert.Equal(length, progress.Reports[^1].BytesReceived);
        Assert.True(progress.Reports.Count >= length / (1024 * 1024), $"Only {progress.Reports.Count} progress reports for {length} bytes.");
        Assert.Contains(harness.Proxy.Transcript.ClientCommands(), command => command.Contains("BODY.PEEK[]<0.1048576>", StringComparison.Ordinal));
        harness.AssertOnlyReadCommands();
    }

    [Fact]
    public async Task Base64_and_quoted_printable_parts_from_the_server_are_stored_as_their_decoded_bytes()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        var text = new TextPart(TextFormat.Plain) { ContentTransferEncoding = ContentEncoding.QuotedPrintable };
        text.SetText(Encoding.UTF8, "Café = 9 € — 會議記錄\r\nsecond line with trailing space \r\n");
        var image = new MimePart("image", "png")
        {
            Content = new MimeContent(new MemoryStream(RandomBytes(200_000, seed: 1))),
            ContentDisposition = new ContentDisposition(ContentDisposition.Inline),
            ContentTransferEncoding = ContentEncoding.Base64,
            ContentId = "chart@example.com",
        };
        var attachment = new MimePart("application", "pdf")
        {
            Content = new MimeContent(new MemoryStream(RandomBytes(300_000, seed: 2))),
            ContentDisposition = new ContentDisposition(ContentDisposition.Attachment),
            ContentTransferEncoding = ContentEncoding.Base64,
            FileName = "report.pdf",
        };
        MimeMessage source = Message("encodings@example.com", new Multipart("mixed") { text, image, attachment });
        await harness.Account.SeedAsync("INBOX", [new TestMessage(source, MessageFlags.None, DateTimeOffset.UtcNow)], _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();
        MessageId message = await DownloadIntegration.MessageAsync(harness, "encodings@example.com");
        MessageContentDownloader downloader = DownloadIntegration.Downloader(harness);

        await downloader.RequestBodiesAsync(new BodyRequest([message]), _cancellationToken);
        using var saved = new MemoryStream();
        Assert.Equal(ContentOutcome.Completed, await downloader.DownloadPartAsync(message, "3", saved, cancellationToken: _cancellationToken));

        Assert.Equal(Decoded(text), await DownloadIntegration.PartContentAsync(harness, message, "1"));
        Assert.Equal(Decoded(image), await DownloadIntegration.PartContentAsync(harness, message, "2"));
        Assert.Equal(Decoded(attachment), await DownloadIntegration.PartContentAsync(harness, message, "3"));
        Assert.Equal(Decoded(attachment), saved.ToArray());
        harness.AssertOnlyReadCommands();
    }

    [Theory]
    [InlineData("big5", "季度報告已更新，請在週五前確認。")]
    [InlineData("gb18030", "季度报告已更新，请在周五前确认。")]
    public async Task Legacy_chinese_bodies_from_the_server_produce_the_right_snippet(string charset, string content)
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        var text = new TextPart(TextFormat.Plain) { ContentTransferEncoding = ContentEncoding.Base64 };
        text.SetText(CodePagesEncodingProvider.Instance.GetEncoding(charset)!, content);
        MimeMessage source = Message($"{charset}@example.com", text);
        await harness.Account.SeedAsync("INBOX", [new TestMessage(source, MessageFlags.None, DateTimeOffset.UtcNow)], _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();
        MessageId message = await DownloadIntegration.MessageAsync(harness, $"{charset}@example.com");

        await DownloadIntegration.Downloader(harness).RequestBodiesAsync(new BodyRequest([message]), _cancellationToken);

        Assert.Equal(content, (await harness.QueryAsync<string>("SELECT snippet FROM message WHERE id = @Id", new { Id = message.Value })).Single());
        harness.AssertOnlyReadCommands();
    }

    [Fact]
    public async Task Prefetch_downloads_recent_bodies_only_with_body_peek_and_leaves_old_mail_alone()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        DateTimeOffset recent = DateTimeOffset.UtcNow - TimeSpan.FromDays(1);
        await harness.Account.SeedAsync(
            "INBOX",
            [
                new TestMessageBuilder(1).WithDate(recent).Build(),
                new TestMessageBuilder(2).WithDate(recent.AddMinutes(-1)).WithAttachment("large.bin", 100_000).Build(),
                new TestMessageBuilder(3).WithDate(DateTimeOffset.UtcNow - ContentPrefetcher.ReceivedWindow - TimeSpan.FromDays(1)).Build(),
            ],
            _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();
        MessageContentDownloader downloader = DownloadIntegration.Downloader(harness);
        await using ContentPrefetcher prefetcher = DownloadIntegration.Prefetcher(harness, downloader);

        await prefetcher.PrefetchAsync(harness.AccountId);

        MessageId first = await DownloadIntegration.MessageAsync(harness, "seed-1@example.com");
        MessageId second = await DownloadIntegration.MessageAsync(harness, "seed-2@example.com");
        MessageId old = await DownloadIntegration.MessageAsync(harness, "seed-3@example.com");
        Assert.Equal(1, await DownloadIntegration.DownloadStateAsync(harness, first));
        Assert.Equal(1, await DownloadIntegration.DownloadStateAsync(harness, second));
        Assert.Null(await DownloadIntegration.PartContentAsync(harness, second, "2"));
        Assert.Equal(0, await DownloadIntegration.DownloadStateAsync(harness, old));

        // BODY.PEEK 不讓伺服器上的郵件成為已讀
        FolderState inbox = await harness.Account.StateAsync("INBOX", _cancellationToken);
        Assert.All(inbox.Messages, m => Assert.False(m.Flags.HasFlag(MessageFlags.Seen)));
        harness.AssertOnlyReadCommands();
    }

    [Fact]
    public async Task A_copy_gone_from_its_folder_or_from_a_new_folder_generation_is_skipped_for_the_next_one()
    {
        // 手動時鐘：IDLE 通知的去抖動不會到期，所以同步不會在下載之前看到伺服器的變化
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, time: clock);
        TestMessage seeded = new TestMessageBuilder(1).WithDate(DateTimeOffset.UtcNow).WithTextBody("three copies").Build();
        UniqueId inboxUid = Assert.Single(await harness.Account.SeedAsync("INBOX", [seeded], _cancellationToken));
        await harness.Account.SeedAsync("Archive", [seeded], _cancellationToken);
        await harness.Account.SeedAsync("Trash", [seeded], _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();
        MessageId message = await DownloadIntegration.MessageAsync(harness, "seed-1@example.com");
        Assert.Equal(3, (await harness.QueryAsync<long>("SELECT count(*) FROM placement WHERE message_id = @Id", new { Id = message.Value })).Single());

        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            await seeder.ExpungeAsync("INBOX", [inboxUid], _cancellationToken);
            await seeder.ForceUidValidityChangeAsync("Archive", _cancellationToken);
        }

        IReadOnlyList<MessageContentResult> results = await DownloadIntegration.Downloader(harness).RequestBodiesAsync(new BodyRequest([message]), _cancellationToken);

        Assert.Equal(ContentOutcome.Completed, Assert.Single(results).Outcome);
        Assert.Equal("three copies", Encoding.UTF8.GetString((await DownloadIntegration.PartContentAsync(harness, message, "1"))!).TrimEnd());
        string[] commands = [.. DownloadIntegration.DownloadCommands(harness, "BODY.PEEK[1]").Select(Summarize)];
        Assert.Equal(["EXAMINE INBOX", "FETCH", "EXAMINE Archive", "EXAMINE Trash", "FETCH"], commands);
        harness.AssertOnlyReadCommands();
    }

    [Fact]
    public async Task Cancelling_a_large_download_leaves_no_temporary_file_and_a_later_request_downloads_it()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        TestMessage seeded = new TestMessageBuilder(1).WithDate(DateTimeOffset.UtcNow).WithAttachment("large.bin", 10 * 1024 * 1024).Build();
        await harness.Account.SeedAsync("INBOX", [seeded], _cancellationToken);
        harness.StartActor();
        await harness.WaitForSyncedAsync();
        MessageId message = await DownloadIntegration.MessageAsync(harness, "seed-1@example.com");
        MessageContentDownloader downloader = DownloadIntegration.Downloader(harness);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_cancellationToken);

        var cancelling = new ProgressRecorder(_ => cancel.Cancel());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => downloader.DownloadPartAsync(message, "2", Stream.Null, cancelling, cancel.Token));

        Assert.NotEmpty(cancelling.Reports);
        Assert.Empty(DownloadIntegration.ContentFiles(harness));
        Assert.Null(await DownloadIntegration.PartContentAsync(harness, message, "2"));

        using var saved = new MemoryStream();
        Assert.Equal(ContentOutcome.Completed, await downloader.DownloadPartAsync(message, "2", saved, cancellationToken: _cancellationToken));
        MimePart part = Assert.IsType<MimePart>(Assert.IsType<Multipart>(seeded.Message.Body)[1]);
        Assert.Equal(Decoded(part), saved.ToArray());
        harness.AssertOnlyReadCommands();
    }

    private static MimeMessage Message(string messageId, MimeEntity body)
    {
        var message = new MimeMessage { Subject = "Download test", MessageId = messageId, Date = DateTimeOffset.UtcNow, Body = body };
        message.From.Add(new MailboxAddress("Alice Example", "alice@example.com"));
        message.To.Add(new MailboxAddress("Bob Example", "bob@example.org"));
        return message;
    }

    private static byte[] RandomBytes(int length, int seed)
    {
        byte[] bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static byte[] Decoded(MimePart part)
    {
        using var decoded = new MemoryStream();
        (part.Content ?? throw new InvalidOperationException("The part has no content.")).DecodeTo(decoded);
        return decoded.ToArray();
    }

    /// <summary>命令的種類與資料夾，例如 <c>EXAMINE INBOX</c>、<c>FETCH</c>。</summary>
    private static string Summarize(string command) =>
        command.StartsWith("EXAMINE ", StringComparison.Ordinal)
            ? "EXAMINE " + command["EXAMINE ".Length..].Split(' ')[0].Trim('"')
            : command.StartsWith("UID FETCH", StringComparison.Ordinal) ? "FETCH" : command;
}
