using System.Text;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;

namespace MailDesk.Infrastructure.Tests.Storage.Search;

/// <summary>索引欄位的萃取：位址欄位與附件檔名的組成、字元集解碼、HTML 轉文字與內文長度上限。</summary>
public sealed class SearchDocumentTests
{
    static SearchDocumentTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    [Fact]
    public void Sender_is_from_and_recipients_are_to_cc_and_bcc_with_names_and_addresses()
    {
        var addresses = new MessageAddresses
        {
            From = [new EmailAddress("王小明", "ming@example.com")],
            To = [new EmailAddress(null, "a@example.com"), new EmailAddress("  Bob  ", "b@example.com")],
            Cc = [new EmailAddress("Carol", "c@example.com")],
            Bcc = [new EmailAddress(null, "d@example.com")],
            ReplyTo = [new EmailAddress(null, "reply@example.com")],
        };

        SearchDocument document = SearchDocument.Create("主旨", addresses, []);

        Assert.Equal(new SearchDocument("主旨", "王小明 ming@example.com", "a@example.com Bob b@example.com Carol c@example.com d@example.com", "", ""), document);
    }

    [Fact]
    public void Attachment_file_names_are_trimmed_joined_with_single_spaces_and_blank_names_are_skipped()
    {
        SearchDocument document = SearchDocument.Create("s", MessageAddresses.Empty, [], ["  報價單.pdf ", "", "   ", "Q3 report.xlsx"]);

        Assert.Equal("報價單.pdf Q3 report.xlsx", document.Attachments);
        Assert.Equal(string.Empty, SearchDocument.Create("s", MessageAddresses.Empty, []).Attachments);
    }

    [Fact]
    public void Body_parts_are_joined_in_order_and_whitespace_is_collapsed()
    {
        SearchDocument document = SearchDocument.Create("s", MessageAddresses.Empty,
        [
            Part("text/plain", "utf-8", "第一段\r\n\r\n  第二行\t結尾"),
            Part("text/html", "utf-8", "<div>HTML&nbsp;部分</div>"),
        ]);

        Assert.Equal("第一段 第二行 結尾 HTML 部分", document.Body);
    }

    [Theory]
    [InlineData("<p>段落一</p><p>段落二</p>", "段落一 段落二")]
    [InlineData("單<b>字</b>內<span>不</span>分<a href=\"x\">隔</a>", "單字內不分隔")]
    [InlineData("<td>PO</td><td>2026</td>", "PO 2026")]
    [InlineData("a<br>b<br/>c", "a b c")]
    [InlineData("<SCRIPT type=\"text/javascript\">if (a < b) { x = '</div>'; }</SCRIPT>可見", "可見")]
    [InlineData("<style>p > span { }</style>可見", "可見")]
    [InlineData("<!-- 註解 <p>不見</p> -->可見<!-- 未結束", "可見")]
    [InlineData("<!DOCTYPE html><?xml version=\"1.0\"?>可見", "可見")]
    [InlineData("<img alt=\"a > b\" src='x'>可見", "可見")]
    [InlineData("<a title=don't>可見</a>也可見", "可見也可見")]
    [InlineData("1 < 2 且 3 > 2", "1 < 2 且 3 > 2")]
    [InlineData("&lt;tag&gt; &amp;amp; &#x6703;&#35696; &quot;q&quot;", "<tag> &amp; 會議 \"q\"")]
    [InlineData("<p>未結束的標記", "未結束的標記")]
    [InlineData("文字<p", "文字")]
    public void Html_is_converted_to_visible_text(string html, string expected) =>
        Assert.Equal(expected, SearchDocument.BodyText(Part("text/html; charset=utf-8", "utf-8", html)));

    [Fact]
    public void Plain_text_keeps_angle_brackets()
    {
        Assert.Equal("<p>不是標記</p> &amp;", SearchDocument.BodyText(Part("text/plain", "utf-8", "<p>不是標記</p> &amp;")));
    }

