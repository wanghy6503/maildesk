using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Tests.Ai;

public sealed class MailboxToolIdsTests
{
    [Fact]
    public void Every_kind_of_identifier_round_trips()
    {
        Assert.Equal("t:12", MailboxToolIds.Format(new ThreadId(12)));
        Assert.Equal("m:4398046511104", MailboxToolIds.Format(new MessageId(4398046511104)));
        Assert.Equal("a:1", MailboxToolIds.Format(new AccountId(1)));
        Assert.Equal("f:7", MailboxToolIds.Format(new FolderId(7)));
        Assert.Equal("p:3", MailboxToolIds.Format(new AiProposalId(3)));
        Assert.Equal("m:5/2", MailboxToolIds.Format(new MailboxAttachmentId(new MessageId(5), 2)));

        Assert.True(MailboxToolIds.TryParseThread("t:12", out ThreadId thread));
        Assert.Equal(new ThreadId(12), thread);
        Assert.True(MailboxToolIds.TryParseMessage("m:9223372036854775807", out MessageId message));
        Assert.Equal(new MessageId(long.MaxValue), message);
        Assert.True(MailboxToolIds.TryParseAccount("a:1", out AccountId account));
        Assert.Equal(new AccountId(1), account);
        Assert.True(MailboxToolIds.TryParseFolder("f:7", out FolderId folder));
        Assert.Equal(new FolderId(7), folder);
        Assert.True(MailboxToolIds.TryParseProposal("p:3", out AiProposalId proposal));
        Assert.Equal(new AiProposalId(3), proposal);
        Assert.True(MailboxToolIds.TryParseAttachment("m:5/2", out MailboxAttachmentId attachment));
        Assert.Equal(new MailboxAttachmentId(new MessageId(5), 2), attachment);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("t:")]
    [InlineData("t:0")]
    [InlineData("t:012")]
    [InlineData("T:12")]
    [InlineData("t: 12")]
    [InlineData("t:12 ")]
    [InlineData(" t:12")]
    [InlineData("t:+12")]
    [InlineData("t:-12")]
    [InlineData("t:1.5")]
    [InlineData("t:1e3")]
    [InlineData("t:9223372036854775808")]
    [InlineData("t:12345678901234567890")]
    [InlineData("m:12")]
    [InlineData("12")]
    [InlineData("t:12/1")]
    public void Malformed_thread_identifiers_are_rejected(string? text) =>
        Assert.False(MailboxToolIds.TryParseThread(text, out _));

    [Fact]
    public void Digits_outside_ascii_are_rejected()
    {
        string fullwidth = "t:" + (char)0xFF11 + (char)0xFF12;
        string arabicIndic = "t:" + (char)0x0661;

        Assert.False(MailboxToolIds.TryParseThread(fullwidth, out _));
        Assert.False(MailboxToolIds.TryParseThread(arabicIndic, out _));
    }

    [Theory]
    [InlineData("m:5")]
    [InlineData("m:5/")]
    [InlineData("m:5/0")]
    [InlineData("m:5/01")]
    [InlineData("m:5/1/2")]
    [InlineData("m:5/2147483648")]
    [InlineData("m:0/1")]
    [InlineData("t:5/1")]
    [InlineData("/1")]
    public void Malformed_attachment_identifiers_are_rejected(string text) =>
        Assert.False(MailboxToolIds.TryParseAttachment(text, out _));

    [Fact]
    public void An_identifier_of_another_kind_is_rejected()
    {
        Assert.False(MailboxToolIds.TryParseMessage("t:1", out _));
        Assert.False(MailboxToolIds.TryParseAccount("f:1", out _));
        Assert.False(MailboxToolIds.TryParseFolder("a:1", out _));
        Assert.False(MailboxToolIds.TryParseProposal("m:1", out _));
    }
}
