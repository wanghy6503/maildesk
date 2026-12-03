using MailDesk.Core.Reading;
using static MailDesk.Infrastructure.Tests.Rendering.RenderingTesting;

namespace MailDesk.Infrastructure.Tests.Rendering;

/// <summary>自動連結與「文字與網址不符」的連結的規則。</summary>
public sealed class LinkRuleTests
{
    [Theory]
    [InlineData("see https://example.com/a?b=1 now", "see <a href=\"https://example.com/a?b=1\">https://example.com/a?b=1</a> now")]
    [InlineData("see http://example.com.", "see <a href=\"http://example.com\">http://example.com</a>.")]
    [InlineData("HTTPS://EXAMPLE.COM/X", "<a href=\"HTTPS://EXAMPLE.COM/X\">HTTPS://EXAMPLE.COM/X</a>")]
    [InlineData("go to www.example.com/path, then", "go to <a href=\"https://www.example.com/path\">www.example.com/path</a>, then")]
    [InlineData("(https://example.com/wiki/A_(b))", "(<a href=\"https://example.com/wiki/A_(b)\">https://example.com/wiki/A_(b)</a>)")]
    [InlineData("(see https://example.com/x)", "(see <a href=\"https://example.com/x\">https://example.com/x</a>)")]
    [InlineData("\"https://example.com/q\"", "\"<a href=\"https://example.com/q\">https://example.com/q</a>\"")]
    [InlineData("請看 https://example.com/頁面，謝謝", "請看 <a href=\"https://example.com/頁面\">https://example.com/頁面</a>，謝謝")]
    [InlineData("mail me@example.com today", "mail <a href=\"mailto:me@example.com\">me@example.com</a> today")]
    [InlineData("first.last+tag@sub.example.org.", "<a href=\"mailto:first.last+tag@sub.example.org\">first.last+tag@sub.example.org</a>.")]
    [InlineData("ftp://example.com/a", "ftp://example.com/a")]
    [InlineData("javascript:alert(1)", "javascript:alert(1)")]
    [InlineData("tel:+886212345678", "tel:+886212345678")]
    [InlineData("https://localhost/x", "https://localhost/x")]
    [InlineData("www.", "www.")]
    [InlineData("user@localhost", "user@localhost")]
    [InlineData("a@b.c", "a@b.c")]
    public async Task Urls_www_addresses_and_email_addresses_in_plain_text_become_links(string text, string expected)
    {
        RenderedMessage rendered = await RenderAsync(Text(text));

        Assert.Equal(PlainWrapper(expected), rendered.FrameContent);
    }

    [Fact]
    public async Task Text_nodes_in_html_are_linked_but_existing_links_and_styles_are_not()
    {
        string content = await ContentOfHtmlAsync(
            "<p>Visit https://a.example.com/</p><a href=\"https://b.example.com/\">https://c.example.com/</a><style>p::after { content: \"https://d.example.com/\" }</style><p><b>www.e.example.com</b></p>");

        Assert.Equal(
            "<p>Visit <a href=\"https://a.example.com/\">https://a.example.com/</a></p><a href=\"https://b.example.com/\">https://c.example.com/</a><style>p::after { content: \"https://d.example.com/\" }</style><p><b><a href=\"https://www.e.example.com\">www.e.example.com</a></b></p>",
            content);
    }

    [Fact]
    public async Task Text_longer_than_five_thousand_characters_is_not_linked()
    {
        string filler = new('x', 5000);

        string longText = await ContentOfHtmlAsync($"<p>https://a.example.com/ {filler}</p>");
        string shortText = await ContentOfHtmlAsync($"<p>https://a.example.com/ {filler[..4900]}</p>");

        Assert.DoesNotContain("<a ", longText, StringComparison.Ordinal);
        Assert.Contains("<a href=\"https://a.example.com/\">", shortText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_plain_text_line_longer_than_five_thousand_characters_is_not_linked_but_other_lines_are()
    {
        RenderedMessage rendered = await RenderAsync(Text($"https://a.example.com/ {new string('x', 5000)}\nhttps://b.example.com/"));

        Assert.DoesNotContain("href=\"https://a.example.com/\"", rendered.FrameContent, StringComparison.Ordinal);
        Assert.Contains("href=\"https://b.example.com/\"", rendered.FrameContent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://evil.example.net/login", "https://www.bank.example.com/", 1)]
    [InlineData("https://evil.example.net/login", "www.bank.example.com", 1)]
    [InlineData("https://evil.example.net/login", "bank.example.com/account", 1)]
    [InlineData("https://bank.example.com/login", "www.bank.example.com", 0)]
    [InlineData("https://www.bank.example.com/login", "bank.example.com", 0)]
    [InlineData("https://secure.bank.example.com/login", "bank.example.com", 0)]
    [InlineData("https://bank.example.com/", "secure.bank.example.com", 1)]
    [InlineData("https://BANK.EXAMPLE.COM/", "bank.example.com", 0)]
    [InlineData("https://bank.example.com.evil.example.net/", "bank.example.com", 1)]
    [InlineData("https://xn--fsqu00a.example.com/", "例子.example.com", 0)]
    [InlineData("https://xn--fsqu00a.example.com/", "例子.example.net", 1)]
    [InlineData("https://evil.example.net/", "Click here", 0)]
    [InlineData("https://evil.example.net/", "Sign in to your account", 0)]
    [InlineData("https://evil.example.net/", "version 1.2", 0)]
    [InlineData("https://evil.example.net/", "", 0)]
    [InlineData("mailto:a@example.com", "www.bank.example.com", 0)]
    public async Task Links_whose_text_is_a_different_host_are_deceptive(string href, string text, int expected)
    {
        RenderedMessage rendered = await RenderAsync(Html($"<a href=\"{href}\">{text}</a>"));

        Assert.Equal(expected, rendered.DeceptiveLinkCount);
    }

    [Fact]
    public async Task Deceptive_links_are_counted_over_all_body_parts_and_autolinks_are_never_deceptive()
    {
        var request = new MessageRenderRequest(
            Message,
            [
                new BodyText("1", BodyTextFormat.Html, "<a href=\"https://evil.example.net/\">www.bank.example.com</a> https://plain.example.com/"),
                new BodyText("2", BodyTextFormat.Html, "<a href=\"https://evil.example.net/\">https://bank.example.com/</a>"),
                new BodyText("3", BodyTextFormat.PlainText, "www.bank.example.com"),
            ],
            [],
            Context());

        RenderedMessage rendered = await RenderAsync(request);

        Assert.Equal(2, rendered.DeceptiveLinkCount);
    }

    private static string PlainWrapper(string inner) => $"<div class=\"md-plain\" style=\"white-space: pre-wrap; overflow-wrap: anywhere\">{inner}</div>";
}