    [Theory]
    [InlineData("big5")]
    [InlineData("gb18030")]
    [InlineData("utf-8")]
    [InlineData("\"UTF-8\"")]
    [InlineData("iso-8859-1")]
    public void Content_is_decoded_with_its_charset(string charset)
    {
        string text = charset == "iso-8859-1" ? "Café déjà vu" : "會議記錄 Invoice 2026";
        Encoding encoding = Encoding.GetEncoding(charset.Trim('"'));

        Assert.Equal(text, SearchDocument.BodyText(new SearchBodyPart("text/plain", charset, encoding.GetBytes(text))));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("x-unknown-charset")]
    [InlineData("utf-7")]
    public void Missing_or_unknown_charset_is_decoded_as_utf8(string? charset) =>
        Assert.Equal("會議記錄", SearchDocument.BodyText(new SearchBodyPart("text/plain", charset, Encoding.UTF8.GetBytes("會議記錄"))));

    [Theory]
    [InlineData("x-gbk")]
    [InlineData("GB2312")]
    [InlineData("\"gbk\"")]
    public void Charset_aliases_are_resolved_like_the_reading_view(string charset)
    {
        // 這些名稱以前不被認得而以 UTF-8 解碼成替代字元；現在與閱讀、摘要使用同一個別名表
        byte[] content = CodePagesEncodingProvider.Instance.GetEncoding("gb18030")!.GetBytes("会议纪要");

        Assert.Equal("会议纪要", SearchDocument.BodyText(new SearchBodyPart("text/plain", charset, content)));
    }

    [Fact]
    public void Invalid_utf8_under_an_unknown_charset_falls_back_to_windows_1252()
    {
        byte[] content = [.. Encoding.ASCII.GetBytes("Caf"), 0xE9, (byte)' ', 0x93, (byte)'q', 0x94];

        Assert.Equal("Café “q”", SearchDocument.BodyText(new SearchBodyPart("text/plain", "x-unknown-charset", content)));
    }

    [Fact]
    public void Utf8_content_declared_as_a_legacy_charset_is_read_as_utf8()
    {
        Assert.Equal("會議記錄", SearchDocument.BodyText(Part("text/plain", "big5", "會議記錄")));
    }

    [Fact]
    public void The_html_document_title_is_not_indexed()
    {
        // 標題不是讀者看得到的內文，與摘要的轉換相同而去掉
        Assert.Equal("可見", SearchDocument.BodyText(Part("text/html", "utf-8", "<html><head><title>內部標題</title></head><body>可見</body></html>")));
    }

    [Fact]
    public void Byte_order_mark_overrides_the_declared_charset()
    {
        byte[] content = [.. Encoding.Unicode.Preamble, .. Encoding.Unicode.GetBytes("會議")];

        Assert.Equal("會議", SearchDocument.BodyText(new SearchBodyPart("text/plain", "big5", content)));
    }

    [Fact]
    public void Body_is_limited_to_the_maximum_length_without_splitting_a_surrogate_pair()
    {
        string first = new string('甲', SearchDocument.MaxBodyLength - 1) + "𠀀尾";
        SearchDocument document = SearchDocument.Create("s", MessageAddresses.Empty, [Part("text/plain", "utf-8", first), Part("text/plain", "utf-8", "第二部分")]);

        Assert.Equal(SearchDocument.MaxBodyLength - 1, document.Body.Length);
        Assert.Equal(new string('甲', SearchDocument.MaxBodyLength - 1), document.Body);

        SearchDocument exact = SearchDocument.Create("s", MessageAddresses.Empty, [Part("text/plain", "utf-8", new string('乙', 20_000))]);
        Assert.Equal(SearchDocument.MaxBodyLength, exact.Body.Length);
    }

    private static SearchBodyPart Part(string contentType, string charset, string text) => new(contentType, charset, Encoding.UTF8.GetBytes(text));
}
