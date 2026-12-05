using System.Text.Json.Nodes;
using MailDesk.Core.Compose.Templates;

namespace MailDesk.Core.Tests.Compose.Templates;

public sealed class TemplateDocumentTests
{
    private static readonly Dictionary<string, string?> NoValues = [];

    private static string Doc(params string[] blocks) => "{\"type\":\"doc\",\"content\":[" + string.Join(",", blocks) + "]}";

    private static string Paragraph(params string[] inline) =>
        inline.Length == 0 ? "{\"type\":\"paragraph\"}" : "{\"type\":\"paragraph\",\"content\":[" + string.Join(",", inline) + "]}";

    private static string Text(string text, string? marks = null) =>
        "{\"type\":\"text\",\"text\":" + JsonValue.Create(text).ToJsonString() + (marks is null ? string.Empty : ",\"marks\":" + marks) + "}";

    private static string Variable(string name) => "{\"type\":\"templateVariable\",\"attrs\":{\"name\":" + JsonValue.Create(name).ToJsonString() + "}}";

    private const string Signature = """{"type":"signature","attrs":{"id":"5","html":"<p>Sig</p>","text":"Sig"}}""";
    private const string Quote = """{"type":"quote","attrs":{"sourceMessageId":"<a@example.com>","kind":"reply","attribution":"A wrote:","html":"<p>Q</p>","text":"Q","collapsed":true}}""";
    private const string ForwardHeader = """{"type":"forwardHeader","attrs":{"title":"Forwarded","rows":[]}}""";

    [Fact]
    public void Braced_names_in_text_become_variable_nodes_that_keep_the_marks()
    {
        string parsed = TemplateDocument.ParseVariables(Doc(Paragraph(Text("Dear {{ Name }}, see {{Date}}.", """[{"type":"bold"}]"""))));

        JsonArray inline = (JsonArray)JsonNode.Parse(parsed)!["content"]![0]!["content"]!;
        Assert.Equal(5, inline.Count);
        Assert.Equal("Dear ", (string?)inline[0]!["text"]);
        Assert.Equal("templateVariable", (string?)inline[1]!["type"]);
        Assert.Equal("Name", (string?)inline[1]!["attrs"]!["name"]);
        Assert.Equal("bold", (string?)inline[1]!["marks"]![0]!["type"]);
        Assert.Equal(", see ", (string?)inline[2]!["text"]);
        Assert.Equal("Date", (string?)inline[3]!["attrs"]!["name"]);
        Assert.Equal(".", (string?)inline[4]!["text"]);
    }

    [Theory]
    [InlineData("{{}}")]
    [InlineData("{{   }}")]
    [InlineData("{{a{b}}")]
    [InlineData("{ {name} }")]
    public void Braces_without_a_usable_name_stay_as_text(string text)
    {
        string parsed = TemplateDocument.ParseVariables(Doc(Paragraph(Text(text))));

        Assert.DoesNotContain("templateVariable", parsed, StringComparison.Ordinal);
        Assert.Empty(TemplateDocument.VariableNames(parsed));
    }

    [Fact]
    public void Variables_with_values_are_filled_and_the_others_stay_as_blank_variables()
    {
        string template = Doc(Paragraph(Text("Hi {{收件者名稱}}, from "), Variable("我的名稱"), Text(" about {{Project}}")));
        var values = new Dictionary<string, string?> { ["收件者名稱"] = "Alice", ["我的名稱"] = null };

        JsonArray content = (JsonArray)JsonNode.Parse(TemplateDocument.HtmlContent(template, values))!;

        JsonArray inline = (JsonArray)content[0]!["content"]!;
        Assert.Equal(["Hi ", "Alice", ", from ", "我的名稱", " about ", "Project"], inline.Select(node => (string?)node!["text"] ?? (string?)node["attrs"]!["name"]));
        Assert.Equal(["text", "text", "text", "templateVariable", "text", "templateVariable"], inline.Select(node => (string?)node!["type"]));
    }

