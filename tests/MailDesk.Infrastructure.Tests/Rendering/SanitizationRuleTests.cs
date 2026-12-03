using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Ganss.Xss;
using static MailDesk.Infrastructure.Tests.Rendering.RenderingTesting;

namespace MailDesk.Infrastructure.Tests.Rendering;

/// <summary>
/// 消毒的規則：保留的元素、連同內容移除的元素、只保留內容的元素、表單欄位、保留的屬性與只在特定元素上保留的屬性、
/// 連結的網址與 CSS。消毒器的預設清單比這裡的規則寬，另以測試證明預設清單中沒有列在規則裡的元素與屬性都不會留下。
/// </summary>
public sealed class SanitizationRuleTests
{
    private static readonly string[] KeptElements =
    [
        "a", "abbr", "address", "b", "bdi", "bdo", "big", "blockquote", "br", "caption", "center", "cite", "code", "col",
        "colgroup", "dd", "del", "details", "dfn", "div", "dl", "dt", "em", "figcaption", "figure", "font", "h1", "h2", "h3",
        "h4", "h5", "h6", "hr", "i", "img", "ins", "kbd", "li", "mark", "ol", "p", "pre", "q", "s", "samp", "small", "span",
        "strike", "strong", "style", "sub", "summary", "sup", "table", "tbody", "td", "tfoot", "th", "thead", "time", "tr",
        "tt", "u", "ul", "var", "wbr",
    ];

    private static readonly string[] KeptAttributes =
    [
        "align", "alt", "bgcolor", "border", "cellpadding", "cellspacing", "class", "color", "colspan", "dir", "face",
        "height", "hspace", "id", "lang", "nowrap", "reversed", "rowspan", "scope", "size", "span", "start", "style",
        "summary", "title", "valign", "vspace", "width", "headers", "abbr", "datetime",
    ];

    private static readonly HtmlParser Parser = new();

    public static TheoryData<string> DefaultTagsNotInTheSpec => [.. HtmlSanitizerDefaults.AllowedTags
        .Where(tag => !KeptElements.Contains(tag) && tag is not ("html" or "head" or "body"))
        .Order(StringComparer.Ordinal)];

