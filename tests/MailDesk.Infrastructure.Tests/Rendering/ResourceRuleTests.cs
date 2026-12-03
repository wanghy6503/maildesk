using System.Globalization;
using System.Text;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Reading;
using MailDesk.Infrastructure.Rendering;
using static MailDesk.Infrastructure.Tests.Rendering.RenderingTesting;

namespace MailDesk.Infrastructure.Tests.Rendering;

/// <summary>
/// 資源的規則：<c>cid:</c> 的對應、依內容開頭判斷的圖片格式、單張與每封的上限（依出現順序）、等待下載的部分、
/// 郵件自己的 <c>data:</c> 網址、遠端資源的阻擋與放行後的代取、追蹤像素。
/// </summary>
public sealed class ResourceRuleTests
{
    private const string Remote = "https://img.example.com/";

    [Theory]
    [InlineData("<a@example.com>", "cid:a@example.com")]
    [InlineData("a@example.com", "cid:a@example.com")]
    [InlineData("<a@example.com>", "CID:A@EXAMPLE.COM")]
    [InlineData("<a@example.com>", "cid:%3Ca%40example.com%3E")]
    [InlineData("<a@example.com>", "cid:<a@example.com>")]
    [InlineData("<a@example.com>", " cid:a@example.com ")]
    [InlineData(" <A@Example.COM> ", "cid:a@example.com")]
    public async Task Cid_references_match_content_ids_without_brackets_percent_encoding_or_case(string contentId, string reference)
    {
        var renderer = new Renderer();
        renderer.Parts.Add("2", Png);

        RenderedMessage rendered = await renderer.RenderAsync(Html($"<img src=\"{reference}\">", inline: [Inline("2", contentId)]));

        Assert.Equal($"<img src=\"{DataUrl("image/png", Png)}\">", rendered.FrameContent);
        Assert.Empty(rendered.InlineSectionsForAttachments);
        Assert.Empty(rendered.Problems);
    }

    [Theory]
    [InlineData("png", "image/png")]
    [InlineData("gif", "image/gif")]
    [InlineData("jpeg", "image/jpeg")]
    [InlineData("webp", "image/webp")]
    public async Task Supported_formats_are_written_by_their_content_whatever_type_is_declared(string format, string mediaType)
    {
        byte[] bytes = format switch
        {
            "png" => Png,
            "gif" => Gif,
            "jpeg" => Jpeg,
            _ => Webp,
        };
        var renderer = new Renderer();
        renderer.Parts.Add("2", bytes);

        RenderedMessage rendered = await renderer.RenderAsync(Html("<img src=\"cid:x\">", inline: [Inline("2", "<x>", "application/octet-stream")]));

        Assert.Equal($"<img src=\"{DataUrl(mediaType, bytes)}\">", rendered.FrameContent);
    }

    [Theory]
    [InlineData("svg")]
    [InlineData("bmp")]
    [InlineData("text")]
    public async Task Other_formats_become_placeholders_and_are_listed_as_attachments(string format)
    {
        byte[] bytes = format switch
        {
            "svg" => Svg,
            "bmp" => Bmp,
            _ => "not an image"u8.ToArray(),
        };
        var renderer = new Renderer();
        renderer.Parts.Add("2", bytes);

        RenderedMessage rendered = await renderer.RenderAsync(Html("<img src=\"cid:x\" width=\"40\" height=\"30\">", inline: [Inline("2", "<x>", "image/png")]));

        Assert.Equal($"<img src=\"{SafeOutput.Placeholder}\" width=\"40\" height=\"30\">", rendered.FrameContent);
        Assert.Equal(["2"], rendered.InlineSectionsForAttachments);
        Assert.Equal([new RenderProblem(RenderProblemKind.InlineImageUnsupported, "2")], rendered.Problems);
    }

    [Fact]
    public async Task An_inline_image_over_five_megabytes_is_not_read_and_is_listed_as_an_attachment()
    {
        var renderer = new Renderer();
        renderer.Parts.Add("2", Large(Png, ImageFormats.MaxImageBytes + 1));

        RenderedMessage rendered = await renderer.RenderAsync(Html("<img src=\"cid:x\">", inline: [Inline("2", "<x>")]));

        Assert.Equal($"<img src=\"{SafeOutput.Placeholder}\">", rendered.FrameContent);
        Assert.Equal(["2"], rendered.InlineSectionsForAttachments);
        Assert.Equal([new RenderProblem(RenderProblemKind.ImageLimitReached, "2")], rendered.Problems);
    }

