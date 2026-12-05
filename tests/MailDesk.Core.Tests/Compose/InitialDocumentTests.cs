using System.Text.Json;
using MailDesk.Core.Compose;
using static MailDesk.Core.Tests.Compose.ComposeFixtures;

namespace MailDesk.Core.Tests.Compose;

public sealed class InitialDocumentTests
{
    // 編輯器文件模型允許的節點型別與每種節點可以有的屬性；初始文件不能用到這以外的名稱
    private static readonly Dictionary<string, string[]> AllowedAttributes = new(StringComparer.Ordinal)
    {
        ["doc"] = [],
        ["paragraph"] = ["align", "indent"],
        ["text"] = [],
        ["hardBreak"] = [],
        ["signature"] = ["id", "html", "text"],
        ["quote"] = ["sourceMessageId", "kind", "attribution", "html", "text", "collapsed"],
        ["forwardHeader"] = ["title", "rows"],
    };

    private static readonly SignatureContent Signature = new(new SignatureId(100), "<p>Me</p>", "Me\nExample Inc.");

    private static readonly QuoteSource Content = new("<p>Hello</p>", "Hello\n> earlier\n\nBye\n");

    private static DraftSeed Seed(DraftKind kind, DraftFormat format = DraftFormat.Html, QuoteSource? content = null, MailtoMessage? mailto = null) =>
        DraftDerivation.Create(new DraftRequest(kind, format, AllIdentities, English)
        {
            Source = kind == DraftKind.New ? null : Source(cc: [A("carol@example.net")]),
            Content = content ?? Content,
            ViewAccount = Work,
            Mailto = mailto,
        });

    [Theory]
    [InlineData(DraftKind.New, DraftFormat.Html)]
    [InlineData(DraftKind.Reply, DraftFormat.Html)]
    [InlineData(DraftKind.ReplyAll, DraftFormat.Html)]
    [InlineData(DraftKind.Forward, DraftFormat.Html)]
    [InlineData(DraftKind.ForwardAsAttachment, DraftFormat.Html)]
    [InlineData(DraftKind.Resend, DraftFormat.Html)]
    [InlineData(DraftKind.New, DraftFormat.Plain)]
    [InlineData(DraftKind.Reply, DraftFormat.Plain)]
    [InlineData(DraftKind.Forward, DraftFormat.Plain)]
    public void Output_is_json_that_uses_only_the_allowed_node_types_and_attributes(DraftKind kind, DraftFormat format)
    {
        using JsonDocument document = JsonDocument.Parse(InitialDocument.Create(Seed(kind, format), Signature));

        Assert.Equal("doc", document.RootElement.GetProperty("type").GetString());
        AssertAllowed(document.RootElement);
    }

    [Fact]
    public void New_message_has_an_empty_paragraph_and_the_signature_last()
    {
        using JsonDocument document = Parse(Seed(DraftKind.New), Signature);

        Assert.Equal(["paragraph", "signature"], Types(document));
        JsonElement[] content = Nodes(document);
        Assert.False(content[0].TryGetProperty("content", out _));
        JsonElement attrs = content[1].GetProperty("attrs");
        Assert.Equal("100", attrs.GetProperty("id").GetString());
        Assert.Equal("<p>Me</p>", attrs.GetProperty("html").GetString());
        Assert.Equal("Me\nExample Inc.", attrs.GetProperty("text").GetString());
    }

    [Fact]
    public void New_message_without_a_signature_is_a_single_empty_paragraph()
    {
        Assert.Equal("{\"type\":\"doc\",\"content\":[{\"type\":\"paragraph\"}]}", InitialDocument.Create(Seed(DraftKind.New), signature: null));
    }

    [Fact]
    public void Temporary_signature_has_an_empty_id()
    {
        using JsonDocument document = Parse(Seed(DraftKind.New), Signature with { Id = null });

        Assert.Equal(string.Empty, Nodes(document)[1].GetProperty("attrs").GetProperty("id").GetString());
    }

    [Fact]
    public void Mailto_body_lines_come_before_the_signature()
    {
        Assert.True(Mailto.TryParse("mailto:a@example.com?body=One%0A%0AThree", out MailtoMessage? mailto));

        using JsonDocument document = Parse(Seed(DraftKind.New, mailto: mailto), Signature);

        Assert.Equal(["paragraph", "paragraph", "paragraph", "signature"], Types(document));
        Assert.Equal(["One", string.Empty, "Three"], Nodes(document).Take(3).Select(Text));
    }

    [Fact]
    public void Reply_has_an_empty_paragraph_the_signature_and_a_collapsed_quote()
    {
        using JsonDocument document = Parse(Seed(DraftKind.Reply), Signature);

        Assert.Equal(["paragraph", "signature", "quote"], Types(document));
        JsonElement quote = Nodes(document)[2].GetProperty("attrs");
        Assert.Equal("<source@example.net>", quote.GetProperty("sourceMessageId").GetString());
        Assert.Equal("reply", quote.GetProperty("kind").GetString());
        Assert.Equal("On 2026-03-04 09:30, Alice <alice@example.net> wrote:", quote.GetProperty("attribution").GetString());
        Assert.Equal("<p>Hello</p>", quote.GetProperty("html").GetString());
        Assert.True(quote.GetProperty("collapsed").GetBoolean());
    }