    [Fact]
    public void Template_content_never_carries_signatures_quotes_or_forward_headers()
    {
        string template = Doc(Paragraph(Text("Body")), Signature, ForwardHeader, Quote);

        JsonArray content = (JsonArray)JsonNode.Parse(TemplateDocument.HtmlContent(template, NoValues))!;

        Assert.Equal("paragraph", (string?)Assert.Single(content)!["type"]);
    }

    [Fact]
    public void Plain_content_is_paragraphs_of_text_with_list_and_quote_prefixes()
    {
        string template = Doc(
            Paragraph(Text("Hello "), Variable("Name"), Text("!")),
            """{"type":"bulletList","content":[{"type":"listItem","content":[""" + Paragraph(Text("one")) + """]},{"type":"listItem","content":[""" + Paragraph(Text("two")) + "]}]}",
            """{"type":"blockquote","content":[""" + Paragraph(Text("quoted")) + "]}",
            """{"type":"image","attrs":{"cid":"a@example.com","alt":"logo","width":null,"height":null}}""",
            Paragraph(Text("line"), """{"type":"hardBreak"}""", Text("break")));
        var values = new Dictionary<string, string?> { ["Other"] = "x" };

        JsonArray content = (JsonArray)JsonNode.Parse(TemplateDocument.PlainContent(template, values))!;

        Assert.All(content, node => Assert.Null(node!["attrs"]));
        Assert.Equal(
            ["Hello {{Name}}!", "- one", "- two", "> quoted", "line", "break"],
            content.Select(node => (string?)node!["content"]?[0]?["text"] ?? string.Empty));
    }

    [Fact]
    public void Plain_content_of_an_empty_template_is_one_empty_paragraph()
    {
        JsonArray content = (JsonArray)JsonNode.Parse(TemplateDocument.PlainContent(Doc(), NoValues))!;

        Assert.Equal("""[{"type":"paragraph"}]""", content.ToJsonString());
    }

    [Fact]
    public void A_template_from_a_draft_drops_the_signature_quote_and_forward_header_and_keeps_the_rest()
    {
        string draft = Doc(Paragraph(Text("Keep me")), Paragraph(), Signature, ForwardHeader, Quote);

        string template = TemplateDocument.FromDraft(draft);

        Assert.Equal(Doc(Paragraph(Text("Keep me")), Paragraph()), template);
    }

    [Fact]
    public void A_template_from_a_draft_with_only_typed_nodes_is_one_empty_paragraph()
    {
        Assert.Equal(Doc(Paragraph()), TemplateDocument.FromDraft(Doc(Signature, Quote)));
    }

    [Theory]
    [InlineData(false, "[{\"type\":\"paragraph\"}]")]
    [InlineData(false, "[{\"type\":\"paragraph\"},{\"type\":\"paragraph\",\"content\":[{\"type\":\"text\",\"text\":\"\"}]}]")]
    [InlineData(true, "[{\"type\":\"paragraph\",\"content\":[{\"type\":\"text\",\"text\":\"x\"}]}]")]
    [InlineData(true, "[{\"type\":\"horizontalRule\"}]")]
    [InlineData(true, "[{\"type\":\"paragraph\",\"content\":[{\"type\":\"templateVariable\",\"attrs\":{\"name\":\"n\"}}]}]")]
    public void Only_content_outside_the_typed_nodes_counts_as_replaceable(bool expected, string blocks)
    {
        string document = "{\"type\":\"doc\",\"content\":" + blocks[..^1] + "," + Signature + "," + Quote + "]}";

        Assert.Equal(expected, TemplateDocument.HasReplaceableContent(document));
    }

    [Fact]
    public void Image_content_ids_are_listed_once_in_document_order()
    {
        string image(string cid) => "{\"type\":\"image\",\"attrs\":{\"cid\":\"" + cid + "\",\"alt\":\"\",\"width\":null,\"height\":null}}";
        string document = Doc(image("b@example.com"), "{\"type\":\"blockquote\",\"content\":[" + image("a@example.com") + "]}", image("b@example.com"));

        Assert.Equal(["b@example.com", "a@example.com"], TemplateDocument.ImageContentIds(document));
    }

    [Fact]
    public void Invalid_json_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => TemplateDocument.ParseVariables("not json"));
        Assert.Throws<ArgumentException>(() => TemplateDocument.FromDraft("[1]"));
    }
}