    [Fact]
    public async Task An_inline_image_of_exactly_five_megabytes_is_written()
    {
        var renderer = new Renderer();
        renderer.Parts.Add("2", Large(Png, ImageFormats.MaxImageBytes));

        RenderedMessage rendered = await renderer.RenderAsync(Html("<img src=\"cid:x\">", inline: [Inline("2", "<x>")]));

        Assert.StartsWith("<img src=\"data:image/png;base64,", rendered.FrameContent, StringComparison.Ordinal);
        Assert.Empty(rendered.Problems);
    }

    [Fact]
    public async Task The_message_total_is_counted_in_document_order_over_inline_and_remote_images()
    {
        // 七張各 4 MB，內嵌與遠端交錯：前六張合計 24 MB 寫入；第七張（內嵌）會超過 25 MB，改為佔位並列在附件
        const long size = 4L * 1024 * 1024;
        var renderer = new Renderer();
        var inline = new List<InlinePartInfo>();
        var html = new StringBuilder();
        for (int i = 0; i < 7; i++)
        {
            if (i % 2 == 0)
            {
                renderer.Parts.Add($"{i + 2}", Large(Png, size));
                inline.Add(Inline($"{i + 2}", $"<p{i}>"));
                html.Append(CultureInfo.InvariantCulture, $"<img src=\"cid:p{i}\">");
            }
            else
            {
                renderer.Fetcher.Image($"{Remote}{i}.png", Large(Png, size));
                html.Append(CultureInfo.InvariantCulture, $"<img src=\"{Remote}{i}.png\">");
            }
        }

        RenderedMessage rendered = await renderer.RenderAsync(Html(html.ToString(), Context(remoteAllowed: true), inline));

        string[] sources = [.. SourcesOf(rendered.FrameContent)];
        Assert.Equal(7, sources.Length);
        Assert.All(sources[..6], source => Assert.StartsWith("data:image/png;base64,", source, StringComparison.Ordinal));
        Assert.Equal(SafeOutput.Placeholder, sources[6]);
        Assert.Equal(["8"], rendered.InlineSectionsForAttachments);
        Assert.Contains(new RenderProblem(RenderProblemKind.ImageLimitReached, "8"), rendered.Problems);
    }

    [Fact]
    public async Task A_remote_image_beyond_the_total_is_kept_as_a_placeholder_with_a_problem()
    {
        const long size = 5L * 1024 * 1024;
        var renderer = new Renderer();
        var html = new StringBuilder();
        for (int i = 0; i < 6; i++)
        {
            renderer.Fetcher.Image($"{Remote}{i}.png", Large(Png, size));
            html.Append(CultureInfo.InvariantCulture, $"<img src=\"{Remote}{i}.png\">");
        }

        RenderedMessage rendered = await renderer.RenderAsync(Html(html.ToString(), Context(remoteAllowed: true)));

        string[] sources = [.. SourcesOf(rendered.FrameContent)];
        Assert.All(sources[..5], source => Assert.StartsWith("data:image/png;base64,", source, StringComparison.Ordinal));
        Assert.Equal(SafeOutput.Placeholder, sources[5]);
        Assert.Contains(new RenderProblem(RenderProblemKind.ImageLimitReached, "1"), rendered.Problems);
        Assert.True(rendered.RemoteContentShown);
    }

    [Fact]
    public async Task Referenced_parts_that_are_not_downloaded_are_pending_and_keep_their_size()
    {
        RenderedMessage rendered = await RenderAsync(Html(
            "<img src=\"cid:x\" width=\"320\" height=\"240\">",
            inline: [new InlinePartInfo("2", "<x>", "image/png", 1000, IsDownloaded: false)]));

        Assert.Equal($"<img src=\"{SafeOutput.Placeholder}\" width=\"320\" height=\"240\">", rendered.FrameContent);
        Assert.Equal(["2"], rendered.PendingInlineSections);
        Assert.Empty(rendered.InlineSectionsForAttachments);
        Assert.Empty(rendered.Problems);
    }