    [Fact]
    public void Forward_has_the_signature_before_the_header_and_an_expanded_quote()
    {
        using JsonDocument document = Parse(Seed(DraftKind.Forward), Signature);

        Assert.Equal(["paragraph", "signature", "forwardHeader", "quote"], Types(document));
        JsonElement header = Nodes(document)[2].GetProperty("attrs");
        Assert.Equal("---------- Forwarded message ----------", header.GetProperty("title").GetString());
        JsonElement firstRow = header.GetProperty("rows")[0];
        Assert.Equal(["label", "value"], firstRow.EnumerateObject().Select(property => property.Name));
        Assert.Equal("From", firstRow.GetProperty("label").GetString());
        JsonElement quote = Nodes(document)[3].GetProperty("attrs");
        Assert.Equal("forward", quote.GetProperty("kind").GetString());
        Assert.False(quote.GetProperty("collapsed").GetBoolean());
    }

    [Fact]
    public void Forward_as_attachment_has_only_the_signature()
    {
        using JsonDocument document = Parse(Seed(DraftKind.ForwardAsAttachment), Signature);

        Assert.Equal(["paragraph", "signature"], Types(document));
    }

    [Fact]
    public void Resend_never_inserts_a_signature()
    {
        using JsonDocument document = Parse(Seed(DraftKind.Resend), Signature);

        Assert.Equal(["paragraph"], Types(document));
    }

    [Fact]
    public void Plain_text_reply_quotes_every_line_after_the_signature()
    {
        using JsonDocument document = Parse(Seed(DraftKind.Reply, DraftFormat.Plain), Signature);

        Assert.All(Nodes(document), node => Assert.Equal("paragraph", node.GetProperty("type").GetString()));
        Assert.Equal(
            [
                string.Empty,
                "-- ",
                "Me",
                "Example Inc.",
                string.Empty,
                "On 2026-03-04 09:30, Alice <alice@example.net> wrote:",
                "> Hello",
                ">> earlier",
                ">",
                "> Bye",
            ],
            Nodes(document).Select(Text));
    }

    [Fact]
    public void Plain_text_forward_lists_the_header_rows_and_the_original_text()
    {
        using JsonDocument document = Parse(Seed(DraftKind.Forward, DraftFormat.Plain, new QuoteSource(string.Empty, "Hello")), signature: null);

        Assert.Equal(
            [
                string.Empty,
                string.Empty,
                "---------- Forwarded message ----------",
                "From: Alice <alice@example.net>",
                "Date: 2026-03-04 09:30",
                "Subject: Quarterly report",
                "To: Me <me@example.com>",
                "Cc: carol@example.net",
                string.Empty,
                "Hello",
            ],
            Nodes(document).Select(Text));
    }

    [Fact]
    public void Plain_text_paragraphs_have_no_attributes_or_marks()
    {
        using JsonDocument document = Parse(Seed(DraftKind.Reply, DraftFormat.Plain), Signature);

        foreach (JsonElement paragraph in Nodes(document))
        {
            Assert.False(paragraph.TryGetProperty("attrs", out _));
            if (paragraph.TryGetProperty("content", out JsonElement inline))
            {
                JsonElement text = Assert.Single(inline.EnumerateArray());
                Assert.Equal(["type", "text"], text.EnumerateObject().Select(property => property.Name));
            }
        }
    }

    private static JsonDocument Parse(DraftSeed seed, SignatureContent? signature) => JsonDocument.Parse(InitialDocument.Create(seed, signature));

    private static JsonElement[] Nodes(JsonDocument document) => [.. document.RootElement.GetProperty("content").EnumerateArray()];

    private static string?[] Types(JsonDocument document) => [.. Nodes(document).Select(node => node.GetProperty("type").GetString())];

    private static string Text(JsonElement paragraph) =>
        paragraph.TryGetProperty("content", out JsonElement inline)
            ? string.Concat(inline.EnumerateArray().Select(node => node.GetProperty("text").GetString()))
            : string.Empty;

    private static void AssertAllowed(JsonElement node)
    {
        string type = node.GetProperty("type").GetString()!;
        Assert.True(AllowedAttributes.TryGetValue(type, out string[]? attributes), $"Node type '{type}' is not allowed.");
        foreach (JsonProperty property in node.EnumerateObject())
        {
            Assert.Contains(property.Name, (string[])["type", "attrs", "content", "text", "marks"]);
        }

        Assert.False(node.TryGetProperty("marks", out _));
        if (node.TryGetProperty("attrs", out JsonElement attrs))
        {
            Assert.All(attrs.EnumerateObject(), attribute => Assert.Contains(attribute.Name, attributes));
        }

        if (node.TryGetProperty("content", out JsonElement content))
        {
            Assert.All(content.EnumerateArray(), AssertAllowed);
        }
    }
}
