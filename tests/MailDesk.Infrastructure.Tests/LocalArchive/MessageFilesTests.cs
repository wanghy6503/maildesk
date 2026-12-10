using System.Text;
using MailDesk.Core.LocalArchive;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.LocalArchive;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Tests.Rendering;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.LocalArchive;

/// <summary>
/// 電腦上的郵件檔：讀入並解析成只在記憶體中的郵件（負數的識別碼、不存在的帳號、所有部分都在本機），
/// 不存在、太大、不是郵件時說明原因；內容管線的內嵌圖片取自檔案本身，遠端內容沒有放行時不取得。
/// </summary>
public sealed class MessageFilesTests : IDisposable
{
    private readonly ArchiveFixture _fixture = new();
    private readonly FakeRemoteImageFetcher _fetcher = new();
    private readonly MessageFiles _files;

    public MessageFilesTests() =>
        _files = new MessageFiles(new BodyTextDecoder(NullLogger<BodyTextDecoder>.Instance), _fetcher, new ManualTime(MailFixture.Start), NullLoggerFactory.Instance);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task A_file_becomes_one_message_in_memory_with_its_bodies_inline_parts_and_attachments()
    {
        string path = _fixture.File("rich.eml", Eml.Rich("rich@example.com"));

        MessageFileResult result = await _files.OpenAsync(path, Token);

        MessageFile file = Assert.IsType<MessageFile>(result.File);
        Assert.Null(result.Problem);
        Assert.Equal("rich.eml", file.Name);
        Assert.Equal(await File.ReadAllBytesAsync(path, Token), file.Raw.ToArray());
        Assert.True(file.Message.Value < 0 && file.Thread.Id.Value < 0);
        Assert.Equal(new AccountId(0), file.Thread.Account);
        Assert.Equal("Rich", file.Thread.Subject);

        ThreadMessage message = Assert.Single(file.Thread.Messages);
        Assert.Equal(new EmailAddress("Alice", "alice@example.com"), message.From);
        Assert.Equal("<rich@example.com>", message.MessageIdHeader);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero), message.Date);
        Assert.Equal(BodyAvailability.Available, message.Body);
        Assert.False(message.IsUnread);
        AttachmentInfo attachment = Assert.Single(message.Attachments);
        Assert.Equal(("report.pdf", "application/pdf", "2", true), (attachment.FileName, attachment.ContentType, attachment.Section, attachment.IsDownloaded));

        // 與同步相同的角色：alternative 中選用的 HTML 是內文
        Assert.Equal([("1.2.1", BodyTextFormat.Html)], file.Bodies.Select(body => (body.Section, body.Format)));
        InlinePartInfo inline = Assert.Single(file.InlineParts);
        Assert.Equal(("1.2.2", "image/png", true), (inline.Section, inline.ContentType, inline.IsDownloaded));
        Assert.Equal(Eml.Png, file.Parts["1.2.2"].ToArray());
        Assert.Equal(Eml.Pdf, file.Parts["2"].ToArray());
    }

    [Fact]
    public async Task A_text_attachment_keeps_its_declared_charset_so_the_preview_can_decode_it()
    {
        byte[] big5 = [0xA4, 0xA4, 0xA4, 0xE5];
        string path = _fixture.File("big5.eml", Eml.Lines(
        [
            "From: Alice <alice@example.com>",
            "To: Bob <bob@example.org>",
            "Subject: Big5",
            "Date: Tue, 01 Dec 2026 08:00:00 +0000",
            "Message-ID: <big5@example.com>",
            "MIME-Version: 1.0",
            "Content-Type: multipart/mixed; boundary=\"outer\"",
            string.Empty,
            "--outer",
            "Content-Type: text/plain; charset=utf-8",
            string.Empty,
            "Body",
            "--outer",
            "Content-Type: text/plain; charset=Big5; name=\"notes.txt\"",
            "Content-Disposition: attachment; filename=\"notes.txt\"",
            "Content-Transfer-Encoding: base64",
            string.Empty,
            Convert.ToBase64String(big5),
            "--outer--",
            string.Empty,
        ]));

        MessageFile file = (await _files.OpenAsync(path, Token)).File!;

        AttachmentInfo attachment = Assert.Single(Assert.Single(file.Thread.Messages).Attachments);
        Assert.Equal("big5", attachment.Charset);
        Assert.Equal(
            "中文",
            new BodyTextDecoder(NullLogger<BodyTextDecoder>.Instance).Decode(file.Parts[attachment.Section].Span, attachment.Charset, file.Message, attachment.Section).Text);
    }

    [Fact]
    public async Task Missing_too_large_and_non_mail_files_are_explained()
    {
        string tooLarge = Path.Combine(_fixture.Root, "large.eml");
        await using (var stream = new FileStream(tooLarge, FileMode.CreateNew))
        {
            stream.SetLength(MessageFileParser.MaxSize + 1);
        }

        Assert.Equal(MessageFileProblem.NotFound, (await _files.OpenAsync(Path.Combine(_fixture.Root, "missing.eml"), Token)).Problem);
        Assert.Equal(MessageFileProblem.TooLarge, (await _files.OpenAsync(tooLarge, Token)).Problem);
        Assert.Equal(MessageFileProblem.NotMail, (await _files.OpenAsync(_fixture.File("image.eml", Eml.Png), Token)).Problem);
    }

    [Fact]
    public async Task Each_opened_file_gets_its_own_identifiers()
    {
        string path = _fixture.File("plain.eml", Eml.Plain("plain@example.com"));

        MessageFile first = (await _files.OpenAsync(path, Token)).File!;
        MessageFile second = (await _files.OpenAsync(path, Token)).File!;

        Assert.NotEqual(first.Message, second.Message);
        Assert.NotEqual(first.Thread.Id, second.Thread.Id);
    }

    [Fact]
    public async Task The_content_pipeline_writes_inline_images_from_the_file_and_fetches_nothing_unless_allowed()
    {
        string eml = Eml.Rich("rich@example.com").Replace(
            "<p>HTML version <img src=\"cid:logo@example.com\"></p>",
            "<p>HTML version <img src=\"cid:logo@example.com\"><img src=\"https://example.org/track.png\" width=\"40\" height=\"40\"></p>",
            StringComparison.Ordinal);
        MessageFile file = (await _files.OpenAsync(_fixture.File("rich.eml", eml), Token)).File!;
        MessageFileRendering rendering = _files.RenderingFor(file);

        RenderedMessage rendered = await rendering.Renderer.RenderAsync(
            new MessageRenderRequest(
                file.Message,
                file.Bodies,
                file.InlineParts,
                new MessageRenderContext(file.Thread.Account, "alice@example.com", HasJunkPlacement: false, RemoteContentAllowed: false, ShowOriginalColors: false, ReaderColorScheme.Light)),
            Token);

        Assert.Contains("data:image/png;base64," + Convert.ToBase64String(Eml.Png), rendered.FrameContent, StringComparison.Ordinal);
        Assert.DoesNotContain("https://example.org/track.png", rendered.FrameContent, StringComparison.Ordinal);
        Assert.Empty(rendered.PendingInlineSections);
        Assert.Empty(_fetcher.Requested);
        Assert.Contains("Plain version", Encoding.UTF8.GetString(file.Parts["1.1"].Span), StringComparison.Ordinal);
    }
}
