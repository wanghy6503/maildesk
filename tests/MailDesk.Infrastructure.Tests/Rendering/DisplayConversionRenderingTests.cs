using System.Text;
using MailDesk.Core.Conversion;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Conversion;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Rendering;
using MailDesk.Infrastructure.Tests.Conversion;
using Microsoft.Extensions.Logging.Abstractions;
using static MailDesk.Infrastructure.Tests.Rendering.RenderingTesting;

namespace MailDesk.Infrastructure.Tests.Rendering;

/// <summary>
/// 內容管線的台灣繁體顯示（以隨附的 OpenCC）：三種模式、在消毒後的文件樹上只轉換允許的文字、
/// 跨行內標籤的限制與純文字閱讀的整段轉換、單封的切換，以及複製用的內文文字。
/// </summary>
public sealed class DisplayConversionRenderingTests(OpenCcConverterFixture fixture) : IClassFixture<OpenCcConverterFixture>
{
    private readonly IChineseConverter _converter = fixture.Converter;

    [Theory]
    [InlineData(ChineseConversionMode.Off, "<p>软件更新与鼠标</p>")]
    [InlineData(ChineseConversionMode.TaiwanCharacters, "<p>軟件更新與鼠標</p>")]
    [InlineData(ChineseConversionMode.TaiwanPhrases, "<p>軟體更新與滑鼠</p>")]
    public async Task Each_mode_shows_its_own_text(ChineseConversionMode mode, string expected)
    {
        RenderedMessage rendered = await RenderAsync(Html("<p>软件更新与鼠标</p>") with { Conversion = mode });

        Assert.Equal(expected, rendered.FrameContent);
        Assert.Equal(mode != ChineseConversionMode.Off, rendered.ConversionAvailable);
        Assert.Equal(mode != ChineseConversionMode.Off, rendered.ConversionApplied);
    }

    [Fact]
    public async Task Urls_resources_styles_code_attributes_japanese_and_protected_terms_are_not_changed()
    {
        const string Html = """
            <style>.标题 { font-family: "微软雅黑"; }</style>
            <p class="标题" style="font-family: 微软雅黑" title="软件说明" data-x="软件">
              <a href="https://example.com/软件?q=软件" title="打开软件">https://example.com/软件</a>
              <img src="cid:软件图片" alt="软件截图" width="1" height="1">
              请发到 user01@example.com，路径 C:\用户\软件\设置.json，张三的软件
            </p>
            <pre>软件 = 1</pre><p><code>软件()</code> <kbd>软件</kbd> <samp>软件</samp> <tt>软件</tt></p>
            <p translate="no">软件</p><div lang="ja">软件</div><div lang="ko-KR">软件</div><p>软件のダウンロード</p>
            <table summary="软件"><tr><td abbr="软件">软件</td></tr></table>
            """;
        var inline = new InlinePartInfo("2", "<软件图片>", "image/png", RenderingTesting.Png.Length, IsDownloaded: true);
        var renderer = new MessageRenderer(new FakePartContent().Add("2", RenderingTesting.Png), new FakeRemoteImageFetcher(), NullLogger<MessageRenderer>.Instance, _converter, Terms("张三"));

        RenderedMessage original = await renderer.RenderAsync(RenderingTesting.Html(Html, inline: [inline]), Token);
        RenderedMessage converted = await renderer.RenderAsync(RenderingTesting.Html(Html, inline: [inline]) with { Conversion = ChineseConversionMode.TaiwanPhrases }, Token);
        string content = converted.FrameContent;

        Assert.True(converted.ConversionAvailable);
        Assert.Contains("font-family: \"微软雅黑\"", content, StringComparison.Ordinal);
        Assert.Contains(".标题", content, StringComparison.Ordinal);
        Assert.Contains("class=\"标题\"", content, StringComparison.Ordinal);
        Assert.Contains("font-family: 微软雅黑", content, StringComparison.Ordinal);
        Assert.Contains("href=\"https://example.com/软件?q=软件\"", content, StringComparison.Ordinal);
        Assert.Contains(">https://example.com/软件</a>", content, StringComparison.Ordinal);
        Assert.Contains("user01@example.com", content, StringComparison.Ordinal);
        Assert.Contains(@"C:\用户\软件\设置.json", content, StringComparison.Ordinal);
        Assert.Contains("张三的軟體", content, StringComparison.Ordinal);
        Assert.Contains("<pre>软件 = 1</pre>", content, StringComparison.Ordinal);
        Assert.Contains("<code>软件()</code> <kbd>软件</kbd> <samp>软件</samp> <tt>软件</tt>", content, StringComparison.Ordinal);
        Assert.Contains("<p>软件</p>", content, StringComparison.Ordinal);
        Assert.Contains("<div lang=\"ja\">软件</div><div lang=\"ko-KR\">软件</div>", content, StringComparison.Ordinal);
        Assert.Contains("软件のダウンロード", content, StringComparison.Ordinal);
        Assert.Contains("summary=\"软件\"", content, StringComparison.Ordinal);
        Assert.Contains("abbr=\"软件\"", content, StringComparison.Ordinal);
        Assert.Contains("<td abbr=\"软件\">軟體</td>", content, StringComparison.Ordinal);

        // 只有 alt 與 title 兩種屬性被轉換
        Assert.Contains("title=\"軟體說明\"", content, StringComparison.Ordinal);
        Assert.Contains("title=\"開啟軟體\"", content, StringComparison.Ordinal);
        Assert.Contains("alt=\"軟體截圖\"", content, StringComparison.Ordinal);

        // 資源照常寫入：與不轉換時相同的 data: 網址
        Assert.Contains("src=\"data:image/png;base64,", content, StringComparison.Ordinal);
        Assert.Equal(Images(original.FrameContent), Images(content));
        Assert.Empty(converted.InlineSectionsForAttachments);
    }

