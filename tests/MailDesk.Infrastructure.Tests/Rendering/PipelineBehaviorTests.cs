using System.Globalization;
using System.Security.Cryptography;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Reading;
using MailDesk.Infrastructure.Rendering;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using static MailDesk.Infrastructure.Tests.Rendering.RenderingTesting;

namespace MailDesk.Infrastructure.Tests.Rendering;

/// <summary>
/// 整個服務的行為：快取的鍵、部分的失敗隔離與日誌、取消、在地化的文字、多個內文部分的順序，
/// 以及管線不修改原始內容（以真實的內容檔案區與郵件資料庫驗證）。
/// </summary>
public sealed class PipelineBehaviorTests
{
    [Fact]
    public async Task The_same_request_is_served_from_the_cache_without_reading_parts_again()
    {
        var renderer = new Renderer();
        renderer.Parts.Add("2", Png);
        MessageRenderRequest request = Html("<img src=\"cid:x\">", inline: [new InlinePartInfo("2", "<x>", "image/png", 10, true)]);

        RenderedMessage first = await renderer.RenderAsync(request);
        RenderedMessage second = await renderer.RenderAsync(request with { Bodies = [new BodyText("1", BodyTextFormat.Html, "<img src=\"cid:x\">")] });

        Assert.Same(first, second);
        Assert.Single(renderer.Parts.Opened);
    }

    [Fact]
    public async Task Every_input_that_changes_the_output_is_part_of_the_cache_key()
    {
        var renderer = new Renderer();
        renderer.Parts.Add("2", Png);
        InlinePartInfo downloaded = new("2", "<x>", "image/png", 10, true);
        MessageRenderRequest request = Html("<p>x</p><img src=\"cid:x\">", inline: [downloaded]);
        RenderedMessage original = await renderer.RenderAsync(request);

        MessageRenderRequest[] variants =
        [
            request with { Context = Context(scheme: ReaderColorScheme.Light) },
            request with { Context = Context(originalColors: true) },
            request with { Context = Context(remoteAllowed: true) },
            request with { Untruncated = true },
            request with { Message = new MessageId(43) },
            request with { InlineParts = [downloaded with { IsDownloaded = false }] },
            request with { Bodies = [new BodyText("1", BodyTextFormat.Html, "<p>y</p><img src=\"cid:x\">")] },
            request with { Bodies = [new BodyText("1", BodyTextFormat.PlainText, "<p>x</p><img src=\"cid:x\">")] },
        ];

        foreach (MessageRenderRequest variant in variants)
        {
            Assert.NotSame(original, await renderer.RenderAsync(variant));
        }

        Assert.Same(original, await renderer.RenderAsync(request));
    }

    [Fact]
    public async Task Allowing_remote_content_for_a_message_in_junk_shares_the_blocked_result()
    {
        var renderer = new Renderer();
        MessageRenderRequest blocked = Html("<img src=\"https://img.example.com/a.png\">", Context(junk: true));

        RenderedMessage first = await renderer.RenderAsync(blocked);
        RenderedMessage second = await renderer.RenderAsync(blocked with { Context = Context(remoteAllowed: true, junk: true) });

        Assert.Same(first, second);
    }

    [Fact]
    public async Task The_cache_keeps_the_most_recent_hundred_messages()
    {
        var renderer = new Renderer();
        renderer.Parts.Add("2", Png);
        for (int i = 0; i <= 100; i++)
        {
            renderer.Parts.Add("2", Png, new MessageId(1000 + i));
        }

        MessageRenderRequest Request(int i) => Html("<img src=\"cid:x\">", inline: [new InlinePartInfo("2", "<x>", "image/png", 10, true)]) with { Message = new MessageId(1000 + i) };
        for (int i = 0; i <= 100; i++)
        {
            await renderer.RenderAsync(Request(i));
        }

        await renderer.RenderAsync(Request(100));
        Assert.Equal(101, renderer.Parts.Opened.Count);
        await renderer.RenderAsync(Request(0));
        Assert.Equal(102, renderer.Parts.Opened.Count);
    }

