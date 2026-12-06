using System.Text.Json.Nodes;
using MailDesk.Core.Compose;
using MailDesk.Presentation.Ai.Proposals;

namespace MailDesk.Presentation.Tests.Ai.Proposals;

/// <summary>提案的純文字內文與收件者放進草稿的方式。</summary>
public sealed class AiProposalDraftsTests
{
    [Theory]
    [InlineData("", new string[0])]
    [InlineData("one", new[] { "one" })]
    [InlineData("one\r\ntwo\rthree\n", new[] { "one", "two", "three" })]
    [InlineData("a\n\nb", new[] { "a", "", "b" })]
    public void The_body_is_split_into_lines_like_a_mailto_body(string body, string[] lines) =>
        Assert.Equal(lines, AiProposalDrafts.Lines(body));

    [Fact]
    public void The_lead_paragraph_of_a_new_reply_is_replaced_and_the_rest_is_kept()
    {
        const string document = """{"type":"doc","content":[{"type":"paragraph"},{"type":"signature","attrs":{"id":"3","html":"<p>S</p>","text":"S"}}]}""";

        string? updated = AiProposalDrafts.WithLeadLines(document, ["Hello", "", "<b>not markup</b>"]);

        const string expected = """{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"Hello"}]},{"type":"paragraph"},{"type":"paragraph","content":[{"type":"text","text":"<b>not markup</b>"}]},{"type":"signature","attrs":{"id":"3","html":"<p>S</p>","text":"S"}}]}""";
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(updated!)), updated);
    }

    [Theory]
    [InlineData("""{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"typed"}]}]}""")]
    [InlineData("""{"type":"doc","content":[]}""")]
    [InlineData("""{"type":"doc","content":[{"type":"quote"}]}""")]
    [InlineData("not json")]
    public void A_document_that_already_has_content_is_left_alone(string document) =>
        Assert.Null(AiProposalDrafts.WithLeadLines(document, ["Hello"]));

    [Fact]
    public void Recipients_are_parsed_from_commas_and_semicolons_and_kept_as_addresses()
    {
        Assert.True(AiProposalDrafts.TryParseRecipients("Bob <bob@example.com>; a@example.org, A@example.org", out IReadOnlyList<string> addresses));
        Assert.Equal(["bob@example.com", "a@example.org"], addresses);
        Assert.True(AiProposalDrafts.TryParseRecipients("  ", out IReadOnlyList<string> none));
        Assert.Empty(none);
        Assert.False(AiProposalDrafts.TryParseRecipients("a@example.org, nobody", out _));
    }

    [Fact]
    public void A_new_draft_is_built_like_a_mailto_message()
    {
        MailtoMessage message = AiProposalDrafts.ToMailto(["Bob <bob@example.com>"], [], ["c@example.net"], "Subject", "Line\nNext");

        Assert.Equal(("Bob", "bob@example.com"), (message.To[0].DisplayName, message.To[0].Address));
        Assert.Equal("c@example.net", Assert.Single(message.Bcc).Address);
        Assert.Equal(["Line", "Next"], message.BodyLines);
        Assert.Throws<ArgumentException>(() => AiProposalDrafts.ToMailto(["a@example.com, b@example.com"], [], [], "S", "B"));
    }
}