    [Fact]
    public async Task A_part_marked_downloaded_whose_content_is_missing_is_pending_and_not_cached()
    {
        var renderer = new Renderer();
        MessageRenderRequest request = Html("<img src=\"cid:x\">", inline: [Inline("2", "<x>")]);

        RenderedMessage first = await renderer.RenderAsync(request);
        renderer.Parts.Add("2", Png);
        RenderedMessage second = await renderer.RenderAsync(request);

        Assert.Equal(["2"], first.PendingInlineSections);
        Assert.Empty(second.PendingInlineSections);
        Assert.Contains("data:image/png", second.FrameContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_cid_without_a_matching_part_removes_the_image_and_records_a_problem()
    {
        RenderedMessage rendered = await RenderAsync(Html("<p>a<img src=\"cid:none@example.com\" alt=\"gone\">b</p>"));

        Assert.Equal("<p>ab</p>", rendered.FrameContent);
        Assert.Equal([new RenderProblem(RenderProblemKind.InlineImageMissing, "1")], rendered.Problems);
    }

    [Fact]
    public async Task Inline_parts_that_are_not_referenced_are_listed_as_attachments_in_their_order()
    {
        var renderer = new Renderer();
        renderer.Parts.Add("3", Png);
        RenderedMessage rendered = await renderer.RenderAsync(Html(
            "<img src=\"cid:used\">",
            inline: [Inline("2", "<unused>"), Inline("3", "<used>"), new InlinePartInfo("4", null, "image/jpeg", 10, true)]));

        Assert.Equal(["2", "4"], rendered.InlineSectionsForAttachments);
    }

    [Fact]
    public async Task An_inline_part_used_twice_is_read_once()
    {
        var renderer = new Renderer();
        renderer.Parts.Add("2", Png);

        RenderedMessage rendered = await renderer.RenderAsync(Html("<img src=\"cid:x\"><img src=\"cid:x\"><table background=\"cid:x\"><tr><td>t</td></tr></table>", inline: [Inline("2", "<x>")]));

        Assert.Single(renderer.Parts.Opened);
        Assert.Equal(3, CountOf(rendered.FrameContent, DataUrl("image/png", Png)));
    }

    [Theory]
    [InlineData("<img src=\"data:image/png;base64,iVBORw0KGgo=\">", $"<img src=\"{SafeOutput.Placeholder}\">")]
    [InlineData("<img src=\"DATA:image/gif;base64,R0lGOD==\" width=\"5\">", $"<img src=\"{SafeOutput.Placeholder}\" width=\"5\">")]
    [InlineData("<table background=\"data:image/png;base64,AAAA\"><tr><td>t</td></tr></table>", "<table><tbody><tr><td>t</td></tr></tbody></table>")]
    [InlineData("<div style=\"background: url(data:image/png;base64,AAAA) #fff\">d</div>", "<div style=\"background: rgba(255, 255, 255, 1)\">d</div>")]
    [InlineData("<style>p { background-image: url('data:image/svg+xml;base64,PHN2Zy8+') }</style>", "<style>p { }</style>")]
    public async Task Data_urls_written_by_the_mail_are_removed_with_a_problem(string html, string expected)
    {
        RenderedMessage rendered = await RenderAsync(Html(html));

        Assert.Equal(expected, rendered.FrameContent);
        Assert.Equal([new RenderProblem(RenderProblemKind.MailDataUrlRemoved, "1")], rendered.Problems);
    }

    [Fact]
    public async Task Remote_resources_are_blocked_by_default_counted_and_never_fetched()
    {
        var renderer = new Renderer();

        RenderedMessage rendered = await renderer.RenderAsync(Html(
            $"<img src=\"{Remote}a.png\" width=\"600\" height=\"200\"><table background=\"{Remote}t.png\"><tr><td style=\"background: url({Remote}td.png) #eee\">x</td></tr></table>"));

        Assert.Equal(
            $"<img src=\"{SafeOutput.Placeholder}\" width=\"600\" height=\"200\"><table><tbody><tr><td style=\"background: rgba(238, 238, 238, 1)\">x</td></tr></tbody></table>",
            rendered.FrameContent);
        Assert.Equal(3, rendered.RemoteResourceCount);
        Assert.False(rendered.RemoteContentShown);
        Assert.Empty(renderer.Fetcher.Requested);
    }

    [Fact]
    public async Task Allowed_remote_images_are_fetched_by_the_host_and_written_as_data_urls()
    {
        var renderer = new Renderer();
        renderer.Fetcher.Image($"{Remote}a.png", Png).Image($"{Remote}bg.gif", Gif, "image/gif");

        RenderedMessage rendered = await renderer.RenderAsync(Html(
            $"<img src=\"{Remote}a.png\"><div style=\"background-image: url('{Remote}bg.gif')\">d</div>",
            Context(remoteAllowed: true)));

        Assert.Equal(
            $"<img src=\"{DataUrl("image/png", Png)}\"><div style=\"background-image: url(&quot;{DataUrl("image/gif", Gif)}&quot;)\">d</div>",
            rendered.FrameContent);
        Assert.True(rendered.RemoteContentShown);
        Assert.Equal(2, rendered.RemoteResourceCount);
    }

    [Fact]
    public async Task Mail_with_a_copy_in_junk_never_fetches_even_when_allowed()
    {
        var renderer = new Renderer();
        renderer.Fetcher.Image($"{Remote}a.png", Png);

        RenderedMessage rendered = await renderer.RenderAsync(Html($"<img src=\"{Remote}a.png\">", Context(remoteAllowed: true, junk: true)));

        Assert.Equal($"<img src=\"{SafeOutput.Placeholder}\">", rendered.FrameContent);
        Assert.False(rendered.RemoteContentShown);
        Assert.Equal(1, rendered.RemoteResourceCount);
        Assert.Empty(renderer.Fetcher.Requested);
    }

    [Theory]
    [InlineData(RemoteImageOutcome.Failed)]
    [InlineData(RemoteImageOutcome.TimedOut)]
    [InlineData(RemoteImageOutcome.Refused)]
    public async Task A_remote_image_that_is_not_fetched_stays_a_placeholder_and_the_result_is_not_cached(RemoteImageOutcome outcome)
    {
        var renderer = new Renderer();
        renderer.Fetcher.Outcome($"{Remote}a.png", outcome);
        MessageRenderRequest request = Html($"<img src=\"{Remote}a.png\">", Context(remoteAllowed: true));

        RenderedMessage first = await renderer.RenderAsync(request);
        renderer.Fetcher.Image($"{Remote}a.png", Png);
        RenderedMessage second = await renderer.RenderAsync(request);

        Assert.Equal($"<img src=\"{SafeOutput.Placeholder}\">", first.FrameContent);
        Assert.Equal($"<img src=\"{DataUrl("image/png", Png)}\">", second.FrameContent);
        Assert.Equal(2, renderer.Fetcher.Requested.Count);
    }

    [Fact]
    public async Task Bytes_the_fetcher_returns_are_checked_again_before_they_are_written()
    {
        var renderer = new Renderer();
        renderer.Fetcher.Image($"{Remote}a.png", Svg, "image/png");

        RenderedMessage rendered = await renderer.RenderAsync(Html($"<img src=\"{Remote}a.png\">", Context(remoteAllowed: true)));

        Assert.Equal($"<img src=\"{SafeOutput.Placeholder}\">", rendered.FrameContent);
    }

    [Fact]
    public async Task Remote_images_are_fetched_at_most_six_at_a_time_and_each_url_once()
    {
        var renderer = new Renderer();
        renderer.Fetcher.Delay = TimeSpan.FromMilliseconds(30);
        var html = new StringBuilder();
        for (int i = 0; i < 20; i++)
        {
            renderer.Fetcher.Image($"{Remote}{i}.png", Png);
            html.Append(CultureInfo.InvariantCulture, $"<img src=\"{Remote}{i}.png\"><img src=\"{Remote}{i}.png\">");
        }

        RenderedMessage rendered = await renderer.RenderAsync(Html(html.ToString(), Context(remoteAllowed: true)));

        Assert.Equal(20, renderer.Fetcher.Requested.Count);
        Assert.InRange(renderer.Fetcher.MaxConcurrent, 2, 6);
        Assert.Equal(40, CountOf(rendered.FrameContent, DataUrl("image/png", Png)));
        Assert.Equal(40, rendered.RemoteResourceCount);
    }

    [Theory]
    [InlineData("width=\"1\" height=\"1\"", true)]
    [InlineData("width=\"2\" height=\"2\"", true)]
    [InlineData("width=\"0\" height=\"0\"", true)]
    [InlineData("width=\"1px\" height=\"1px\"", true)]
    [InlineData("style=\"width: 1px; height: 1px\"", true)]
    [InlineData("width=\"600\" height=\"400\" style=\"width: 1px; height: 1px\"", true)]
    [InlineData("width=\"1\" height=\"1\" style=\"width: 300px; height: 200px\"", false)]
    [InlineData("style=\"display: none\"", true)]
    [InlineData("style=\"visibility: hidden\" width=\"100\" height=\"100\"", true)]
    [InlineData("width=\"3\" height=\"1\"", false)]
    [InlineData("width=\"1\"", false)]
    [InlineData("height=\"1\"", false)]
    [InlineData("width=\"1%\" height=\"1%\"", false)]
    [InlineData("", false)]
    public async Task Remote_images_that_are_tiny_or_hidden_are_tracking_pixels(string attributes, bool tracker)
    {
        var renderer = new Renderer();
        renderer.Fetcher.Image($"{Remote}p.gif", Gif, "image/gif");

        RenderedMessage rendered = await renderer.RenderAsync(Html($"<p>x<img src=\"{Remote}p.gif\" {attributes}></p>", Context(remoteAllowed: true)));

        Assert.Equal(tracker ? 1 : 0, rendered.TrackersRemoved);
        Assert.Equal(tracker ? 0 : 1, rendered.RemoteResourceCount);
        Assert.Equal(tracker, !rendered.FrameContent.Contains("<img", StringComparison.Ordinal));
        Assert.Equal(tracker ? 0 : 1, renderer.Fetcher.Requested.Count);
    }

    [Theory]
    [InlineData("https://mailtrack.io/trace/a.png", true)]
    [InlineData("https://sub.mailtrack.io/a.png", true)]
    [InlineData("https://MAILTRACK.IO/a.png", true)]
    [InlineData("https://us1.list-manage.com/track/open.php?u=1", true)]
    [InlineData("https://u1.ct.sendgrid.net/wf/open", true)]
    [InlineData("https://notmailtrack.io/a.png", false)]
    [InlineData("https://mailtrack.io.example.com/a.png", false)]
    [InlineData("https://sendgrid.net/a.png", false)]
    public async Task Remote_images_from_the_tracking_services_are_tracking_pixels(string url, bool tracker)
    {
        RenderedMessage rendered = await RenderAsync(Html($"<img src=\"{url}\" width=\"600\" height=\"300\">", Context(remoteAllowed: true)));

        Assert.Equal(tracker ? 1 : 0, rendered.TrackersRemoved);
    }

    [Fact]
    public async Task Tracking_pixels_are_removed_for_every_sender_even_after_remote_content_is_allowed()
    {
        var renderer = new Renderer();
        renderer.Fetcher.Image($"{Remote}pixel.gif", Gif, "image/gif");

        RenderedMessage rendered = await renderer.RenderAsync(Html($"<img src=\"{Remote}pixel.gif\" width=\"1\" height=\"1\">", Context(remoteAllowed: true, sender: null)));

        Assert.Equal(string.Empty, rendered.FrameContent);
        Assert.Equal(1, rendered.TrackersRemoved);
        Assert.Empty(renderer.Fetcher.Requested);
    }

    [Fact]
    public async Task Background_images_in_style_elements_are_rewritten_and_counted()
    {
        var renderer = new Renderer();
        renderer.Parts.Add("2", Png);

        RenderedMessage rendered = await renderer.RenderAsync(Html(
            $"<style>.a {{ background: url(cid:x) no-repeat }} .b {{ background-image: url({Remote}b.png) }} @media (max-width: 600px) {{ .c {{ background: url({Remote}c.png) #fff }} }}</style>",
            inline: [Inline("2", "<x>")]));

        Assert.Equal(
            $"<style>.a {{ background: url(\"{DataUrl("image/png", Png)}\") no-repeat }}\n.b {{ }}\n@media (max-width: 600px) {{ .c {{ background: rgba(255, 255, 255, 1) }} }}</style>",
            rendered.FrameContent);
        Assert.Equal(2, rendered.RemoteResourceCount);
    }

    private static InlinePartInfo Inline(string section, string contentId, string type = "image/png") =>
        new(section, contentId, type, 100, IsDownloaded: true);

    private static string DataUrl(string mediaType, byte[] bytes) => $"data:{mediaType};base64,{Convert.ToBase64String(bytes)}";

    private static byte[] Large(byte[] header, long size)
    {
        byte[] bytes = new byte[size];
        header.CopyTo(bytes, 0);
        return bytes;
    }

    private static IEnumerable<string> SourcesOf(string content)
    {
        const string marker = "src=\"";
        for (int index = content.IndexOf(marker, StringComparison.Ordinal); index >= 0; index = content.IndexOf(marker, index + 1, StringComparison.Ordinal))
        {
            int start = index + marker.Length;
            yield return content[start..content.IndexOf('"', start)];
        }
    }

    private static int CountOf(string text, string value)
    {
        int count = 0;
        for (int index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
