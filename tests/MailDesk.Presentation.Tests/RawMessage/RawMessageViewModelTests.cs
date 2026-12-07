using System.Text;
using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.RawMessage;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Reading.Safety;

namespace MailDesk.Presentation.Tests.RawMessage;

/// <summary>
/// 原始郵件視窗：顯示完整原始內容（尚未下載時由內容服務先下載），永不轉譯；離線時顯示已有的標頭與說明；
/// 以 UTF-8 或逐位元組的 Latin-1 呈現；不分大小寫的尋找可以前後循環；全部複製。
/// </summary>
public sealed class RawMessageViewModelTests : IDisposable
{
    private static readonly ThreadId Thread = new(7);
    private static readonly MessageId Message = new(70);

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly RawContent _content = new();
    private readonly FakeThreadReader _threads = new();
    private readonly RecordingTextClipboard _clipboard = new();

    public RawMessageViewModelTests()
    {
        _threads.Threads[Thread] = new ThreadContent(Thread, new AccountId(1), "季度報告", [
            new ThreadMessage(
                Message,
                new EmailAddress("Alice", "alice@example.com"),
                [new EmailAddress(null, "bob@example.org")],
                [],
                new DateTimeOffset(2026, 12, 1, 9, 30, 0, TimeSpan.FromHours(8)),
                IsUnread: false,
                IsDraft: false,
                [],
                BodyAvailability.HeadersOnly)
            {
                MessageIdHeader = "<report@example.com>",
            },
        ]);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _culture.Dispose();

    [Fact]
    public async Task The_full_raw_content_is_shown_as_plain_text_without_any_rendering()
    {
        const string Raw = "Subject: Hello\r\nContent-Type: text/html\r\n\r\n<script>alert(1)</script><img src=\"https://example.org/x.png\">\r\n";
        _content.Raw = Encoding.UTF8.GetBytes(Raw);
        RawMessageViewModel view = RawMessageViewModel.ForMessage(Thread, Message, "Hello", _content, _threads, _clipboard);
        Assert.Equal(RawMessageState.Loading, view.State);

        await view.LoadAsync(Token);

        Assert.Equal(RawMessageState.Complete, view.State);
        Assert.Equal(Raw, view.Text);
        Assert.Null(view.Notice);
        Assert.Equal("原始郵件：Hello", view.Title);
        Assert.Equal([Message], _content.Exported);
    }

    [Fact]
    public async Task Offline_the_headers_already_known_are_shown_with_an_explanation()
    {
        _content.Outcome = ContentOutcome.NeedsConnection;
        RawMessageViewModel view = RawMessageViewModel.ForMessage(Thread, Message, "季度報告", _content, _threads, _clipboard);

        await view.LoadAsync(Token);

        Assert.Equal(RawMessageState.HeadersOnly, view.State);
        Assert.Contains("無法連線", view.Notice, StringComparison.Ordinal);
        Assert.Equal(
            "From: Alice <alice@example.com>\r\nTo: bob@example.org\r\nSubject: 季度報告\r\nDate: Tue, 01 Dec 2026 09:30:00 +0800\r\nMessage-ID: <report@example.com>\r\n",
            view.Text);
    }

    [Fact]
    public async Task Other_failures_and_missing_messages_are_explained()
    {
        _content.Outcome = ContentOutcome.NotOnServer;
        RawMessageViewModel unavailable = RawMessageViewModel.ForMessage(Thread, Message, null, _content, _threads, _clipboard);
        RawMessageViewModel missing = RawMessageViewModel.ForMessage(Thread, new MessageId(71), null, _content, _threads, _clipboard);

        await unavailable.LoadAsync(Token);
        await missing.LoadAsync(Token);

        Assert.Equal((RawMessageState.HeadersOnly, "原始郵件"), (unavailable.State, unavailable.Title));
        Assert.DoesNotContain("無法連線", unavailable.Notice, StringComparison.Ordinal);
        Assert.Equal((RawMessageState.NotFound, string.Empty), (missing.State, missing.Text));
        Assert.NotNull(missing.Notice);
    }

    [Fact]
    public void Bytes_that_are_not_utf8_are_shown_one_character_per_byte()
    {
        Assert.Equal("Café", RawMessageViewModel.Decode([0x43, 0x61, 0x66, 0xE9]));
        Assert.Equal("會議", RawMessageViewModel.Decode(Encoding.UTF8.GetBytes("會議")));
    }

    [Fact]
    public async Task Finding_ignores_case_and_wraps_around_in_both_directions()
    {
        RawMessageViewModel view = RawMessageViewModel.ForContent("Hello", Encoding.ASCII.GetBytes("From: a\r\nfrom: b\r\nFROM: c\r\n"), _clipboard);
        await view.LoadAsync(Token);

        view.FindText = "from";
        Assert.Equal((3, (0, 4), "第 1 個，共 3 個"), (view.MatchCount, view.CurrentMatch!.Value, view.MatchText));

        view.FindNext();
        view.FindNext();
        Assert.Equal((18, 4), view.CurrentMatch);
        view.FindNext();
        Assert.Equal((0, 4), view.CurrentMatch);
        view.FindPrevious();
        Assert.Equal((18, 4), view.CurrentMatch);

        view.FindText = "missing";
        Assert.Equal((0, null, "找不到"), (view.MatchCount, view.CurrentMatch, view.MatchText));
        view.FindText = string.Empty;
        Assert.Null(view.MatchText);
    }

    [Fact]
    public async Task Copy_puts_all_the_text_on_the_clipboard()
    {
        RawMessageViewModel view = RawMessageViewModel.ForContent(null, Encoding.ASCII.GetBytes("Subject: x\r\n\r\nbody\r\n"), _clipboard);
        await view.LoadAsync(Token);

        Assert.Equal("已複製原始內容。", view.Copy());
        Assert.Equal(["Subject: x\r\n\r\nbody\r\n"], _clipboard.Texts);
        Assert.Equal("剪貼簿正被其他程式使用，請稍後再試。", RawMessageViewModel.ForContent(null, default, clipboard: null).Copy());
    }

    /// <summary>完整原始內容的匯出：依設定的結果寫入原始內容。</summary>
    private sealed class RawContent : IMessageContentService
    {
        public ContentOutcome Outcome { get; set; } = ContentOutcome.Completed;

        public byte[] Raw { get; set; } = [];

        public List<MessageId> Exported { get; } = [];

        public Task<IReadOnlyList<MessageContentResult>> RequestBodiesAsync(BodyRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ContentOutcome> DownloadPartAsync(MessageId message, string section, Stream destination, IProgress<ContentDownloadProgress>? progress = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async Task<RawExportResult> ExportRawAsync(MessageId message, Stream destination, IProgress<ContentDownloadProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            Exported.Add(message);
            if (Outcome == ContentOutcome.Completed)
            {
                await destination.WriteAsync(Raw, cancellationToken);
            }

            return new RawExportResult(Outcome, []);
        }
    }
}
