using System.Globalization;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Mime;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using static MailDesk.Infrastructure.Tests.Rendering.RenderingTesting;

namespace MailDesk.Infrastructure.Tests.Rendering;

/// <summary>
/// 真實郵件樣本集：依常見郵件程式的實際結構撰寫（只用 example 網域、不含真實的個人資料）。每封以 MimeKit 解析，
/// 依結構選出內文部分並以產品的字元集解碼（含 Big5），內嵌部分放進記憶體，再以深色主題、未放行遠端內容產生框架文件。
/// 輸出以快照固定；引文、內嵌圖片與色彩處理另外斷言。
/// </summary>
public sealed class MailCorpusTests
{
    private static readonly string SampleDirectory = SamplePath("Samples/Mail");

    private static readonly BodyTextDecoder Decoder = new(NullLogger<BodyTextDecoder>.Instance);

    public static TheoryData<string> Samples => [.. Directory.EnumerateFiles(SampleDirectory, "*.eml")
        .Select(file => Path.GetFileNameWithoutExtension(file))
        .Order(StringComparer.Ordinal)];

    [Fact]
    public void The_corpus_has_at_least_fifteen_messages()
    {
        Assert.True(Samples.Count >= 15, $"{Samples.Count} messages");
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public async Task The_output_matches_its_snapshot(string name)
    {
        (RenderedMessage rendered, _) = await RenderSampleAsync(name);

        AssertSnapshot($"Snapshots/Mail/{name}.txt", Describe(rendered));
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public async Task The_output_passes_the_safety_rules(string name)
    {
        (RenderedMessage rendered, IReadOnlyList<string> images) = await RenderSampleAsync(name);

        SafeOutput.Assert(rendered.FrameContent, images);
    }

    [Theory]
    [InlineData("gmail-reply", true)]
    [InlineData("gmail-inline-reply", false)]
    [InlineData("gmail-forward", false)]
    [InlineData("outlook-desktop-reply", true)]
    [InlineData("outlook-web-reply", true)]
    [InlineData("outlook-forward", false)]
    [InlineData("outlook-original-message-zh", true)]
    [InlineData("big5-outlook-reply", true)]
    [InlineData("apple-mail-reply", true)]
    [InlineData("apple-mail-forward", false)]
    [InlineData("thunderbird-reply", true)]
    [InlineData("yahoo-reply", true)]
    [InlineData("utf8-plain-reply-zh", true)]
    [InlineData("plain-text-only", false)]
    [InlineData("newsletter-table", false)]
    [InlineData("mixed-two-text-parts", false)]
    public async Task The_trailing_quote_is_detected_as_specified(string name, bool folded)
    {
        (RenderedMessage rendered, _) = await RenderSampleAsync(name);

        Assert.Equal(folded, rendered.HasQuote);
        Assert.Equal(folded, rendered.QuoteFoldedByDefault);
        Assert.Equal(folded ? 1 : 0, CountOccurrences(rendered.FrameContent, "class=\"md-quote\""));
    }

    [Theory]
    [InlineData("gmail-reply", "Thanks! The photos look great.", "Here are the photos from the trip")]
    [InlineData("outlook-desktop-reply", "The numbers look right to me.", "could you check the attached numbers")]
    [InlineData("outlook-web-reply", "Thursday works.", "Are you free for lunch")]
    [InlineData("outlook-original-message-zh", "下週二下午兩點可以", "請問下週二下午是否方便開會")]
    [InlineData("big5-outlook-reply", "附上本週的進度報告", "請於週五前提供進度報告")]
    [InlineData("apple-mail-reply", "Sounds good, see you at seven.", "Dinner at seven on Saturday?")]
    [InlineData("thunderbird-reply", "I added two items to the list.", "Draft release notes are in the shared folder.")]
    [InlineData("yahoo-reply", "I'll bring the second book.", "Who can bring the second book on Sunday?")]
    [InlineData("utf8-plain-reply-zh", "週三下午可以", "請問週三下午有空嗎？")]
    public async Task The_reply_stays_outside_the_folded_quote_and_the_quoted_text_is_inside(string name, string reply, string quoted)
    {
        (RenderedMessage rendered, _) = await RenderSampleAsync(name);
        int quoteStart = rendered.FrameContent.IndexOf("class=\"md-quote\"", StringComparison.Ordinal);

        Assert.InRange(rendered.FrameContent.IndexOf(reply, StringComparison.Ordinal), 0, quoteStart);
        Assert.True(rendered.FrameContent.IndexOf(quoted, StringComparison.Ordinal) > quoteStart);
    }

    [Fact]
    public async Task Inline_images_are_written_as_data_urls_by_their_content_and_the_rest_are_listed_as_attachments()
    {
        (RenderedMessage rendered, _) = await RenderSampleAsync("inline-images-cid");

        // 平面圖（PNG）與標誌（宣告為 JPEG、內容是 GIF）寫入；點陣圖不支援；照片還在下載；沒被參照的與 mixed 中的圖片列在附件
        Assert.Contains($"src=\"data:image/png;base64,{Convert.ToBase64String(Png)}\"", rendered.FrameContent, StringComparison.Ordinal);
        Assert.Contains($"src=\"data:image/gif;base64,{Convert.ToBase64String(Gif)}\"", rendered.FrameContent, StringComparison.Ordinal);
        Assert.Contains($"background=\"data:image/png;base64,{Convert.ToBase64String(Png)}\"", rendered.FrameContent, StringComparison.Ordinal);
        Assert.Equal(["1.5"], rendered.PendingInlineSections);
        Assert.Equal(["1.4", "1.6", "2"], rendered.InlineSectionsForAttachments);
        Assert.Contains(new RenderProblem(RenderProblemKind.InlineImageUnsupported, "1.4"), rendered.Problems);
        Assert.Contains(new RenderProblem(RenderProblemKind.InlineImageMissing, "1.1"), rendered.Problems);
        Assert.DoesNotContain("Missing", rendered.FrameContent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("newsletter-table", ColorTreatment.OriginalOnPaper)]
    [InlineData("dark-mode-newsletter", ColorTreatment.MailAdapts)]
    [InlineData("simple-html-black-text", ColorTreatment.Theme)]
    [InlineData("plain-text-only", ColorTreatment.Theme)]
    [InlineData("gmail-reply", ColorTreatment.Theme)]
    public async Task The_color_treatment_follows_the_mail(string name, ColorTreatment expected)
    {
        (RenderedMessage rendered, _) = await RenderSampleAsync(name);

        Assert.Equal(expected, rendered.Colors);
    }

    [Fact]
    public async Task The_newsletter_blocks_remote_images_removes_trackers_and_flags_the_deceptive_link()
    {
        (RenderedMessage rendered, _) = await RenderSampleAsync("newsletter-table");

        Assert.Equal(2, rendered.TrackersRemoved);
        Assert.Equal(1, rendered.DeceptiveLinkCount);
        Assert.False(rendered.RemoteContentShown);
        Assert.DoesNotContain("cdn.example.com", rendered.FrameContent, StringComparison.Ordinal);
        Assert.True(rendered.RemoteResourceCount >= 3, $"{rendered.RemoteResourceCount} remote resources");
    }

    [Fact]
    public async Task The_tracking_pixels_of_the_shop_mail_are_removed_and_ordinary_images_are_counted()
    {
        (RenderedMessage rendered, _) = await RenderSampleAsync("tracking-pixels");

        // 1×1、以 !important 寫成的 1px、隱藏、追蹤服務的主機、2×2 是追蹤像素；3×1 與兩張商品圖不是
        Assert.Equal(5, rendered.TrackersRemoved);
        Assert.Equal(3, rendered.RemoteResourceCount);
    }

    /// <summary>解析樣本並產生框架文件；傳回測試提供給管線的內嵌圖片寫成的 data: 網址。</summary>
    internal static async Task<(RenderedMessage Rendered, IReadOnlyList<string> Images)> RenderSampleAsync(string name)
    {
        MimeMessage message = await MimeMessage.LoadAsync(Path.Combine(SampleDirectory, name + ".eml"), Token);
        var renderer = new Renderer();
        var bodies = new List<BodyText>();
        var inline = new List<InlinePartInfo>();
        var images = new List<string>();
        Collect(message.Body!, message.Body is Multipart ? string.Empty : "1", bodies, inline, renderer.Parts, images);

        var request = new MessageRenderRequest(Message, bodies, inline, Context());
        return (await renderer.RenderAsync(request), images);
    }

    /// <summary>依結構收集內文部分與內嵌部分：alternative 取最後一個 HTML（沒有時取純文字），related 的第一個部分是內文。</summary>
    private static void Collect(MimeEntity entity, string section, List<BodyText> bodies, List<InlinePartInfo> inline, FakePartContent parts, List<string> images)
    {
        string Child(int index) => section.Length == 0 ? (index + 1).ToString(CultureInfo.InvariantCulture) : $"{section}.{index + 1}";

        switch (entity)
        {
            case MultipartAlternative alternative:
                {
                    int chosen = alternative.IndexOf(alternative.LastOrDefault(part => part.ContentType.IsMimeType("text", "html")) ?? alternative[^1]);
                    Collect(alternative[chosen], Child(chosen), bodies, inline, parts, images);
                    break;
                }

            case Multipart multipart:
                for (int i = 0; i < multipart.Count; i++)
                {
                    Collect(multipart[i], Child(i), bodies, inline, parts, images);
                }

                break;
            case TextPart text when !text.IsAttachment:
                {
                    using var buffer = new MemoryStream();
                    text.Content!.DecodeTo(buffer);
                    string decoded = Decoder.Decode(buffer.ToArray(), text.ContentType.Charset, Message, section).Text;
                    bodies.Add(new BodyText(section, text.IsHtml ? BodyTextFormat.Html : BodyTextFormat.PlainText, decoded));
                    break;
                }

            case MimePart part:
                {
                    using var buffer = new MemoryStream();
                    part.Content!.DecodeTo(buffer);
                    byte[] bytes = buffer.ToArray();
                    bool downloaded = part.Headers["X-Test-Not-Downloaded"] is null;
                    if (downloaded)
                    {
                        parts.Add(section, bytes);
                        images.Add($"data:{(bytes[0] == 0x47 ? "image/gif" : "image/png")};base64,{Convert.ToBase64String(bytes)}");
                    }

                    string? contentId = part.ContentId is null ? null : $"<{part.ContentId}>";
                    inline.Add(new InlinePartInfo(section, contentId, part.ContentType.MimeType, bytes.Length, downloaded));
                    break;
                }
        }
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        for (int index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
