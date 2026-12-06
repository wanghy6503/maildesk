using System.Text;
using System.Text.RegularExpressions;
using MailDesk.DesignSystem.Markdown;

namespace MailDesk.DesignSystem.Tests.Markdown;

/// <summary>受限 Markdown 的解析：支援的結構、連結與圖片只留下文字、HTML 是文字、來源引用，以及刻意的簡化。</summary>
public sealed partial class RestrictedMarkdownTests
{
    [Fact]
    public void Paragraphs_keep_emphasis_code_and_every_line_break()
    {
        string described = Describe(RestrictedMarkdown.Parse("第一行 **粗體** 與 *斜體*\n第二行 `code` ***兩者***\n\n第二段 __粗__ _斜_"));

        Assert.Equal("p(第一行 {b:粗體} 與 {i:斜體}{br}第二行 {code:code} {b:{i:兩者}}) p(第二段 {b:粗} {i:斜})", described);
    }

    [Fact]
    public void Headings_lists_quotes_code_blocks_and_rules_are_recognised()
    {
        const string text = """
            ## 重點
            - 第一項
              - 巢狀的項目
            - 第二項

            3. 第三
            4. 第四

            > 引用的 **文字**

            ```
            <b>不解讀</b>
              縮排保留
            ```
            ---
            """;

        Assert.Equal(
            "h2(重點) ul[p(第一項);ul[p(巢狀的項目)]|p(第二項)] ol3[p(第三)|p(第四)] quote(p(引用的 {b:文字})) code(<b>不解讀</b>\n  縮排保留) hr",
            Describe(RestrictedMarkdown.Parse(text)));
    }

    [Fact]
    public void A_link_keeps_its_text_and_its_address_only_as_text()
    {
        IReadOnlyList<MarkdownBlock> blocks = RestrictedMarkdown.Parse("請看 [**說明**](https://example.com/a_(b) \"標題\") 與 <https://example.org/x>，以及 [空的]()");

        Assert.Equal(
            "p(請看 {link:{b:說明}|https://example.com/a_(b)} 與 {link:https://example.org/x|https://example.org/x}，以及 {link:空的|})",
            Describe(blocks));
    }

    [Fact]
    public void An_image_keeps_only_its_alternative_text_and_the_address_is_discarded()
    {
        IReadOnlyList<MarkdownBlock> blocks = RestrictedMarkdown.Parse("![](http://example.com/pixel.png) ![公司 *標誌*](http://example.com/logo.png) [![圖](http://example.com/i.png)](http://example.net/)");

        Assert.Equal("p({img:} {img:公司 標誌} {link:{img:圖}|http://example.net/})", Describe(blocks));
        Assert.DoesNotContain("example.com", Describe(blocks), StringComparison.Ordinal);
    }

    [Fact]
    public void Inline_html_and_unsupported_syntax_stay_text()
    {
        IReadOnlyList<MarkdownBlock> blocks = RestrictedMarkdown.Parse("<img src=\"http://example.com/x.png\"> <script>alert(1)</script> [參照][1] | 表格 |");

        Assert.Equal("p(<img src=\"http://example.com/x.png\"> <script>alert(1)</script> [參照][1] | 表格 |)", Describe(blocks));
    }

    [Fact]
    public void Citations_become_runs_for_each_code_in_a_group_but_not_inside_code_or_addresses()
    {
        Regex pattern = Citations();

        IReadOnlyList<MarkdownBlock> blocks = RestrictedMarkdown.Parse("對方要求延期 [m1, m3]，並 **確認** [m2]。`[m4]` [連結](https://example.com/[m5])", pattern);

        Assert.Equal(
            "p(對方要求延期 {cite:m1}{cite:m3}，並 {b:確認} {cite:m2}。{code:[m4]} {link:連結|https://example.com/[m5]})",
            Describe(blocks));
    }

    [Fact]
    public void Numbers_and_markers_inside_sentences_are_not_structure()
    {
        IReadOnlyList<MarkdownBlock> blocks = RestrictedMarkdown.Parse("合約在\n2023. 年簽訂\nsnake_case_name 與 2 * 3 * 4\n**沒有結束");

        Assert.Equal("p(合約在{br}2023. 年簽訂{br}snake_case_name 與 2 * 3 * 4{br}**沒有結束)", Describe(blocks));
    }

    [Fact]
    public void Escaped_markers_are_literal()
    {
        Assert.Equal("p(*不是斜體* [不是連結](x))", Describe(RestrictedMarkdown.Parse(@"\*不是斜體\* \[不是連結](x)")));
    }

    [Fact]
    public void Deep_nesting_is_bounded_and_does_not_fail()
    {
        string quotes = new string('>', 200) + " 很深";
        string emphasis = string.Concat(Enumerable.Repeat("*a ", 200)) + "b" + string.Concat(Enumerable.Repeat(" a*", 200));

        IReadOnlyList<MarkdownBlock> deep = RestrictedMarkdown.Parse(quotes);
        IReadOnlyList<MarkdownBlock> emphasized = RestrictedMarkdown.Parse(emphasis);

        Assert.Contains("很深", Describe(deep), StringComparison.Ordinal);
        Assert.Contains("b", Describe(emphasized), StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_text_has_no_blocks()
    {
        Assert.Empty(RestrictedMarkdown.Parse(null));
        Assert.Empty(RestrictedMarkdown.Parse("  \n \n"));
    }

    [Fact]
    public void Plain_text_drops_markers_and_keeps_alternative_text()
    {
        var paragraph = (MarkdownParagraph)RestrictedMarkdown.Parse("**粗** [連結](https://example.com) ![替代](https://example.com/i.png)")[0];

        Assert.Equal("粗 連結 替代", RestrictedMarkdown.PlainText(paragraph.Inlines));
    }

    [GeneratedRegex(@"\[\s*(?<token>m\d+)(?:\s*,\s*(?<token>m\d+))*\s*\]", RegexOptions.CultureInvariant)]
    private static partial Regex Citations();

    private static string Describe(IReadOnlyList<MarkdownBlock> blocks) => string.Join(" ", blocks.Select(Describe));

    private static string Describe(MarkdownBlock block) => block switch
    {
        MarkdownParagraph paragraph => "p(" + Describe(paragraph.Inlines) + ")",
        MarkdownHeading heading => $"h{heading.Level}(" + Describe(heading.Inlines) + ")",
        MarkdownList list => (list.IsOrdered ? "ol" + list.Start : "ul") + "[" + string.Join("|", list.Items.Select(item => string.Join(";", item.Blocks.Select(Describe)))) + "]",
        MarkdownCodeBlock code => "code(" + code.Code + ")",
        MarkdownQuote quote => "quote(" + Describe(quote.Blocks) + ")",
        MarkdownRule => "hr",
        _ => "?",
    };

    private static string Describe(IReadOnlyList<MarkdownInline> inlines)
    {
        var text = new StringBuilder();
        foreach (MarkdownInline inline in inlines)
        {
            text.Append(inline switch
            {
                MarkdownTextRun run => run.Text,
                MarkdownStrong strong => "{b:" + Describe(strong.Inlines) + "}",
                MarkdownEmphasis emphasis => "{i:" + Describe(emphasis.Inlines) + "}",
                MarkdownCode code => "{code:" + code.Text + "}",
                MarkdownLink link => "{link:" + Describe(link.Inlines) + "|" + link.Address + "}",
                MarkdownImage image => "{img:" + image.AltText + "}",
                MarkdownCitationRun citation => "{cite:" + citation.Token + "}",
                MarkdownLineBreak => "{br}",
                _ => "?",
            });
        }

        return text.ToString();
    }
}
