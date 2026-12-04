using System.Text;
using MailDesk.Core.Reading;
using static MailDesk.Infrastructure.Tests.Rendering.RenderingTesting;

namespace MailDesk.Infrastructure.Tests.Rendering;

/// <summary>
/// 大小與深度的上限：1,000,000 字元（截斷在元素的邊界，「顯示完整內容」時不截斷）、256 層（子樹以文字取代，一律套用）、
/// 50,000 個元素。時間相關的上限在 <see cref="PerformanceTests"/>。
/// </summary>
public sealed class LimitRuleTests
{
    private const int MaxCharacters = 1_000_000;

    [Fact]
    public async Task Html_within_the_character_limit_is_not_truncated()
    {
        string html = Padded(MaxCharacters, "<p>end</p>");

        RenderedMessage rendered = await RenderAsync(Html(html));

        Assert.False(rendered.Truncated);
        Assert.EndsWith("<p>end</p>", rendered.FrameContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Html_over_the_character_limit_is_truncated_unless_the_full_content_is_requested()
    {
        string html = Padded(MaxCharacters + 1_000, "<p>end</p>");

        RenderedMessage truncated = await RenderAsync(Html(html));
        RenderedMessage full = await RenderAsync(Html(html, untruncated: true));

        Assert.True(truncated.Truncated);
        Assert.DoesNotContain("end", truncated.FrameContent, StringComparison.Ordinal);
        Assert.False(full.Truncated);
        Assert.EndsWith("<p>end</p>", full.FrameContent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<a href=\"https://example.com/\" title=\"a long title that crosses the limit\">link</a>")]
    [InlineData("<img src=\"https://example.com/x.png\" alt=\"crossing\">")]
    [InlineData("&amp;&lt;&#x4E2D;&nbsp;")]
    public async Task Truncation_does_not_cut_inside_a_tag_or_a_character_reference(string tail)
    {
        // 讓上限落在結尾那段標記的中間
        string html = Padded(MaxCharacters - 10, string.Empty) + tail;

        RenderedMessage rendered = await RenderAsync(Html(html));

        Assert.True(rendered.Truncated);
        Assert.DoesNotContain("crosses", rendered.FrameContent, StringComparison.Ordinal);
        Assert.DoesNotContain("&amp;amp", rendered.FrameContent, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"&[a-zA-Z#0-9]*$", rendered.FrameContent.TrimEnd('<', '/', 'p', '>'));
        SafeOutput.Assert(rendered.FrameContent);
    }

    [Fact]
    public async Task Truncation_does_not_split_a_surrogate_pair()
    {
        string html = new string('a', MaxCharacters - 1) + "\U0001F600tail";

        RenderedMessage rendered = await RenderAsync(Html(html));

        Assert.True(rendered.Truncated);
        Assert.DoesNotContain('\uD83D', rendered.FrameContent);
    }

    [Fact]
    public async Task Plain_text_is_truncated_at_the_same_character_count()
    {
        string text = new string('x', MaxCharacters) + "TAIL";

        RenderedMessage truncated = await RenderAsync(Text(text));
        RenderedMessage full = await RenderAsync(Text(text, untruncated: true));

        Assert.True(truncated.Truncated);
        Assert.DoesNotContain("TAIL", truncated.FrameContent, StringComparison.Ordinal);
        Assert.False(full.Truncated);
        Assert.Contains("TAIL", full.FrameContent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(250, false)]
    [InlineData(253, false)]
    [InlineData(254, true)]
    [InlineData(600, true)]
    public async Task Nesting_deeper_than_256_levels_counting_the_root_is_replaced_by_its_text(int divs, bool replaced)
    {
        // html 與 body 佔兩層、內容中的 b 佔一層，所以 253 層的 div 時 b 剛好在第 256 層
        RenderedMessage rendered = await RenderAsync(Html(Nested(divs, "<b>deep</b> text")));

        Assert.Equal(replaced, rendered.Problems.Contains(new RenderProblem(RenderProblemKind.NestingTooDeep, "1")));
        Assert.Contains("deep", rendered.FrameContent, StringComparison.Ordinal);
        Assert.Equal(replaced ? 0 : 1, Count(rendered.FrameContent, "<b>"));
        Assert.Equal(Math.Min(divs, 254), Count(rendered.FrameContent, "<div>"));
    }

    [Fact]
    public async Task The_depth_limit_applies_to_the_full_content_too()
    {
        RenderedMessage rendered = await RenderAsync(Html(Nested(600, "deep"), untruncated: true));

        Assert.Contains(new RenderProblem(RenderProblemKind.NestingTooDeep, "1"), rendered.Problems);
    }

    [Fact]
    public async Task Hidden_content_in_a_replaced_subtree_does_not_become_text()
    {
        RenderedMessage rendered = await RenderAsync(Html(Nested(300, "<script>secret()</script><style>p{}</style>visible")));

        Assert.DoesNotContain("secret", rendered.FrameContent, StringComparison.Ordinal);
        Assert.Contains("visible", rendered.FrameContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Elements_beyond_fifty_thousand_are_truncated_unless_the_full_content_is_requested()
    {
        // html、head、body 加上 49,997 個段落剛好 50,000 個元素
        string within = string.Concat(Enumerable.Repeat("<p>x</p>", 49_997));
        string over = within + "<p>last</p>";

        RenderedMessage atLimit = await RenderAsync(Html(within));
        RenderedMessage truncated = await RenderAsync(Html(over));
        RenderedMessage full = await RenderAsync(Html(over, untruncated: true));

        Assert.False(atLimit.Truncated);
        Assert.Equal(49_997, Count(atLimit.FrameContent, "<p>"));
        Assert.True(truncated.Truncated);
        Assert.DoesNotContain("last", truncated.FrameContent, StringComparison.Ordinal);
        Assert.False(full.Truncated);
        Assert.Contains("last", full.FrameContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Various_deep_shapes_are_limited()
    {
        // 1000 層已是深度上限的四倍；再深的清單與引用區塊解析時間隨深度超線性成長（3000 層的清單在忙碌的機器上要一秒以上），
        // 測到的就變成解析的時間上限而不是深度上限，時間上限另有專門的測試
        foreach (string shape in new[] { "<table><tr><td>", "<blockquote>", "<b>", "<font>", "<ul><li>", "<span>" })
        {
            var html = new StringBuilder();
            for (int i = 0; i < 1000; i++)
            {
                html.Append(shape);
            }

            html.Append("bottom");
            RenderedMessage rendered = await RenderAsync(Html(html.ToString()));

            Assert.Contains("bottom", rendered.FrameContent, StringComparison.Ordinal);
            SafeOutput.Assert(rendered.FrameContent);
        }
    }

    private static string Padded(int length, string tail)
    {
        const string open = "<p>";
        const string close = "</p>";
        int filler = length - open.Length - close.Length - tail.Length;
        return open + new string('x', filler) + close + tail;
    }

    private static string Nested(int depth, string content)
    {
        var builder = new StringBuilder(depth * 11 + content.Length);
        for (int i = 0; i < depth; i++)
        {
            builder.Append("<div>");
        }

        builder.Append(content);
        for (int i = 0; i < depth; i++)
        {
            builder.Append("</div>");
        }

        return builder.ToString();
    }

    private static int Count(string text, string value)
    {
        int count = 0;
        for (int index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
