using MailDesk.Core.Reading;
using static MailDesk.Infrastructure.Tests.Rendering.RenderingTesting;

namespace MailDesk.Infrastructure.Tests.Rendering;

/// <summary>郵件框架色彩處理的判斷。</summary>
public sealed class ColorRuleTests
{
    [Theory]
    [InlineData("<p>Plain black text</p>", ColorTreatment.Theme)]
    [InlineData("<p style=\"color: #000\">x</p>", ColorTreatment.Theme)]
    [InlineData("<p style=\"color: #404040\">x</p>", ColorTreatment.Theme)]
    [InlineData("<p style=\"color: #414040\">x</p>", ColorTreatment.OriginalOnPaper)]
    [InlineData("<p style=\"color: rgb(34, 34, 34)\">x</p>", ColorTreatment.Theme)]
    [InlineData("<font color=\"black\">x</font>", ColorTreatment.Theme)]
    [InlineData("<font color=\"333333\">x</font>", ColorTreatment.Theme)]
    [InlineData("<font color=\"red\">x</font>", ColorTreatment.OriginalOnPaper)]
    [InlineData("<font color=\"not-a-color\">x</font>", ColorTreatment.OriginalOnPaper)]
    [InlineData("<style>a { color: #0563c1 }</style><p>x</p>", ColorTreatment.OriginalOnPaper)]
    [InlineData("<p style=\"color: inherit\">x</p>", ColorTreatment.Theme)]
    [InlineData("<table bgcolor=\"#ffffff\"><tr><td>x</td></tr></table>", ColorTreatment.OriginalOnPaper)]
    [InlineData("<table><tr><td bgcolor=\"#eee\">x</td></tr></table>", ColorTreatment.OriginalOnPaper)]
    [InlineData("<div style=\"background-color: #fafafa\">x</div>", ColorTreatment.OriginalOnPaper)]
    [InlineData("<div style=\"background: #fafafa\">x</div>", ColorTreatment.OriginalOnPaper)]
    [InlineData("<div style=\"background-color: transparent\">x</div>", ColorTreatment.Theme)]
    [InlineData("<div style=\"background-color: rgba(0, 0, 0, 0)\">x</div>", ColorTreatment.Theme)]
    [InlineData("<p><span style=\"background: yellow\">highlight</span></p>", ColorTreatment.Theme)]
    [InlineData("<style>.box { background: #f4f4f4 }</style><p>x</p>", ColorTreatment.OriginalOnPaper)]
    [InlineData("<body bgcolor=\"#f4f4f7\"><p>x</p></body>", ColorTreatment.OriginalOnPaper)]
    [InlineData("<body text=\"#ffffff\"><p>x</p></body>", ColorTreatment.OriginalOnPaper)]
    [InlineData("<meta name=\"color-scheme\" content=\"light dark\"><p style=\"color: red\">x</p>", ColorTreatment.MailAdapts)]
    [InlineData("<meta name=\"supported-color-schemes\" content=\"light dark\"><p>x</p>", ColorTreatment.MailAdapts)]
    [InlineData("<meta name=\"color-scheme\" content=\"light\"><p>x</p>", ColorTreatment.Theme)]
    [InlineData("<style>:root { color-scheme: light dark }</style><table bgcolor=\"#fff\"><tr><td>x</td></tr></table>", ColorTreatment.MailAdapts)]
    [InlineData("<div style=\"color-scheme: dark\">x</div>", ColorTreatment.MailAdapts)]
    [InlineData("<style>@media (prefers-color-scheme: dark) { p { color: white } }</style><p style=\"background: #fff\">x</p>", ColorTreatment.MailAdapts)]
    [InlineData("<style>@media (prefers-color-scheme: light) { p { color: black } }</style><p>x</p>", ColorTreatment.Theme)]
    public async Task Html_in_the_dark_theme_is_classified_by_its_colors(string html, ColorTreatment expected)
    {
        RenderedMessage rendered = await RenderAsync(Html(html, Context(scheme: ReaderColorScheme.Dark)));

        Assert.Equal(expected, rendered.Colors);
    }

    [Theory]
    [InlineData(ReaderColorScheme.Dark, ColorTreatment.Theme)]
    [InlineData(ReaderColorScheme.HighContrast, ColorTreatment.Theme)]
    [InlineData(ReaderColorScheme.Light, ColorTreatment.OriginalOnPaper)]
    public async Task The_light_theme_always_shows_html_in_its_original_colors(ReaderColorScheme scheme, ColorTreatment expected)
    {
        RenderedMessage rendered = await RenderAsync(Html("<p>Plain black text</p>", Context(scheme: scheme)));

        Assert.Equal(expected, rendered.Colors);
    }

    [Theory]
    [InlineData("<p>Plain black text</p>")]
    [InlineData("<meta name=\"color-scheme\" content=\"light dark\"><p>x</p>")]
    public async Task Showing_original_colors_always_uses_the_paper_for_html(string html)
    {
        RenderedMessage rendered = await RenderAsync(Html(html, Context(originalColors: true)));

        Assert.Equal(ColorTreatment.OriginalOnPaper, rendered.Colors);
    }

    [Theory]
    [InlineData(ReaderColorScheme.Light, false)]
    [InlineData(ReaderColorScheme.Dark, false)]
    [InlineData(ReaderColorScheme.Dark, true)]
    [InlineData(ReaderColorScheme.HighContrast, true)]
    public async Task Plain_text_always_uses_the_theme_colors(ReaderColorScheme scheme, bool originalColors)
    {
        RenderedMessage rendered = await RenderAsync(Text("Plain text", Context(scheme: scheme, originalColors: originalColors)));

        Assert.Equal(ColorTreatment.Theme, rendered.Colors);
    }

    [Fact]
    public async Task A_message_without_bodies_uses_the_theme_colors_and_has_no_content()
    {
        RenderedMessage rendered = await RenderAsync(new MessageRenderRequest(Message, [], [], Context()));

        Assert.Equal(ColorTreatment.Theme, rendered.Colors);
        Assert.Equal(string.Empty, rendered.FrameContent);
    }

    [Theory]
    [InlineData("<p>x</p>", "<p>y</p>", ColorTreatment.Theme)]
    [InlineData("<p>x</p>", "<meta name=\"color-scheme\" content=\"dark\"><p>y</p>", ColorTreatment.MailAdapts)]
    [InlineData("<meta name=\"color-scheme\" content=\"dark\"><p>x</p>", "<div style=\"background: #fff\">y</div>", ColorTreatment.OriginalOnPaper)]
    public async Task Several_parts_use_the_paper_if_any_part_needs_it(string first, string second, ColorTreatment expected)
    {
        var request = new MessageRenderRequest(
            Message,
            [new BodyText("1", BodyTextFormat.Html, first), new BodyText("2", BodyTextFormat.PlainText, "text"), new BodyText("3", BodyTextFormat.Html, second)],
            [],
            Context());

        RenderedMessage rendered = await RenderAsync(request);

        Assert.Equal(expected, rendered.Colors);
    }
}
