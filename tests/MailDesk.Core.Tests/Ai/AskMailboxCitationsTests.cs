using MailDesk.Core.Ai.Agent;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Tests.Ai;

/// <summary>回答中的引用：只認得工具使用的正規寫法，只有工具回傳過的識別碼才有效。</summary>
public sealed class AskMailboxCitationsTests
{
    private static readonly HashSet<ThreadId> Threads = [new(12)];
    private static readonly HashSet<MessageId> Messages = [new(345)];

    [Fact]
    public void Returned_identifiers_are_valid_and_others_are_not()
    {
        IReadOnlyList<AskMailboxCitation> found = AskMailboxCitations.Find("See t:12 and m:345, but not t:13 or m:346.", Threads, Messages);

        Assert.Equal(
            [("t:12", true), ("m:345", true), ("t:13", false), ("m:346", false)],
            found.Select(citation => (citation.Text, citation.IsValid)));
        Assert.Equal((4, 4), (found[0].Start, found[0].Length));
        Assert.Equal(new ThreadId(12), found[0].Thread);
        Assert.Null(found[0].Message);
        Assert.Equal(new MessageId(345), found[1].Message);
    }

    [Theory]
    [InlineData("at:12")]
    [InlineData("t:012")]
    [InlineData("t:0")]
    [InlineData("T:12")]
    [InlineData("x/t:12")]
    [InlineData("t:99999999999999999999")]
    [InlineData("p:12 a:12 f:12")]
    public void Text_that_is_not_a_canonical_thread_or_message_identifier_is_not_a_citation(string text) =>
        Assert.Empty(AskMailboxCitations.Find(text, Threads, Messages));

    [Fact]
    public void Brackets_and_attachment_suffixes_around_an_identifier_still_cite_it()
    {
        IReadOnlyList<AskMailboxCitation> found = AskMailboxCitations.Find("[t:12] (m:345/2)。t:12，", Threads, Messages);

        Assert.Equal(["t:12", "m:345", "t:12"], found.Select(citation => citation.Text));
        Assert.All(found, citation => Assert.True(citation.IsValid));
    }
}
