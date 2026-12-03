using System.Diagnostics;
using System.Globalization;
using System.Text;
using MailDesk.Core.Reading;
using static MailDesk.Infrastructure.Tests.Rendering.RenderingTesting;

namespace MailDesk.Infrastructure.Tests.Rendering;

/// <summary>量測時間的測試不與其他測試同時執行，避免互相搶用處理器而影響數值。</summary>
[CollectionDefinition(nameof(RenderingTimingGroup), DisableParallelization = true)]
public sealed class RenderingTimingGroup;

/// <summary>
/// 管線的時間：一封約 1 MB 的電子報在 200 毫秒內完成（暖機後的中位數）；五千層巢狀不耗盡堆疊、在 1 秒內完成；
/// 讓解析器做不成比例工作的結構在時間上限內結束；很寬的內容以線性時間處理。量到的數值寫在測試輸出中。
/// </summary>
[Collection(nameof(RenderingTimingGroup))]
public sealed class PerformanceTests
{
    [Fact]
    public async Task A_one_megabyte_newsletter_renders_within_two_hundred_milliseconds()
    {
        string html = Newsletter.Generate();
        for (int i = 0; i < 3; i++)
        {
            await new Renderer().RenderAsync(Html(html));
        }

        var times = new List<double>();
        RenderedMessage? rendered = null;
        for (int i = 0; i < 7; i++)
        {
            // 每次都是新的管線，不使用快取
            var renderer = new Renderer();
            long started = Stopwatch.GetTimestamp();
            rendered = await renderer.RenderAsync(Html(html));
            times.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }

        double median = times.Order().ElementAt(times.Count / 2);
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"newsletter {html.Length:N0} characters, {rendered!.RemoteResourceCount} remote resources: median {median:N0} ms ({string.Join(", ", times.Select(time => time.ToString("N0", CultureInfo.InvariantCulture)))})");
        Assert.True(html.Length >= 990_000);
        Assert.True(median < 200, $"median {median:N0} ms");
    }

    [Fact]
    public async Task Five_thousand_levels_of_nesting_do_not_overflow_the_stack_and_finish_within_a_second()
    {
        string html = Nested(5_000, "the deepest content");
        await RenderAsync(Html(Nested(300, "warm up")));

        Stopwatch stopwatch = Stopwatch.StartNew();
        RenderedMessage rendered = await RenderAsync(Html(html));
        stopwatch.Stop();

        TestContext.Current.TestOutputHelper?.WriteLine($"5,000 levels ({html.Length:N0} characters): {stopwatch.Elapsed.TotalMilliseconds:N0} ms");
        Assert.Contains("the deepest content", rendered.FrameContent, StringComparison.Ordinal);
        Assert.Contains(new RenderProblem(RenderProblemKind.NestingTooDeep, "1"), rendered.Problems);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(1), $"{stopwatch.Elapsed.TotalMilliseconds:N0} ms");
    }

    [Fact]
    public async Task The_large_deep_document_of_the_browser_tests_renders_its_first_part_quickly()
    {
        // 與網頁內容測試相同的超大巢狀郵件：五千層加上兩萬個段落，約 1.1 MB（超過字元上限，前段照常顯示）
        var html = new StringBuilder(Nested(5_000, "the deepest content"));
        string filler = new('字', 40);
        for (int i = 0; i < 20_000; i++)
        {
            html.Append("<p>").Append(i).Append(' ').Append(filler).Append("</p>");
        }

        await RenderAsync(Html(Nested(300, "warm up")));
        Stopwatch stopwatch = Stopwatch.StartNew();
        RenderedMessage rendered = await RenderAsync(Html(html.ToString()));
        stopwatch.Stop();

        TestContext.Current.TestOutputHelper?.WriteLine($"5,000 levels and 20,000 paragraphs ({html.Length:N0} characters): {stopwatch.Elapsed.TotalMilliseconds:N0} ms");
        Assert.True(rendered.Truncated);
        Assert.Contains("the deepest content", rendered.FrameContent, StringComparison.Ordinal);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"{stopwatch.Elapsed.TotalMilliseconds:N0} ms");
    }

    [Theory]
    [InlineData("<div>", 200_000)]
    [InlineData("<p><font color=\"#{0:x6}\">x</p>", 35_000)]
    public async Task Structures_that_make_the_parser_work_out_of_proportion_end_within_the_time_limit(string pattern, int repeat)
    {
        // 極深的區塊巢狀，以及屬性各不相同而沒有結束的格式元素（每段文字都要重建它們）；兩者都在字元上限之內
        var html = new StringBuilder();
        for (int i = 0; i < repeat; i++)
        {
            html.AppendFormat(CultureInfo.InvariantCulture, pattern, i);
        }

        Stopwatch stopwatch = Stopwatch.StartNew();
        RenderedMessage rendered = await RenderAsync(Html(html.ToString()));
        stopwatch.Stop();

        TestContext.Current.TestOutputHelper?.WriteLine($"{pattern} x {repeat:N0} ({html.Length:N0} characters): {stopwatch.Elapsed.TotalMilliseconds:N0} ms");
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(6), $"{stopwatch.Elapsed.TotalMilliseconds:N0} ms");
        Assert.Contains(new RenderProblem(RenderProblemKind.PartFailed, "1"), rendered.Problems);
    }

    [Theory]
    [InlineData("<span>", 166_000)]
    [InlineData("<script>x</script>", 50_000)]
    [InlineData("<img src=\"https://t.example.com/p.gif\" width=\"1\" height=\"1\">", 15_000)]
    [InlineData("https://a.example.com/x<br>", 35_000)]
    [InlineData("<input type=\"submit\" value=\"v\">", 30_000)]
    [InlineData("<p style=\"color: #{0:x6}\">distinct style</p>", 20_000)]
    public async Task Very_wide_content_is_processed_in_linear_time(string pattern, int repeat)
    {
        var builder = new StringBuilder("<div>");
        for (int i = 0; i < repeat; i++)
        {
            builder.AppendFormat(CultureInfo.InvariantCulture, pattern, i);
        }

        string html = builder.Append("</div>").ToString();
        await RenderAsync(Html("<p>warm up</p>"));

        Stopwatch stopwatch = Stopwatch.StartNew();
        RenderedMessage rendered = await RenderAsync(Html(html, untruncated: true));
        stopwatch.Stop();

        TestContext.Current.TestOutputHelper?.WriteLine($"{pattern} x {repeat:N0} ({html.Length:N0} characters): {stopwatch.Elapsed.TotalMilliseconds:N0} ms");
        Assert.DoesNotContain(rendered.Problems, problem => problem.Kind == RenderProblemKind.PartFailed);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(3), $"{stopwatch.Elapsed.TotalMilliseconds:N0} ms");
    }

    private static string Nested(int depth, string content)
    {
        var builder = new StringBuilder((depth * 11) + content.Length);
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
}