    [Fact]
    public async Task A_word_split_by_an_inline_tag_only_gets_character_conversion_but_plain_text_reading_converts_the_whole_paragraph()
    {
        MessageRenderRequest request = Html("<p>软<b>件</b>更新</p><p>第二段的鼠标</p>") with { Conversion = ChineseConversionMode.TaiwanPhrases };

        RenderedMessage formatted = await RenderAsync(request);
        RenderedMessage plain = await RenderAsync(request with { PlainTextReading = true });

        // 逐節點轉換：「软」與「件」在不同的文字節點，只有字形的轉換
        Assert.Equal("<p>軟<b>件</b>更新</p><p>第二段的滑鼠</p>", formatted.FrameContent);
        Assert.Contains(">軟體更新\n\n第二段的滑鼠</div>", plain.FrameContent, StringComparison.Ordinal);
        Assert.StartsWith("<div class=\"md-plain\"", plain.FrameContent, StringComparison.Ordinal);
        Assert.True(plain.ConversionApplied);
    }

    [Fact]
    public async Task Plain_text_reading_keeps_paragraphs_and_leaves_code_and_japanese_paragraphs_unchanged()
    {
        const string Html = "<div>软件<br>更新</div><pre>软件\n  鼠标</pre><p>软件のダウンロード</p><p>请访问 https://example.com/软件</p>";

        RenderedMessage plain = await RenderAsync(RenderingTesting.Html(Html) with { Conversion = ChineseConversionMode.TaiwanPhrases, PlainTextReading = true });

        Assert.Contains(
            "軟體\n更新\n\n软件\n  鼠标\n\n软件のダウンロード\n\n請訪問 <a href=\"https://example.com/软件\">https://example.com/软件</a></div>",
            plain.FrameContent,
            StringComparison.Ordinal);
        Assert.False(plain.HasQuote);
        Assert.Equal(0, plain.RemoteResourceCount);
    }

