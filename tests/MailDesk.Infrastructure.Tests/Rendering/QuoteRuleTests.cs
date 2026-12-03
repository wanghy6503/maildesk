using MailDesk.Core.Reading;
using static MailDesk.Infrastructure.Tests.Rendering.RenderingTesting;

namespace MailDesk.Infrastructure.Tests.Rendering;

/// <summary>
/// 引文的規則：各種標記（元素、分隔行、標頭區塊、歸屬行）、只摺疊末端的引文、整封都是引文與轉寄的內容不摺疊、純文字的「&gt;」行。
/// 每個案例的引文部分以 <c>Q</c> 開頭的文字表示，斷言它在不在 <c>md-quote</c> 之中、回覆在不在之外。
/// </summary>
public sealed class QuoteRuleTests
{
    private const string Reply = "<p>Reply text.</p>";

    [Theory]
    [InlineData("<div class=\"gmail_quote\"><div class=\"gmail_attr\">On Mon, Jan 5, 2026 at 9:00 AM A &lt;a@example.com&gt; wrote:<br></div><blockquote class=\"gmail_quote\">Quoted</blockquote></div>")]
    [InlineData("<blockquote type=\"cite\">Quoted</blockquote>")]
    [InlineData("<blockquote type=\"CITE\">Quoted</blockquote>")]
    [InlineData("<div class=\"yahoo_quoted\">Quoted</div>")]
    [InlineData("<div class=\"moz-cite-prefix\">On 2026-01-05, A wrote:<br></div><blockquote>Quoted</blockquote>")]
    [InlineData("<div id=\"divRplyFwdMsg\"><b>From:</b> A<br><b>Sent:</b> Monday<br></div><div>Quoted</div>")]
    [InlineData("<hr><div id=\"divRplyFwdMsg\">header</div><div>Quoted</div>")]
    [InlineData("<div>-----Original Message-----<br>Quoted</div>")]
    [InlineData("<p>----- Original Message -----</p><p>Quoted</p>")]
    [InlineData("<p>-----原始郵件-----</p><p>Quoted</p>")]
    [InlineData("<p>-----原始邮件-----</p><p>Quoted</p>")]
    [InlineData("<p>-----Ursprüngliche Nachricht-----</p><p>Quoted</p>")]
    [InlineData("<p>From: A<br>Sent: Monday<br>To: B<br>Subject: Hi</p><p>Quoted</p>")]
    [InlineData("<p>寄件者: 甲<br>寄件日期: 星期一<br>收件者: 乙<br>主旨: 你好</p><p>Quoted</p>")]
    [InlineData("<p>寄件人：甲<br>收件人：乙<br>主題：你好</p><p>Quoted</p>")]
    [InlineData("<p>发件人: 甲<br>发送时间: 周一<br>收件人: 乙<br>主题: 你好</p><p>Quoted</p>")]
    [InlineData("<p>Von: A<br>Gesendet: Montag<br>An: B<br>Betreff: Hallo</p><p>Quoted</p>")]
    [InlineData("<p>De : A<br>Envoyé : lundi<br>À : B<br>Objet : Salut</p><p>Quoted</p>")]
    [InlineData("<p>差出人: A<br>送信日時: 月曜日<br>宛先: B<br>件名: こんにちは</p><p>Quoted</p>")]
    [InlineData("<table><tr><td>From:</td><td>A</td></tr><tr><td>Date:</td><td>Monday</td></tr><tr><td>To:</td><td>B</td></tr></table><p>Quoted</p>")]
    public async Task Each_marker_starts_a_trailing_quote_that_folds(string quote)
    {
        RenderedMessage rendered = await RenderAsync(Html(Reply + quote));

        AssertFolded(rendered, "Reply text.", "Quoted");
    }

    [Theory]
    [InlineData("On Mon, Jan 5, 2026 at 9:00 AM A <a@example.com> wrote:")]
    [InlineData("甲 於 2026年1月5日 週一 上午9:00 寫道：")]
    [InlineData("於 2026年1月5日，甲 寫道:")]
    [InlineData("在 2026年1月5日，甲 写道：")]
    [InlineData("甲 <a@example.com> 于2026年1月5日周一 09:00写道：")]
    [InlineData("Am Montag, 5. Januar 2026 schrieb A <a@example.com>:")]
    [InlineData("Le lundi 5 janvier 2026, A <a@example.com> a écrit :")]
    public async Task The_attribution_line_before_a_quote_folds_with_it(string attribution)
    {
        RenderedMessage rendered = await RenderAsync(Html($"{Reply}<div>{System.Net.WebUtility.HtmlEncode(attribution)}</div><blockquote type=\"cite\">Quoted</blockquote>"));

        AssertFolded(rendered, "Reply text.", "Quoted");
        int quoteStart = rendered.FrameContent.IndexOf("md-quote", StringComparison.Ordinal);
        Assert.True(rendered.FrameContent.IndexOf(System.Net.WebUtility.HtmlEncode(attribution)[..6], StringComparison.Ordinal) > quoteStart);
    }