    public static TheoryData<string> DefaultAttributesNotInTheSpec => [.. HtmlSanitizerDefaults.AllowedAttributes
        .Concat(HtmlSanitizerDefaults.UriAttributes)
        .Where(attribute => !KeptAttributes.Contains(attribute) && attribute is not ("name" or "type" or "open" or "href" or "src" or "background"))
        .Distinct()
        .Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(DefaultTagsNotInTheSpec))]
    public async Task A_tag_the_sanitizer_allows_by_default_but_the_spec_does_not_list_is_removed(string tag)
    {
        IHtmlDocument output = await RenderToDocumentAsync($"<p>before</p><{tag}>inside</{tag}><p>after</p>");

        Assert.Empty(output.Body!.QuerySelectorAll(tag));
    }

    [Theory]
    [MemberData(nameof(DefaultAttributesNotInTheSpec))]
    public async Task An_attribute_the_sanitizer_allows_by_default_but_the_spec_does_not_list_is_removed(string attribute)
    {
        IHtmlDocument output = await RenderToDocumentAsync(
            $"<div {attribute}=\"x\">d</div><a href=\"https://a.example.com/\" {attribute}=\"x\">a</a><table><tr><td {attribute}=\"x\">t</td></tr></table><img alt=\"i\" {attribute}=\"x\">");

        Assert.All(output.Body!.QuerySelectorAll("*"), element => Assert.False(element.HasAttribute(attribute), $"{attribute} on <{element.LocalName}>"));
    }

    [Theory]
    [InlineData("<b>x</b>", "b")]
    [InlineData("<abbr>x</abbr>", "abbr")]
    [InlineData("<address>x</address>", "address")]
    [InlineData("<bdi>x</bdi><bdo dir=\"rtl\">y</bdo>", "bdo")]
    [InlineData("<big>x</big><small>y</small>", "big")]
    [InlineData("<blockquote>x</blockquote>", "blockquote")]
    [InlineData("<center>x</center>", "center")]
    [InlineData("<cite>x</cite><code>y</code><dfn>z</dfn>", "dfn")]
    [InlineData("<del>x</del><ins>y</ins><mark>z</mark>", "mark")]
    [InlineData("<details><summary>s</summary>x</details>", "summary")]
    [InlineData("<dl><dt>t</dt><dd>d</dd></dl>", "dd")]
    [InlineData("<figure><img alt=\"x\"><figcaption>c</figcaption></figure>", "figcaption")]
    [InlineData("<font face=\"Arial\" color=\"red\" size=\"3\">x</font>", "font")]
    [InlineData("<h1>1</h1><h6>6</h6><hr>", "h6")]
    [InlineData("<kbd>x</kbd><samp>y</samp><tt>z</tt><var>v</var>", "var")]
    [InlineData("<ol><li>x</li></ol><ul><li>y</li></ul>", "li")]
    [InlineData("<pre>x</pre><q>y</q><s>z</s><strike>w</strike>", "strike")]
    [InlineData("<sub>x</sub><sup>y</sup><u>z</u><wbr>", "wbr")]
    [InlineData("<time datetime=\"2026-01-01\">x</time>", "time")]
    [InlineData("<table><caption>c</caption><colgroup><col span=\"2\"></colgroup><thead><tr><th>h</th></tr></thead><tbody><tr><td>d</td></tr></tbody><tfoot><tr><td>f</td></tr></tfoot></table>", "col")]
    [InlineData("<style>p { color: red }</style>", "style")]
    public async Task The_elements_in_the_list_are_kept(string html, string element)
    {
        IHtmlDocument output = await RenderToDocumentAsync(html);

        Assert.NotEmpty(output.Body!.QuerySelectorAll(element));
    }

    [Theory]
    [InlineData("script")]
    [InlineData("template")]
    [InlineData("iframe")]
    [InlineData("object")]
    [InlineData("applet")]
    [InlineData("portal")]
    [InlineData("title")]
    [InlineData("svg")]
    [InlineData("math")]
    [InlineData("audio")]
    [InlineData("video")]
    [InlineData("canvas")]
    [InlineData("picture")]
    [InlineData("select")]
    [InlineData("textarea")]
    [InlineData("datalist")]
    [InlineData("dialog")]
    [InlineData("output")]
    [InlineData("progress")]
    [InlineData("meter")]
    [InlineData("map")]
    [InlineData("noembed")]
    public async Task Removed_elements_take_their_content_with_them(string tag)
    {
        string content = await ContentOfHtmlAsync($"<p>before</p><{tag}>secret content</{tag}><p>after</p>");

        Assert.DoesNotContain("secret content", content, StringComparison.Ordinal);
        Assert.DoesNotContain("<" + tag, content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("after", content, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<embed src=\"https://a.example.com/x\">")]
    [InlineData("<frameset><frame src=\"https://a.example.com/x\"></frameset>")]
    [InlineData("<link rel=\"stylesheet\" href=\"https://a.example.com/x.css\">")]
    [InlineData("<meta http-equiv=\"refresh\" content=\"0\">")]
    [InlineData("<base href=\"https://a.example.com/\">")]
    [InlineData("<video><source src=\"https://a.example.com/x\"><track src=\"https://a.example.com/t\"></video>")]
    [InlineData("<keygen name=\"k\">")]
    [InlineData("<map name=\"m\"><area href=\"https://a.example.com/\"></map>")]
    public async Task Void_elements_in_the_removal_list_are_removed(string html)
    {
        IHtmlDocument output = await RenderToDocumentAsync("<p>x</p>" + html);

        Assert.Equal(["p"], output.Body!.QuerySelectorAll("*").Select(element => element.LocalName));
    }

    [Theory]
    [InlineData("<form action=\"https://a.example.com/\">form text</form>", "form text")]
    [InlineData("<fieldset><legend>legend text</legend>fieldset text</fieldset>", "legend textfieldset text")]
    [InlineData("<label for=\"x\">label text</label>", "label text")]
    [InlineData("<button type=\"submit\">button text</button>", "button text")]
    [InlineData("<noscript>noscript text</noscript>", "noscript text")]
    [InlineData("<menu><li>menu item</li></menu>", "menu item")]
    [InlineData("<x-custom>custom text</x-custom>", "custom text")]
    [InlineData("<article><section>section text</section></article>", "section text")]
    [InlineData("<marquee>marquee text</marquee>", "marquee text")]
    public async Task Elements_outside_the_list_leave_their_content(string html, string text)
    {
        IHtmlDocument output = await RenderToDocumentAsync(html);

        Assert.Equal(text, output.Body!.TextContent);
        Assert.Empty(output.Body.QuerySelectorAll("form, fieldset, legend, label, button, noscript, menu, x-custom, article, section, marquee"));
    }

    [Theory]
    [InlineData("<input type=\"submit\" value=\"Send\">", "Send")]
    [InlineData("<input type=\"button\" value=\"Cancel\">", "Cancel")]
    [InlineData("<input type=\"reset\" value=\"Clear\">", "Clear")]
    [InlineData("<input type=\" Submit \" value=\"Mixed case\">", "Mixed case")]
    [InlineData("<input type=\"submit\">", "")]
    [InlineData("<input type=\"text\" value=\"typed\">", "")]
    [InlineData("<input type=\"password\" value=\"secret\">", "")]
    [InlineData("<input type=\"hidden\" value=\"token\">", "")]
    [InlineData("<input type=\"image\" src=\"https://a.example.com/go.png\" value=\"Go\">", "")]
    [InlineData("<input value=\"no type\">", "")]
    public async Task Inputs_are_replaced_by_their_value_only_for_buttons(string html, string text)
    {
        IHtmlDocument output = await RenderToDocumentAsync(html);

        Assert.Equal(text, output.Body!.TextContent);
        Assert.Empty(output.Body.QuerySelectorAll("input, img"));
    }

    [Theory]
    [InlineData("<p align=\"center\" class=\"c\" dir=\"rtl\" id=\"i\" lang=\"en\" title=\"t\" style=\"color: red\">x</p>", "p", "align,class,dir,id,lang,title,style")]
    [InlineData("<table border=\"1\" cellpadding=\"2\" cellspacing=\"3\" bgcolor=\"#fff\" width=\"100\" summary=\"s\"><tr><td colspan=\"2\" rowspan=\"1\" valign=\"top\" nowrap headers=\"h\" height=\"9\">x</td></tr></table>", "td", "colspan,rowspan,valign,nowrap,headers,height")]
    [InlineData("<table><tr><th scope=\"col\" abbr=\"a\">x</th></tr></table>", "th", "scope,abbr")]
    [InlineData("<img alt=\"a\" hspace=\"1\" vspace=\"2\" border=\"0\">", "img", "alt,hspace,vspace,border")]
    [InlineData("<ol reversed start=\"3\" type=\"a\"><li type=\"i\">x</li></ol>", "ol", "reversed,start,type")]
    [InlineData("<ul type=\"square\"><li>x</li></ul>", "ul", "type")]
    [InlineData("<details open><summary>s</summary></details>", "details", "open")]
    [InlineData("<a name=\"anchor\">x</a>", "a", "name")]
    [InlineData("<colgroup span=\"2\"></colgroup>", "colgroup", "span")]
    [InlineData("<del datetime=\"2026-01-01\">x</del>", "del", "datetime")]
    [InlineData("<font face=\"Arial\" color=\"red\" size=\"2\">x</font>", "font", "face,color,size")]
    [InlineData("<blockquote type=\"cite\">x</blockquote>", "blockquote", "type")]
    public async Task The_attributes_in_the_list_are_kept(string html, string element, string attributes)
    {
        string wrapped = element is "colgroup" ? $"<table>{html}</table>" : html;
        IHtmlDocument output = await RenderToDocumentAsync(wrapped);
        IElement found = output.Body!.QuerySelector(element)!;

        Assert.All(attributes.Split(','), attribute => Assert.True(found.HasAttribute(attribute), attribute));
    }

    [Theory]
    [InlineData("<p name=\"n\">x</p>", "name")]
    [InlineData("<img name=\"n\" alt=\"a\">", "name")]
    [InlineData("<p type=\"t\">x</p>", "type")]
    [InlineData("<blockquote type=\"other\">x</blockquote>", "type")]
    [InlineData("<p open>x</p>", "open")]
    [InlineData("<p href=\"https://a.example.com/\">x</p>", "href")]
    [InlineData("<p src=\"https://a.example.com/x.png\">x</p>", "src")]
    [InlineData("<div background=\"https://a.example.com/x.png\">x</div>", "background")]
    [InlineData("<table><tr background=\"https://a.example.com/x.png\"><td>x</td></tr></table>", "background")]
    public async Task Restricted_attributes_are_removed_from_other_elements(string html, string attribute)
    {
        IHtmlDocument output = await RenderToDocumentAsync(html);

        Assert.All(output.Body!.QuerySelectorAll("*"), element => Assert.False(element.HasAttribute(attribute), $"{attribute} on <{element.LocalName}>"));
    }

    [Theory]
    [InlineData("onclick")]
    [InlineData("onerror")]
    [InlineData("ONLOAD")]
    [InlineData("onpointerdown")]
    [InlineData("target")]
    [InlineData("ping")]
    [InlineData("download")]
    [InlineData("action")]
    [InlineData("formaction")]
    [InlineData("srcset")]
    [InlineData("poster")]
    [InlineData("lowsrc")]
    [InlineData("longdesc")]
    [InlineData("usemap")]
    [InlineData("cite")]
    [InlineData("xmlns")]
    [InlineData("data-tracking")]
    [InlineData("aria-label")]
    [InlineData("role")]
    [InlineData("tabindex")]
    [InlineData("accesskey")]
    [InlineData("contenteditable")]
    [InlineData("autofocus")]
    [InlineData("popover")]
    public async Task The_named_dangerous_attributes_are_removed_everywhere(string attribute)
    {
        IHtmlDocument output = await RenderToDocumentAsync(
            $"<a href=\"https://a.example.com/\" {attribute}=\"x\">a</a><img alt=\"i\" {attribute}=\"x\"><blockquote {attribute}=\"x\">q</blockquote><div {attribute}=\"x\">d</div>");

        Assert.All(output.Body!.QuerySelectorAll("*"), element => Assert.DoesNotContain(element.Attributes, a => a.Name.Equals(attribute, StringComparison.OrdinalIgnoreCase)));
    }

    [Theory]
    [InlineData("https://www.example.com/path?q=1#f", "https://www.example.com/path?q=1#f")]
    [InlineData("http://example.com", "http://example.com")]
    [InlineData("HTTPS://EXAMPLE.COM/", "HTTPS://EXAMPLE.COM/")]
    [InlineData("mailto:someone@example.com", "mailto:someone@example.com")]
    [InlineData("MailTo:someone@example.com?subject=x", "MailTo:someone@example.com?subject=x")]
    [InlineData("#section", "#section")]
    [InlineData("  https://example.com/  ", "https://example.com/")]
    [InlineData("https://exa\tmple.com/", "https://example.com/")]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("JAVASCRIPT:alert(1)", null)]
    [InlineData("java\tscript:alert(1)", null)]
    [InlineData("java&#10;script:alert(1)", null)]
    [InlineData("&#x6A;avascript:alert(1)", null)]
    [InlineData("data:text/html,x", null)]
    [InlineData("vbscript:x", null)]
    [InlineData("file:///C:/x", null)]
    [InlineData("ftp://example.com/x", null)]
    [InlineData("tel:+886212345678", null)]
    [InlineData("sms:+886912345678", null)]
    [InlineData("cid:part@example.com", null)]
    [InlineData("maildesk://open", null)]
    [InlineData("relative/path", null)]
    [InlineData("/root/path", null)]
    [InlineData("//example.com/protocol-relative", null)]
    [InlineData("?query", null)]
    [InlineData("https:///no-host", null)]
    [InlineData("", null)]
    public async Task Links_keep_only_http_https_mailto_and_fragments(string href, string? expected)
    {
        IHtmlDocument output = await RenderToDocumentAsync($"<a href=\"{href}\">link text</a>");
        IElement anchor = output.Body!.QuerySelector("a")!;

        Assert.Equal(expected, anchor.GetAttribute("href"));
        Assert.Equal("link text", anchor.TextContent);
    }

    [Theory]
    [InlineData("color: red; font-weight: bold", "color: rgba(255, 0, 0, 1); font-weight: bold")]
    [InlineData("position: fixed; top: 0", "position: absolute; top: 0")]
    [InlineData("position: fixed !important", "position: absolute !important")]
    [InlineData("position: sticky", "position: sticky")]
    [InlineData("behavior: url(x.htc); color: blue", "color: rgba(0, 0, 255, 1)")]
    [InlineData("-moz-binding: url(x.xml); color: blue", "color: rgba(0, 0, 255, 1)")]
    [InlineData("width: expression(alert(1)); color: blue", "color: rgba(0, 0, 255, 1)")]
    [InlineData("cursor: url(https://t.example.com/c.cur), auto; color: blue", "color: rgba(0, 0, 255, 1)")]
    [InlineData("list-style: url(https://t.example.com/b.png) inside; color: blue", "color: rgba(0, 0, 255, 1)")]
    [InlineData("border-image: url(https://t.example.com/b.png) 30; color: blue", "color: rgba(0, 0, 255, 1)")]
    [InlineData("mask-image: url(https://t.example.com/m.png); color: blue", "color: rgba(0, 0, 255, 1)")]
    [InlineData("filter: url(#f); color: blue", "color: rgba(0, 0, 255, 1)")]
    [InlineData("background-image: image-set('a.png' 1x); color: blue", "color: rgba(0, 0, 255, 1)")]
    [InlineData("background-image: -webkit-image-set(url(a.png) 1x); color: blue", "color: rgba(0, 0, 255, 1)")]
    [InlineData("--x: url(https://t.example.com/a.png); color: blue", "color: rgba(0, 0, 255, 1)")]
    [InlineData("background: var(--x); color: blue", "color: rgba(0, 0, 255, 1)")]
    [InlineData("color-scheme: light dark", "color-scheme: light dark")]
    public async Task Inline_css_follows_the_declaration_rules(string style, string expected)
    {
        IHtmlDocument output = await RenderToDocumentAsync($"<div style=\"{style}\">x</div>");

        Assert.Equal(expected, output.Body!.QuerySelector("div")!.GetAttribute("style"));
    }

    [Theory]
    [InlineData("@import url(https://a.example.com/x.css); p { color: red }", "p { color: rgba(255, 0, 0, 1) }")]
    [InlineData("@font-face { font-family: x; src: url(https://a.example.com/f.woff) } p { color: red }", "p { color: rgba(255, 0, 0, 1) }")]
    [InlineData("@charset \"utf-8\"; p { color: red }", "p { color: rgba(255, 0, 0, 1) }")]
    [InlineData("@page { margin: 1cm } p { color: red }", "p { color: rgba(255, 0, 0, 1) }")]
    [InlineData("@namespace svg url(http://www.w3.org/2000/svg); p { color: red }", "p { color: rgba(255, 0, 0, 1) }")]
    [InlineData("@supports (display: grid) { p { display: grid } } p { color: red }", "p { color: rgba(255, 0, 0, 1) }")]
    [InlineData("@media (prefers-color-scheme: dark) { p { color: white } }", "@media (prefers-color-scheme: dark) { p { color: rgba(255, 255, 255, 1) } }")]
    [InlineData("p { position: fixed; content: url(https://t.example.com/x.png) }", "p { position: absolute }")]
    [InlineData("p { content: \"\\3c /style>\" ; color: red }", "p { color: rgba(255, 0, 0, 1) }")]
    public async Task Style_elements_follow_the_rule_and_declaration_rules(string css, string expected)
    {
        IHtmlDocument output = await RenderToDocumentAsync($"<style>{css}</style><p>x</p>");

        Assert.Equal(expected, output.Body!.QuerySelector("style")!.TextContent);
    }

    [Fact]
    public async Task Styles_in_the_head_are_kept_in_order_before_the_body_content()
    {
        string content = await ContentOfHtmlAsync("<html><head><style>.a { color: red }</style><title>t</title><style>.b { color: blue }</style></head><body><p>x</p></body></html>");

        Assert.StartsWith("<style>.a { color: rgba(255, 0, 0, 1) }</style><style>.b { color: rgba(0, 0, 255, 1) }</style>", content, StringComparison.Ordinal);
        Assert.DoesNotContain("<title", content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_body_appearance_is_carried_by_a_wrapper_and_its_events_are_dropped()
    {
        IHtmlDocument output = await RenderToDocumentAsync("<html dir=\"rtl\" lang=\"he\"><body bgcolor=\"f0f0f0\" text=\"#333\" onload=\"x()\" style=\"margin: 0\"><p>x</p></body></html>");
        IElement wrapper = output.Body!.Children.Single();

        Assert.Equal("div", wrapper.LocalName);
        Assert.Equal("background-color: rgba(240, 240, 240, 1); color: rgba(51, 51, 51, 1); margin: 0", wrapper.GetAttribute("style"));
        Assert.Equal("rtl", wrapper.GetAttribute("dir"));
        Assert.Equal("he", wrapper.GetAttribute("lang"));
    }

    [Fact]
    public async Task A_body_without_appearance_attributes_has_no_wrapper()
    {
        string content = await ContentOfHtmlAsync("<body onload=\"x()\"><p>x</p></body>");

        Assert.Equal("<p>x</p>", content);
    }

    [Fact]
    public async Task Comments_are_removed()
    {
        string content = await ContentOfHtmlAsync("<p>a<!-- hidden --></p><!--[if mso]><p>mso</p><![endif]-->");

        Assert.Equal("<p>a</p>", content);
    }

    [Fact]
    public async Task The_reserved_classes_of_the_pipeline_cannot_come_from_the_mail()
    {
        string content = await ContentOfHtmlAsync("<div class=\"md-quote\">a</div><div class=\"md-plain keep\">b</div>");

        Assert.Equal("<div>a</div><div class=\"keep\">b</div>", content);
    }

    private static async Task<IHtmlDocument> RenderToDocumentAsync(string html) =>
        Parser.ParseDocument("<!doctype html><html><body>" + await ContentOfHtmlAsync(html) + "</body></html>");
}
