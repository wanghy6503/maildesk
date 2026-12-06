using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Tests.Ai;

/// <summary>提案的固定規則與記錄下來的提案的衍生屬性。</summary>
public sealed class AiProposalRulesTests
{
    private static readonly DraftParameters Draft = new(new AccountId(1), ["a@example.com"], [], [], "S", "B");

    [Theory]
    [InlineData(AiProposalKind.Archive, true)]
    [InlineData(AiProposalKind.Snooze, true)]
    [InlineData(AiProposalKind.Label, true)]
    [InlineData(AiProposalKind.CreateDraft, false)]
    [InlineData(AiProposalKind.CreateReplyDraft, false)]
    [InlineData(AiProposalKind.RequestSend, false)]
    public void Only_mail_operations_and_snoozing_are_organizing(AiProposalKind kind, bool organize) =>
        Assert.Equal(organize, AiProposalRules.IsOrganize(kind));

    [Fact]
    public void Parameters_fit_their_kind_exactly_as_a_request_requires()
    {
        Assert.True(AiProposalRules.Fits(AiProposalKind.Archive, NoProposalParameters.Instance));
        Assert.True(AiProposalRules.Fits(AiProposalKind.Move, new MoveParameters(new FolderId(3))));
        Assert.True(AiProposalRules.Fits(AiProposalKind.RequestSend, Draft));
        Assert.False(AiProposalRules.Fits(AiProposalKind.Archive, Draft));
        Assert.False(AiProposalRules.Fits(AiProposalKind.Label, new LabelParameters([], [])));
        Assert.False(AiProposalRules.Fits(AiProposalKind.CreateReplyDraft, Draft));
        Assert.Equal(TimeSpan.FromHours(24), AiProposalRules.Lifetime);
    }

    [Fact]
    public void A_proposal_is_open_only_while_pending_and_not_applying_and_only_organizing_ones_have_targets()
    {
        var origin = new AiProposalOrigin(AiClientKind.Mcp, "s", "Agent");
        var threads = new[] { new AiProposalThread(new ThreadId(5), "Bob", "Hi", null) };
        var archive = new AiProposal(new AiProposalId(1), origin, AiProposalKind.Archive, new AccountId(1), threads, NoProposalParameters.Instance, null, AiProposalStatus.Pending, DateTimeOffset.UnixEpoch);
        AiProposal reply = archive with { Kind = AiProposalKind.CreateReplyDraft, Parameters = new ReplyDraftParameters(new MessageId(9), false, "B") };

        Assert.True(archive.IsOpen);
        Assert.False((archive with { IsApplying = true }).IsOpen);
        Assert.False((archive with { Status = AiProposalStatus.Rejected }).IsOpen);
        Assert.Equal([new ThreadId(5)], archive.Targets);
        Assert.Equal(MailboxAccessLevel.Organize, archive.Level);
        Assert.Empty(reply.Targets);
        Assert.Equal(MailboxAccessLevel.Draft, reply.Level);
        Assert.False(reply.IsOrganize);
    }
}
