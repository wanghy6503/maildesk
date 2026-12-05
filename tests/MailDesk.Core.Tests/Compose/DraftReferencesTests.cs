using MailDesk.Core.Compose;
using static MailDesk.Core.Tests.Compose.ComposeFixtures;

namespace MailDesk.Core.Tests.Compose;

public sealed class DraftReferencesTests
{
    [Fact]
    public void References_are_the_source_references_followed_by_the_source_message_id()
    {
        DraftReferences result = DraftReferences.FromSource(Source(messageId: "<c@example.net>", references: ["<a@example.net>", "<b@example.net>"]));

        Assert.Equal("<c@example.net>", result.InReplyTo);
        Assert.Equal(["<a@example.net>", "<b@example.net>", "<c@example.net>"], result.References);
    }

    [Fact]
    public void More_than_fifty_references_keep_the_first_and_the_last_forty_nine()
    {
        string[] chain = [.. Enumerable.Range(1, 60).Select(index => $"<{index}@example.net>")];

        DraftReferences result = DraftReferences.FromSource(Source(messageId: "<61@example.net>", references: chain));

        Assert.Equal(50, result.References.Count);
        Assert.Equal("<1@example.net>", result.References[0]);
        Assert.Equal("<13@example.net>", result.References[1]);
        Assert.Equal("<61@example.net>", result.References[^1]);
    }

    [Fact]
    public void Exactly_fifty_references_are_kept_whole()
    {
        string[] chain = [.. Enumerable.Range(1, 49).Select(index => $"<{index}@example.net>")];

        DraftReferences result = DraftReferences.FromSource(Source(messageId: "<50@example.net>", references: chain));

        Assert.Equal([.. chain, "<50@example.net>"], result.References);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Source_without_a_message_id_has_no_in_reply_to_and_keeps_its_references(string? messageId)
    {
        DraftReferences result = DraftReferences.FromSource(Source(messageId: messageId, references: ["<a@example.net>"]));

        Assert.Null(result.InReplyTo);
        Assert.Equal(["<a@example.net>"], result.References);
    }
}
