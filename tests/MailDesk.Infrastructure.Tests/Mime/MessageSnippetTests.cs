using MailDesk.Infrastructure.Mime;

namespace MailDesk.Infrastructure.Tests.Mime;

/// <summary>摘要：HTML 轉文字、空白合併、400 個字元的上限，以及伺服器預覽文字的處理。</summary>
public sealed class MessageSnippetTests
{
    [Fact]
    public void Html_loses_markup_comments_scripts_styles_and_title_and_decodes_character_references()
    {
        const string html = """
            <!DOCTYPE html>
            <html><head><title>Newsletter title</title><style>p { color: red; }</style>
            <script type="text/javascript">var hidden = "<p>not text</p>";</script></head>
            <body><!-- comment --><p>第一段&nbsp;文字</p><div>a &lt; b &amp;&amp; c &#x263A; &#9731;</div>
            <p>行內<b>粗體</b><a href="https://example.com/?a=1&amp;b=2" title='x > y'>連結</a>結束</p><br/>a < b</body></html>
            """;

        string snippet = MessageSnippet.FromBody([new DecodedBodyPart("text/html", html)]);

        Assert.Equal("第一段 文字 a < b && c ☺ ☃ 行內粗體連結結束 a < b", snippet);
    }

    [Fact]
    public void Plain_text_whitespace_collapses_and_parts_join_with_a_space()
    {
        string snippet = MessageSnippet.FromBody(
        [
            new DecodedBodyPart("text/plain", "  第一行\r\n\r\n\t第二行  "),
            new DecodedBodyPart("TEXT/HTML; charset=utf-8", "<p>第三段</p>"),
            new DecodedBodyPart("text/plain", "   "),
            new DecodedBodyPart("text/plain", "最後"),
        ]);

        Assert.Equal("第一行 第二行 第三段 最後", snippet);
    }

    [Fact]
    public void Snippet_keeps_the_first_400_characters_without_splitting_a_surrogate_pair()
    {
        string text = new string('字', 399) + "😀" + new string('尾', 50);

        string snippet = MessageSnippet.FromBody([new DecodedBodyPart("text/plain", text)]);

        Assert.Equal(new string('字', 399), snippet);
        Assert.Equal(400, MessageSnippet.FromBody([new DecodedBodyPart("text/plain", new string('長', 1000))]).Length);
    }

    [Fact]
    public void Snippet_of_no_text_is_empty()
    {
        Assert.Equal(string.Empty, MessageSnippet.FromBody([]));
        Assert.Equal(string.Empty, MessageSnippet.FromBody([new DecodedBodyPart("text/html", "<html><body><img src=\"cid:x\"></body></html>")]));
    }

    [Fact]
    public void Preview_text_is_collapsed_and_absent_or_blank_preview_is_no_snippet()
    {
        Assert.Equal("預覽 文字", MessageSnippet.FromPreviewText(" 預覽\r\n 文字 "));
        Assert.Null(MessageSnippet.FromPreviewText(null));
        Assert.Null(MessageSnippet.FromPreviewText(" \r\n "));
    }

    [Fact]
    public void Unclosed_markup_keeps_the_text_before_it_and_does_not_throw()
    {
        Assert.Equal("before", MessageSnippet.FromBody([new DecodedBodyPart("text/html", "before<script>never closed")]));
        Assert.Equal("text", MessageSnippet.FromBody([new DecodedBodyPart("text/html", "text<p class=\"unterminated")]));
        Assert.Equal("< 3 <", HtmlText.ToPlainText("< 3 <").Trim());
    }
}