    [Fact]
    public async Task Plain_text_bodies_are_converted_after_quote_and_link_detection()
    {
        const string Text = "请看 https://example.com/软件\n\n张三 写道：\n> 软件";

        RenderedMessage original = await RenderAsync(RenderingTesting.Text(Text));
        RenderedMessage converted = await RenderAsync(RenderingTesting.Text(Text) with { Conversion = ChineseConversionMode.TaiwanPhrases });

        Assert.Equal(original.HasQuote, converted.HasQuote);
        Assert.Contains("請看 <a href=\"https://example.com/软件\">https://example.com/软件</a>", converted.FrameContent, StringComparison.Ordinal);
        Assert.Contains("&gt; 軟體", converted.FrameContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Showing_the_original_reports_that_conversion_is_available_but_renders_the_original()
    {
        MessageRenderRequest request = Html("<p>软件</p>");

        RenderedMessage off = await RenderAsync(request);
        RenderedMessage original = await RenderAsync(request with { Conversion = ChineseConversionMode.TaiwanPhrases, ShowOriginal = true });

        Assert.Equal(off.FrameContent, original.FrameContent);
        Assert.True(original.ConversionAvailable);
        Assert.False(original.ConversionApplied);
    }

    [Fact]
    public async Task Text_that_conversion_would_not_change_reports_no_conversion()
    {
        RenderedMessage rendered = await RenderAsync(Html("<p>Quarterly report 軟體</p>") with { Conversion = ChineseConversionMode.TaiwanPhrases });

        Assert.False(rendered.ConversionAvailable);
        Assert.False(rendered.ConversionApplied);
        Assert.Equal("<p>Quarterly report 軟體</p>", rendered.FrameContent);
    }

    [Fact]
    public async Task The_copied_text_is_the_original_and_the_displayed_text_of_the_whole_message()
    {
        var request = new MessageRenderRequest(
            Message,
            [new BodyText("1", BodyTextFormat.Html, "<p>软<b>件</b>更新</p><p>第二段</p>"), new BodyText("2", BodyTextFormat.PlainText, "附件说明：鼠标")],
            [],
            Context())
        {
            Conversion = ChineseConversionMode.TaiwanPhrases,
        };
        var renderer = new MessageRenderer(new FakePartContent(), new FakeRemoteImageFetcher(), NullLogger<MessageRenderer>.Instance, _converter);

        MessageText formatted = await renderer.GetTextAsync(request, Token);
        MessageText plain = await renderer.GetTextAsync(request with { PlainTextReading = true }, Token);
        MessageText original = await renderer.GetTextAsync(request with { ShowOriginal = true }, Token);

        Assert.Equal("软件更新\n\n第二段\n\n附件说明：鼠标", formatted.Original);
        Assert.Equal("軟件更新\n\n第二段\n\n附件說明：滑鼠", formatted.Displayed);
        Assert.Equal("軟體更新\n\n第二段\n\n附件說明：滑鼠", plain.Displayed);
        Assert.Equal(original.Original, original.Displayed);
    }

    [Theory]
    [InlineData("gb18030", "gb18030", "<p>软件更新与鼠标</p>", "<p>軟體更新與滑鼠</p>")]
    [InlineData("big5", "big5", "<p>軟件更新與鼠標</p>", "<p>軟體更新與滑鼠</p>")]
    [InlineData("utf-8", "big5", "<p>软件更新与鼠标</p>", "<p>軟體更新與滑鼠</p>")]
    public async Task The_body_is_decoded_by_its_charset_first_and_only_then_converted(string actual, string declared, string html, string expected)
    {
        // 轉換的輸入是解碼後的文字：舊式中文編碼照宣告解碼，宣告錯誤而內容是有效 UTF-8 時以 UTF-8 解碼，之後才轉換
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        byte[] bytes = Encoding.GetEncoding(actual).GetBytes(html);
        DecodedText decoded = new BodyTextDecoder(NullLogger<BodyTextDecoder>.Instance).Decode(bytes, declared, Message, "1");
        var request = new MessageRenderRequest(Message, [new BodyText("1", BodyTextFormat.Html, decoded.Text)], [], Context())
        {
            Conversion = ChineseConversionMode.TaiwanPhrases,
        };

        RenderedMessage rendered = await RenderAsync(request);

        Assert.Equal(html, decoded.Text);
        Assert.Equal(expected, rendered.FrameContent);
    }

    private static string[] Images(string content) =>
        [.. System.Text.RegularExpressions.Regex.Matches(content, "src=\"(data:[^\"]+)\"").Select(match => match.Groups[1].Value)];

    private static DisplayConversionService Terms(params string[] terms)
    {
        var service = new DisplayConversionService(new MemorySettingsStore(), new FakeChineseConverter(), NullLogger<DisplayConversionService>.Instance);
        service.SetProtectedTerms(terms);
        return service;
    }

    private Task<RenderedMessage> RenderAsync(MessageRenderRequest request) =>
        new MessageRenderer(new FakePartContent(), new FakeRemoteImageFetcher(), NullLogger<MessageRenderer>.Instance, _converter).RenderAsync(request, Token);
}
