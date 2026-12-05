using MailDesk.Core.Compose;
using MailDesk.Infrastructure.Mime.Composing;
using static MailDesk.Infrastructure.Tests.Mime.Composing.AssemblyTesting;

namespace MailDesk.Infrastructure.Tests.Mime.Composing;

/// <summary>
/// 固定輸入的組裝結果與簽入的黃金樣本逐位元組相同（Date 是輸入，分界以固定的亂數產生）。
/// 樣本有差異表示寄出的位元組改變了：確認改變是刻意的之後，以 MAILDESK_UPDATE_SNAPSHOTS=1 重新產生並一起審查。
/// </summary>
public sealed class MessageAssemblerGoldenTests : IDisposable
{
    private readonly AssemblyFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public void Plain_text_message_is_a_single_quoted_printable_text_part()
    {
        AssertGolden("plain-text", _fixture.Assemble(Reply(DraftFormat.Plain)));
    }

    [Fact]
    public void Html_message_is_an_alternative_of_plain_text_and_html()
    {
        AssertGolden("html", _fixture.Assemble(Reply()));
    }

    [Fact]
    public async Task Html_message_with_an_inline_image_nests_a_related_part_inside_the_alternative()
    {
        MessageAssembly message = Reply() with
        {
            Html = "<div dir=\"auto\"><div>圖表如下：</div><img src=\"cid:chart@example.com\" alt=\"圖表\"></div>",
            Text = "圖表如下：\n[圖片：圖表]",
            Attachments = [new AssemblyAttachment("chart.png", "image/png", await _fixture.StoreAsync(Png)) { ContentId = "chart@example.com" }],
        };

        AssertGolden("html-inline-image", _fixture.Assemble(message));
    }

    [Fact]
    public async Task Html_message_with_an_attachment_wraps_the_alternative_in_a_mixed_part()
    {
        MessageAssembly message = Reply() with
        {
            Attachments = [new AssemblyAttachment("第三季營運報告.pdf", "application/pdf", await _fixture.StoreAsync(Pdf))],
        };

        AssertGolden("html-attachment", _fixture.Assemble(message));
    }

    [Fact]
    public async Task Message_with_everything_has_mixed_alternative_and_related_parts_and_drops_unreferenced_inline_images()
    {
        MessageAssembly message = Reply() with
        {
            Html = "<div dir=\"auto\"><div>圖表：</div><img src=\"cid:chart@example.com\"><img src=\"CID:Logo@Example.com\"></div>",
            Text = "圖表：\n[圖片：chart]\n[圖片：logo]",
            Attachments =
            [
                new AssemblyAttachment("第三季營運報告.pdf", "application/pdf", await _fixture.StoreAsync(Pdf)),
                new AssemblyAttachment("chart.png", "image/png", await _fixture.StoreAsync(Png)) { ContentId = "<chart@example.com>" },
                new AssemblyAttachment("unused.png", "image/png", await _fixture.StoreAsync(Png)) { ContentId = "unused@example.com" },
                new AssemblyAttachment("logo.png", "image/png", await _fixture.StoreAsync(Png)) { ContentId = "logo@example.com" },
                new AssemblyAttachment("notes.txt", "text/plain; charset=big5", await _fixture.StoreAsync([0xA4, 0xA4, 0xA4, 0xE5, 0x0D, 0x0A])),
            ],
        };

        AssertGolden("everything", _fixture.Assemble(message));
    }

    [Fact]
    public async Task Forward_as_attachment_carries_the_original_bytes_as_a_base64_message_part()
    {
        MessageAssembly message = Reply() with
        {
            Subject = "Fwd: 行事曆",
            InReplyTo = null,
            References = ["original@example.net"],
            Html = "<div dir=\"auto\"><div>請參考附件。</div></div>",
            Text = "請參考附件。",
            Attachments = [new AssemblyAttachment("行事曆.eml", "message/rfc822", await _fixture.StoreAsync(OriginalMessage()))],
        };

        AssertGolden("forward-as-attachment", _fixture.Assemble(message));
    }

    [Fact]
    public void Draft_copy_keeps_the_bcc_header_and_adds_the_draft_revision()
    {
        MessageAssembly message = Reply() with { Purpose = MessageAssemblyPurpose.DraftCopy, DraftRevision = 7 };

        AssertGolden("draft-copy", _fixture.Assemble(message));
    }
}
