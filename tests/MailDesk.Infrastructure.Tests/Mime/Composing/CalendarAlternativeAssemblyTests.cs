using System.Text;
using MailDesk.Core.Compose;
using MailDesk.Infrastructure.Mime.Composing;
using MimeKit;
using static MailDesk.Infrastructure.Tests.Mime.Composing.AssemblyTesting;

namespace MailDesk.Infrastructure.Tests.Mime.Composing;

/// <summary>
/// 會議邀請的回覆：帶 <c>method</c> 參數的 <c>text/calendar</c> 是 <c>multipart/alternative</c> 的最後一個版本而不是附件；
/// 一般的 <c>.ics</c> 附件照常是附件；結果仍是規範形式（組裝本身會驗證）。
/// </summary>
public sealed class CalendarAlternativeAssemblyTests : IDisposable
{
    private const string ReplyCalendar = "BEGIN:VCALENDAR\r\nMETHOD:REPLY\r\nPRODID:-//MailDesk//MailDesk//EN\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\nUID:meeting-1@example.org\r\nSUMMARY:產品週會\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";

    private readonly AssemblyFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task A_plain_text_reply_becomes_an_alternative_of_the_text_and_the_calendar()
    {
        MessageAssembly message = AssemblyTesting.Reply(DraftFormat.Plain) with { Attachments = [await CalendarAsync("text/calendar; charset=utf-8; method=reply")] };

        using MimeMessage parsed = Parse(_fixture.Assemble(message));

        Assert.Equal("multipart/alternative(text/plain,text/calendar)", Structure(parsed.Body));
        TextPart calendar = Assert.IsType<TextPart>(((Multipart)parsed.Body!)[1]);
        Assert.Equal("REPLY", calendar.ContentType.Parameters["method"]);
        Assert.Equal("utf-8", calendar.ContentType.Charset);
        Assert.Equal(ContentEncoding.QuotedPrintable, calendar.ContentTransferEncoding);
        Assert.Null(calendar.ContentDisposition);
        Assert.Equal(ReplyCalendar, calendar.Text);
    }

    [Fact]
    public async Task An_html_reply_with_an_attachment_keeps_the_calendar_inside_the_alternative()
    {
        MessageAssembly message = AssemblyTesting.Reply() with
        {
            Attachments =
            [
                new AssemblyAttachment("report.pdf", "application/pdf", AttachmentContent.FromBytes(Pdf)),
                await CalendarAsync("text/calendar; method=REPLY"),
            ],
        };

        using MimeMessage parsed = Parse(_fixture.Assemble(message));

        Assert.Equal("multipart/mixed(multipart/alternative(text/plain,text/html,text/calendar),application/pdf)", Structure(parsed.Body));
    }

    [Fact]
    public async Task A_calendar_file_without_a_method_is_an_ordinary_attachment()
    {
        MessageAssembly message = AssemblyTesting.Reply(DraftFormat.Plain) with { Attachments = [await CalendarAsync("text/calendar")] };

        using MimeMessage parsed = Parse(_fixture.Assemble(message));

        Assert.Equal("multipart/mixed(text/plain,text/calendar)", Structure(parsed.Body));
        MimePart attachment = Assert.IsAssignableFrom<MimePart>(((Multipart)parsed.Body!)[1]);
        Assert.True(attachment.IsAttachment);
        Assert.Equal("invite.ics", attachment.FileName);
    }

    private async Task<AssemblyAttachment> CalendarAsync(string contentType) =>
        new("invite.ics", contentType, await _fixture.StoreAsync(Encoding.UTF8.GetBytes(ReplyCalendar)));
}