    [Fact]
    public async Task A_frame_document_contains_only_the_images_of_its_own_message()
    {
        var renderer = new Renderer();
        renderer.Parts.Add("2", Png, new MessageId(1));
        InlinePartInfo[] parts = [new InlinePartInfo("2", "<x>", "image/png", 10, true)];

        RenderedMessage own = await renderer.RenderAsync(Html("<img src=\"cid:x\">", inline: parts) with { Message = new MessageId(1) });
        RenderedMessage other = await renderer.RenderAsync(Html("<img src=\"cid:x\">", inline: parts) with { Message = new MessageId(2) });

        Assert.Contains("data:image/png", own.FrameContent, StringComparison.Ordinal);
        Assert.DoesNotContain("data:image/png", other.FrameContent, StringComparison.Ordinal);
        Assert.Equal(["2"], other.PendingInlineSections);
    }

    [Fact]
    public async Task A_failing_part_is_replaced_by_a_notice_while_the_other_parts_render_and_nothing_is_cached()
    {
        var logger = new CapturingLogger();
        var parts = new ThrowingPartContent();
        var renderer = new MessageRenderer(parts, new FakeRemoteImageFetcher(), logger);
        var request = new MessageRenderRequest(
            Message,
            [
                new BodyText("1", BodyTextFormat.PlainText, "First part"),
                new BodyText("2", BodyTextFormat.Html, "<p>Second part with secret words</p><img src=\"cid:x\">"),
                new BodyText("3", BodyTextFormat.Html, "<p>Third part</p>"),
            ],
            [new InlinePartInfo("9", "<x>", "image/png", 10, true)],
            Context());

        RenderedMessage rendered = await WithCulture("en", () => renderer.RenderAsync(request, Token));
        await renderer.RenderAsync(request, Token);

        Assert.Contains("First part", rendered.FrameContent, StringComparison.Ordinal);
        Assert.Contains("<div>This part of the message can't be displayed</div>", System.Net.WebUtility.HtmlDecode(rendered.FrameContent), StringComparison.Ordinal);
        Assert.DoesNotContain("Second part", rendered.FrameContent, StringComparison.Ordinal);
        Assert.Contains("Third part", rendered.FrameContent, StringComparison.Ordinal);
        Assert.Contains(new RenderProblem(RenderProblemKind.PartFailed, "2"), rendered.Problems);
        Assert.Equal(2, parts.Calls);

        string entry = Assert.Single(logger.Entries.Distinct());
        Assert.Contains("42", entry, StringComparison.Ordinal);
        Assert.Contains("Part 2", entry, StringComparison.Ordinal);
        Assert.Contains(nameof(IOException), entry, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", entry, StringComparison.Ordinal);
        Assert.DoesNotContain("example", entry, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("zh-TW", "無法顯示這段內容")]
    [InlineData("en-US", "This part of the message can")]
    public async Task The_notice_follows_the_interface_culture(string culture, string expected)
    {
        var renderer = new MessageRenderer(new ThrowingPartContent(), new FakeRemoteImageFetcher(), NullLogger<MessageRenderer>.Instance);

        RenderedMessage rendered = await WithCulture(culture, () => renderer.RenderAsync(Html("<img src=\"cid:x\">", inline: [new InlinePartInfo("9", "<x>", "image/png", 10, true)]), Token));

        Assert.Contains(expected, System.Net.WebUtility.HtmlDecode(rendered.FrameContent), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancellation_is_not_swallowed()
    {
        var renderer = new Renderer();
        renderer.Fetcher.Delay = TimeSpan.FromSeconds(30);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        cancellation.CancelAfter(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            renderer.Service.RenderAsync(Html("<img src=\"https://img.example.com/slow.png\">", Context(remoteAllowed: true)), cancellation.Token));
    }

    [Fact]
    public async Task Body_parts_are_rendered_in_order_in_the_same_frame_document()
    {
        var request = new MessageRenderRequest(
            Message,
            [new BodyText("1.1", BodyTextFormat.Html, "<p>html first</p>"), new BodyText("1.2", BodyTextFormat.PlainText, "plain second")],
            [],
            Context());

        RenderedMessage rendered = await RenderAsync(request);

        Assert.Equal(
            "<p>html first</p><div class=\"md-plain\" style=\"white-space: pre-wrap; overflow-wrap: anywhere\">plain second</div>",
            rendered.FrameContent);
        Assert.Equal(MessageRenderer.FrameContentSecurityPolicy, rendered.FrameCsp);
        Assert.Equal(Message, rendered.Message);
    }

    [Fact]
    public async Task The_pipeline_never_changes_the_content_files_or_the_input_text()
    {
        using var mail = new MailFixture();
        string scratch = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            string contentDirectory = ProfileLayout.Resolve(scratch).ContentDirectory;
            var content = new ContentStore(contentDirectory, NullLogger<ContentStore>.Instance);
            AccountId account = await mail.AddAccountAsync();
            FolderId inbox = await mail.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
            StoredMessage message = await mail.DeliverAsync(account, inbox, TestMail.Message(
                "<original@example.com>",
                subject: "original",
                parts:
                [
                    new MessagePart("1", "text/html", PartRole.Body) { Charset = "utf-8", Size = 100 },
                    new MessagePart("2", "image/png", PartRole.Inline) { ContentId = "chart@example.com", Size = Png.Length },
                ]), 1);
            StoredContent stored = await content.WriteAsync(Png, Token);
            await mail.WriteAsync(t => mail.Store.WritePartContent(t, message.Id, "2", stored.Hash.Value, stored.Length));

            string html = "<script>x()</script><p style=\"position: fixed\">報告 https://example.com</p><img src=\"cid:chart@example.com\">";
            string text = "> quoted\nwww.example.com";
            var request = new MessageRenderRequest(
                message.Id,
                [new BodyText("1", BodyTextFormat.Html, html), new BodyText("3", BodyTextFormat.PlainText, text)],
                [new InlinePartInfo("2", "<chart@example.com>", "image/png", Png.Length, true)],
                Context());
            string filesBefore = HashFiles(contentDirectory);
            string textBefore = Hash(html + "\0" + text);

            var renderer = new MessageRenderer(new MessagePartContent(mail.Storage, content), new FakeRemoteImageFetcher(), NullLogger<MessageRenderer>.Instance);
            RenderedMessage rendered = await renderer.RenderAsync(request, Token);

            Assert.Contains($"data:image/png;base64,{Convert.ToBase64String(Png)}", rendered.FrameContent, StringComparison.Ordinal);
            Assert.Equal(filesBefore, HashFiles(contentDirectory));
            Assert.Equal(textBefore, Hash(request.Bodies[0].Text + "\0" + request.Bodies[1].Text));
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    private static string HashFiles(string directory) => string.Join('\n', Directory
        .EnumerateFiles(directory, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal)
        .Select(file => $"{Path.GetRelativePath(directory, file)} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))} {File.GetLastWriteTimeUtc(file):O}"));

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));

    private static async Task<T> WithCulture<T>(string name, Func<Task<T>> action)
    {
        CultureInfo previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(name);
        try
        {
            return await action();
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    /// <summary>讀取內容時一律失敗的內嵌部分來源（模擬內容檔案區的錯誤）。</summary>
    private sealed class ThrowingPartContent : IMessagePartContent
    {
        private int _calls;

        public int Calls => _calls;

        public ValueTask<OpenedPart?> OpenAsync(MessageId message, string section, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            throw new IOException("The content store failed for C:\\profile\\content\\secret.example.com");
        }
    }

    /// <summary>記錄格式化後的日誌訊息。</summary>
    private sealed class CapturingLogger : ILogger<MessageRenderer>
    {
        public List<string> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Entries)
            {
                Entries.Add(formatter(state, exception) + (exception is null ? string.Empty : " " + exception));
            }
        }
    }
}