    [Fact]
    public async Task A_line_that_only_looks_like_an_attribution_elsewhere_stays_visible()
    {
        RenderedMessage rendered = await RenderAsync(Html("<p>On Monday I wrote: the plan.</p><p>More reply.</p><blockquote type=\"cite\">Quoted</blockquote>"));

        AssertFolded(rendered, "More reply.", "Quoted");
        Assert.True(rendered.FrameContent.IndexOf("On Monday", StringComparison.Ordinal) < rendered.FrameContent.IndexOf("md-quote", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("<blockquote type=\"cite\">Quoted one</blockquote><p>Inline answer.</p>")]
    [InlineData("<div class=\"gmail_quote\"><div class=\"gmail_attr\">On Mon, A wrote:</div><blockquote class=\"gmail_quote\">Q1</blockquote><div>Answer one.</div><blockquote class=\"gmail_quote\">Q2</blockquote><div>Answer two.</div></div>")]
    [InlineData("<blockquote type=\"cite\">Quoted</blockquote><p>Signature at the end</p>")]
    public async Task A_quote_followed_by_other_content_does_not_fold(string html)
    {
        RenderedMessage rendered = await RenderAsync(Html(Reply + html));

        AssertNotFolded(rendered);
    }

    [Fact]
    public async Task Only_the_trailing_quote_folds_when_replies_are_interleaved()
    {
        RenderedMessage rendered = await RenderAsync(Html(
            "<div class=\"gmail_quote\"><div class=\"gmail_attr\">On Mon, A wrote:</div><blockquote class=\"gmail_quote\">First question</blockquote><div>First answer.</div><blockquote class=\"gmail_quote\">Rest of the message</blockquote></div>"));

        AssertFolded(rendered, "First answer.", "Rest of the message");
        Assert.True(rendered.FrameContent.IndexOf("First question", StringComparison.Ordinal) < rendered.FrameContent.IndexOf("md-quote", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("<blockquote type=\"cite\">Only a quote</blockquote>")]
    [InlineData("<div>On Mon, Jan 5, 2026, A wrote:</div><blockquote type=\"cite\">Only a quote</blockquote>")]
    [InlineData("<p>-----Original Message-----</p><p>From: A</p><p>Only a quote</p>")]
    [InlineData("<p>From: A<br>Date: Monday<br>Subject: Hi</p><p>Only a quote</p>")]
    public async Task A_message_that_is_entirely_a_quote_does_not_fold(string html)
    {
        RenderedMessage rendered = await RenderAsync(Html(html));

        AssertNotFolded(rendered);
    }

    [Theory]
    [InlineData("<div class=\"gmail_quote\"><div class=\"gmail_attr\">---------- Forwarded message ---------<br>From: A<br>Date: Mon<br>Subject: Hi<br>To: B</div><div>Forwarded body</div></div>")]
    [InlineData("<p>---------- 轉寄的郵件 ----------</p><p>Forwarded body</p>")]
    [InlineData("<blockquote type=\"cite\"><div>Begin forwarded message:</div><div>From: A</div><div>Subject: Hi</div><div>Date: Mon</div><div>Forwarded body</div></blockquote>")]
    [InlineData("<div>Begin forwarded message:</div><blockquote type=\"cite\"><div>From: A</div><div>Subject: Hi</div><div>Forwarded body</div></blockquote>")]
    [InlineData("<p>From: A<br>Sent: Monday<br>To: B<br>Subject: FW: Contract</p><p>Forwarded body</p>")]
    [InlineData("<p>寄件者: 甲<br>寄件日期: 星期一<br>主旨: 轉寄: 合約</p><p>Forwarded body</p>")]
    [InlineData("<p>From: A<br>Date: Monday<br>Subject: Fwd: Notes</p><p>Forwarded body</p>")]
    public async Task Forwarded_content_does_not_fold(string html)
    {
        RenderedMessage rendered = await RenderAsync(Html(Reply + html));

        AssertNotFolded(rendered);
    }

    [Theory]
    [InlineData("<p>From: A<br>Hello there</p><p>Body</p>")]
    [InlineData("<p>From: A<br>To: B</p><p>Body</p>")]
    [InlineData("<p>From: A</p><p>1</p><p>2</p><p>3</p><p>4</p><p>5</p><p>6</p><p>Date: x</p><p>To: y</p>")]
    [InlineData("<p>Dear John: thanks</p><p>Today: sunny</p><p>Anything: else</p>")]
    [InlineData("<p>The forwarded message is attached.</p>")]
    public async Task Text_that_only_resembles_a_marker_is_not_a_quote(string html)
    {
        RenderedMessage rendered = await RenderAsync(Html(Reply + html));

        AssertNotFolded(rendered);
    }

    [Fact]
    public async Task The_quote_split_keeps_the_ancestors_of_both_halves()
    {
        RenderedMessage rendered = await RenderAsync(Html("<div class=\"Section\" style=\"color: red\"><p>Reply</p><p>From: A<br>Sent: Mon<br>To: B</p><p>Quoted</p></div>"));

        Assert.Equal(
            "<div class=\"Section\" style=\"color: rgba(255, 0, 0, 1)\"><p>Reply</p></div><div class=\"md-quote\"><div class=\"Section\" style=\"color: rgba(255, 0, 0, 1)\"><p>From: A<br>Sent: Mon<br>To: B</p><p>Quoted</p></div></div>",
            rendered.FrameContent);
    }

    [Fact]
    public async Task Only_the_last_body_part_with_content_can_have_the_trailing_quote()
    {
        var request = new MessageRenderRequest(
            Message,
            [
                new BodyText("1", BodyTextFormat.Html, Reply + "<blockquote type=\"cite\">Quoted</blockquote>"),
                new BodyText("2", BodyTextFormat.PlainText, "Mailing list footer"),
                new BodyText("3", BodyTextFormat.PlainText, "   "),
            ],
            [],
            Context());

        RenderedMessage rendered = await RenderAsync(request);

        AssertNotFolded(rendered);
    }

    [Theory]
    [InlineData("Reply text.\n\nOn Mon, Jan 5, 2026 at 9:00 AM A <a@example.com> wrote:\n> Quoted\n> more\n", true)]
    [InlineData("Reply text.\n\nOn Mon, Jan 5, 2026 at 9:00 AM A <a@example.com>\nwrote:\n> Quoted\n", true)]
    [InlineData("Reply text.\n> Quoted\n>\n> more\n\n\n", true)]
    [InlineData("Reply text.\n  > Quoted with indentation\n", true)]
    [InlineData("甲 於 2026年1月5日 寫道：\n> Quoted only\n", false)]
    [InlineData("> Quoted first\nReply after the quote.\n", false)]
    [InlineData("Reply text.\n> Quoted\nInline answer.\n> Quoted again\n", true)]
    [InlineData("Reply text.\n> Quoted\nInline answer.\n", false)]
    [InlineData("No quote here.\n", false)]
    public async Task Plain_text_quotes_are_the_trailing_lines_starting_with_a_greater_than_sign(string text, bool folded)
    {
        RenderedMessage rendered = await RenderAsync(Text(text));

        Assert.Equal(folded, rendered.HasQuote);
        Assert.Equal(folded, rendered.FrameContent.Contains("md-quote", StringComparison.Ordinal));
        if (folded)
        {
            int quoteStart = rendered.FrameContent.IndexOf("md-quote", StringComparison.Ordinal);
            Assert.InRange(rendered.FrameContent.IndexOf("Reply text.", StringComparison.Ordinal), 0, quoteStart);
            Assert.True(rendered.FrameContent.LastIndexOf("&gt; Quoted", StringComparison.Ordinal) > quoteStart);
        }
    }

    [Fact]
    public async Task The_plain_text_attribution_is_inside_the_quote_and_blank_lines_before_it_stay()
    {
        RenderedMessage rendered = await RenderAsync(Text("Reply\n\nOn Mon, A wrote:\n> Q\n"));

        Assert.Equal(
            "<div class=\"md-plain\" style=\"white-space: pre-wrap; overflow-wrap: anywhere\">Reply\n\n<div class=\"md-quote\">On Mon, A wrote:\n&gt; Q\n</div></div>",
            rendered.FrameContent);
    }

    private static void AssertFolded(RenderedMessage rendered, string visible, string folded)
    {
        string content = rendered.FrameContent;
        int quoteStart = content.IndexOf("class=\"md-quote\"", StringComparison.Ordinal);
        Assert.True(rendered.HasQuote, content);
        Assert.True(rendered.QuoteFoldedByDefault);
        Assert.Equal(quoteStart, content.LastIndexOf("class=\"md-quote\"", StringComparison.Ordinal));
        Assert.InRange(content.IndexOf(visible, StringComparison.Ordinal), 0, quoteStart);
        Assert.True(content.IndexOf(folded, StringComparison.Ordinal) > quoteStart, content);
    }

    private static void AssertNotFolded(RenderedMessage rendered)
    {
        Assert.False(rendered.HasQuote, rendered.FrameContent);
        Assert.False(rendered.QuoteFoldedByDefault);
        Assert.DoesNotContain("md-quote", rendered.FrameContent, StringComparison.Ordinal);
    }
}
