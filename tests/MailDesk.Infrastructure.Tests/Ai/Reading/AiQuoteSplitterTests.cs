using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Ai.Inputs;
using MailDesk.Infrastructure.Rendering;
using MailDesk.Infrastructure.Tests.Rendering;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Ai.Reading;

public sealed class AiQuoteSplitterTests
{
    [Fact]
    public void A_trailing_quote_with_an_attribution_line_is_split_off()
    {
        (string body, string? quote) = AiQuoteSplitter.Split(
            "Sounds good, see you then.\n\nOn Mon, Dec 14, 2026 at 9:00 AM Alice <alice@example.com> wrote:\n> Shall we meet on Friday?\n> Alice");

        Assert.Equal("Sounds good, see you then.", body);
        Assert.Equal("On Mon, Dec 14, 2026 at 9:00 AM Alice <alice@example.com> wrote:\n> Shall we meet on Friday?\n> Alice", quote);
    }

    [Fact]
    public void An_attribution_wrapped_onto_two_lines_belongs_to_the_quote()
    {
        (string body, string? quote) = AiQuoteSplitter.Split(
            "Thanks!\n\nOn Mon, Dec 14, 2026 at 9:00 AM Alice <alice@example.com>\nwrote:\n> Hello");

        Assert.Equal("Thanks!", body);
        Assert.StartsWith("On Mon, Dec 14", quote, StringComparison.Ordinal);
    }

    [Fact]
    public void An_html_quote_without_angle_brackets_is_found_by_its_attribution_line()
    {
        (string body, string? quote) = AiQuoteSplitter.Split(
            "I agree with the plan.\n\n於 2026年12月14日 週一 上午9:00，Alice <alice@example.com> 寫道：\n\n我們週五開會好嗎？");

        Assert.Equal("I agree with the plan.", body);
        Assert.EndsWith("我們週五開會好嗎？", quote, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        "<div dir=\"ltr\">Thanks, see you then.</div><br><div class=\"gmail_quote\"><div class=\"gmail_attr\">On Mon, Dec 14, 2026 at 9:00 AM Alice &lt;alice@example.com&gt; wrote:<br></div>"
        + "<blockquote class=\"gmail_quote\">Shall we meet on Friday?</blockquote></div>",
        "On Mon, Dec 14, 2026")]
    [InlineData(
        "<p>Approved.</p><div id=\"divRplyFwdMsg\"><hr><b>From:</b> Alice &lt;alice@example.com&gt;<br><b>Sent:</b> Monday, December 14, 2026 9:00 AM<br>"
        + "<b>To:</b> Bob<br><b>Subject:</b> Budget</div><p>Please approve the budget.</p>",
        "From: Alice")]
    public async Task Html_replies_converted_by_the_text_service_are_split_at_their_quote(string html, string quoteStart)
    {
        var renderer = new MessageRenderer(new FakePartContent(), new FakeRemoteImageFetcher(), NullLogger<MessageRenderer>.Instance);
        var context = new MessageRenderContext(new AccountId(1), "alice@example.com", false, false, false, ReaderColorScheme.Light);
        var request = new MessageRenderRequest(new MessageId(1), [new BodyText("1", BodyTextFormat.Html, html)], [], context) { PlainTextReading = true };

        MessageText text = await renderer.GetTextAsync(request, TestContext.Current.CancellationToken);
        (string body, string? quote) = AiQuoteSplitter.Split(text.Original);

        Assert.DoesNotContain("Friday", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Please approve", body, StringComparison.Ordinal);
        Assert.StartsWith(quoteStart, quote, StringComparison.Ordinal);
    }

    [Fact]
    public void An_outlook_header_block_and_the_rule_before_it_start_the_quote()
    {
        (string body, string? quote) = AiQuoteSplitter.Split(
            "Approved.\n\n________________________________\nFrom: Alice <alice@example.com>\nSent: Monday, December 14, 2026 9:00 AM\nTo: Bob\nSubject: Budget\n\nPlease approve the budget.");

        Assert.Equal("Approved.", body);
        Assert.StartsWith("________________________________\nFrom: Alice", quote, StringComparison.Ordinal);
    }

    [Fact]
    public void An_original_message_separator_starts_the_quote()
    {
        (string body, string? quote) = AiQuoteSplitter.Split("Done.\n-----Original Message-----\nFrom: Alice\nPlease do it.");

        Assert.Equal("Done.", body);
        Assert.StartsWith("-----Original Message-----", quote, StringComparison.Ordinal);
    }

    [Fact]
    public void Inline_replies_keep_the_interleaved_quotes_in_the_new_content()
    {
        const string text = "> Can you come on Friday?\nYes.\n> And bring the report?\nI will.";

        (string body, string? quote) = AiQuoteSplitter.Split(text);

        Assert.Equal(text, body);
        Assert.Null(quote);
    }

    [Fact]
    public void A_forwarded_message_is_content_not_a_quote()
    {
        const string text = "FYI, see below.\n\n---------- Forwarded message ---------\nFrom: Alice <alice@example.com>\nDate: Mon, Dec 14, 2026\nSubject: Budget\nTo: Bob\n\nThe budget is approved.";

        (string body, string? quote) = AiQuoteSplitter.Split(text);

        Assert.Equal(text, body);
        Assert.Null(quote);
    }

    [Fact]
    public void A_header_block_with_a_forwarded_subject_is_content()
    {
        const string text = "FYI.\n\nFrom: Alice <alice@example.com>\nSent: Monday, December 14, 2026\nTo: Bob\nSubject: Fwd: Budget\n\nThe budget is approved.";

        Assert.Null(AiQuoteSplitter.Split(text).Quote);
    }

    [Fact]
    public void A_message_that_is_only_a_quote_is_kept_whole()
    {
        const string text = "> Only quoted text\n> here";

        (string body, string? quote) = AiQuoteSplitter.Split(text);

        Assert.Equal(text, body);
        Assert.Null(quote);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("Just a message without any quote.\nSecond line.")]
    public void Text_without_a_quote_is_returned_as_the_new_content(string? text)
    {
        (string body, string? quote) = AiQuoteSplitter.Split(text);

        Assert.Equal((text ?? string.Empty).Trim(), body);
        Assert.Null(quote);
    }
}
