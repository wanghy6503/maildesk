using Dapper;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Ai.Proposals;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Ai.Access;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Ai.Proposals;

/// <summary>
/// 提案的保存：記錄與快照、只記錄不執行、狀態只向前（同一個提案只能採用一次，拒絕、過期與失敗的不能再採用）、
/// 參數的取代、過期與重新啟動、帳號移除與清理。
/// </summary>
public sealed class AiProposalStoreTests : IDisposable
{
    private static readonly AiProposalOrigin Assistant = new(AiClientKind.Assistant, "chat-1", "Assistant");
    private static readonly AiProposalOrigin Agent = new(AiClientKind.Mcp, "mcp-1", "Agent");

    private readonly MailboxAccessFixture _fixture = new();
    private readonly AiProposalStore _store;

    public AiProposalStoreTests() =>
        _store = new AiProposalStore(_fixture.Storage, _fixture.Storage, _fixture.Time, NullLogger<AiProposalStore>.Instance);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Submitting_records_a_pending_proposal_with_snapshots_of_its_threads()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage first = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("Quarterly report") { From = new("Bob Lee", "bob@example.com"), Minute = 5 });
        StoredMessage second = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("Lunch") { From = new(null, "carol@example.org"), Minute = 9 });
        var submitted = new List<AiProposal>();
        var changed = new List<AiProposalId>();
        _store.Submitted += (_, e) => submitted.Add(e.Proposal);
        _store.Changed += (_, e) => changed.AddRange(e.Proposals);

        AiProposalId id = await _store.SubmitAsync(
            new AiProposalRequest(Assistant, AiProposalKind.Archive, [first.Thread, second.Thread, first.Thread], NoProposalParameters.Instance, "Both are done."),
            Token);

        AiProposal proposal = (await _store.GetAsync(id, Token))!;
        Assert.Equal(AiProposalStatus.Pending, proposal.Status);
        Assert.True(proposal.IsOpen);
        Assert.Equal(account.Id, proposal.Account);
        Assert.Equal(Assistant, proposal.Origin);
        Assert.Equal("Both are done.", proposal.Explanation);
        Assert.Equal(MailboxAccessFixture.Start, proposal.CreatedAt);
        Assert.Equal(
            [
                new AiProposalThread(first.Thread, "Bob Lee", "Quarterly report", MailboxAccessFixture.Start.AddMinutes(5)),
                new AiProposalThread(second.Thread, "carol@example.org", "Lunch", MailboxAccessFixture.Start.AddMinutes(9)),
            ],
            proposal.Threads);
        Assert.Equal([first.Thread, second.Thread], proposal.Targets);
        Assert.Equal(id, Assert.Single(submitted).Id);
        Assert.Equal([id], changed);
        Assert.Equal(AiProposalStatus.Pending, await _store.GetStatusAsync(id, Assistant, Token));
        Assert.Null(await _store.GetStatusAsync(id, Assistant with { SessionId = "chat-2" }, Token));
        Assert.Null(await _store.GetStatusAsync(id, Agent with { SessionId = "chat-1" }, Token));
        Assert.Null(await _store.GetStatusAsync(new AiProposalId(id.Value + 1), Assistant, Token));
    }

    [Fact]
    public async Task Organizing_threads_of_two_accounts_or_a_missing_thread_records_nothing()
    {
        ImapAccount work = await _fixture.ImapAccountAsync();
        ImapAccount home = await _fixture.ImapAccountAsync("home@example.net", "Home");
        StoredMessage a = await _fixture.DeliverAsync(work.Id, work.Inbox, new TestMail("A"));
        StoredMessage b = await _fixture.DeliverAsync(home.Id, home.Inbox, new TestMail("B"));

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await _store.SubmitAsync(new AiProposalRequest(Agent, AiProposalKind.MarkRead, [a.Thread, b.Thread], NoProposalParameters.Instance, null), Token));
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await _store.SubmitAsync(new AiProposalRequest(Agent, AiProposalKind.MarkRead, [a.Thread, new ThreadId(9999)], NoProposalParameters.Instance, null), Token));

        Assert.Empty(await _store.ListOpenAsync(Token));
    }

    [Fact]
    public async Task Draft_and_reply_proposals_keep_their_parameters_and_the_replied_thread()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage mail = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("Question") { From = new("Dana", "dana@example.com"), Minute = 3 });
        var draft = new DraftParameters(account.Id, ["x@example.com"], ["y@example.org"], [], "Hello", "Line one\nLine two");
        var reply = new ReplyDraftParameters(mail.Id, ReplyAll: true, "Thanks!");

        AiProposalId sendId = await _store.SubmitAsync(new AiProposalRequest(Agent, AiProposalKind.RequestSend, [], draft, null), Token);
        AiProposalId replyId = await _store.SubmitAsync(new AiProposalRequest(Agent, AiProposalKind.CreateReplyDraft, [], reply, null), Token);

        AiProposal send = (await _store.GetAsync(sendId, Token))!;
        Assert.Equal(account.Id, send.Account);
        Assert.Empty(send.Threads);
        DraftParameters stored = Assert.IsType<DraftParameters>(send.Parameters);
        Assert.Equal((draft.Account, draft.Subject, draft.Body), (stored.Account, stored.Subject, stored.Body));
        Assert.Equal(["x@example.com"], stored.To);
        Assert.Equal(["y@example.org"], stored.Cc);
        Assert.Empty(stored.Bcc);

        AiProposal replied = (await _store.GetAsync(replyId, Token))!;
        Assert.Equal(reply, replied.Parameters);
        Assert.Equal(account.Id, replied.Account);
        Assert.Equal(new AiProposalThread(mail.Thread, "Dana", "Question", MailboxAccessFixture.Start.AddMinutes(3)), Assert.Single(replied.Threads));
        Assert.Empty(replied.Targets);
        Assert.Equal(mail.Thread, await _store.FindThreadOfMessageAsync(mail.Id, Token));
        Assert.Null(await _store.FindThreadOfMessageAsync(new MessageId(424242), Token));
    }

    [Fact]
    public async Task A_claimed_proposal_cannot_be_claimed_rejected_or_completed_again()
    {
        AiProposalId id = await ArchiveProposalAsync();

        AiProposal claimed = (await _store.BeginApplyAsync(id, NoProposalParameters.Instance, Token))!;

        Assert.True(claimed.IsApplying);
        Assert.False(claimed.IsOpen);
        Assert.Equal(MailboxAccessFixture.Start, claimed.DecidedAt);
        Assert.Null(await _store.BeginApplyAsync(id, NoProposalParameters.Instance, Token));
        Assert.False(await _store.RejectAsync(id, Token));
        Assert.Equal(AiProposalStatus.Pending, await _store.GetStatusAsync(id, Assistant, Token));

        Assert.True(await _store.CompleteAsync(id, new AiProposalResult([7, 8], null), Token));

        AiProposal done = (await _store.GetAsync(id, Token))!;
        Assert.Equal(AiProposalStatus.Accepted, done.Status);
        Assert.False(done.IsApplying);
        Assert.Equal([7L, 8L], done.Result!.Batches);
        Assert.False(await _store.CompleteAsync(id, AiProposalResult.None, Token));
        Assert.False(await _store.FailAsync(id, AiProposalFailure.Error, Token));
        Assert.Null(await _store.BeginApplyAsync(id, NoProposalParameters.Instance, Token));
    }

    [Fact]
    public async Task Rejected_expired_and_failed_proposals_cannot_be_applied()
    {
        AiProposalId rejected = await ArchiveProposalAsync();
        AiProposalId failed = await ArchiveProposalAsync();
        AiProposalId expired = await ArchiveProposalAsync();

        Assert.True(await _store.RejectAsync(rejected, Token));
        Assert.NotNull(await _store.BeginApplyAsync(failed, NoProposalParameters.Instance, Token));
        Assert.True(await _store.FailAsync(failed, AiProposalFailure.NotAllowed, Token));
        _fixture.Clock.Advance(AiProposalRules.Lifetime);
        Assert.Equal(1, await _store.ExpireAsync(Token));

        foreach (AiProposalId id in new[] { rejected, failed, expired })
        {
            Assert.Null(await _store.BeginApplyAsync(id, NoProposalParameters.Instance, Token));
            Assert.False(await _store.RejectAsync(id, Token));
        }

        Assert.Equal(AiProposalStatus.Rejected, (await _store.GetAsync(rejected, Token))!.Status);
        AiProposal failure = (await _store.GetAsync(failed, Token))!;
        Assert.Equal((AiProposalStatus.Failed, AiProposalFailure.NotAllowed), (failure.Status, failure.Failure));
        Assert.Equal(AiProposalStatus.Expired, (await _store.GetAsync(expired, Token))!.Status);
        Assert.Equal([expired, failed, rejected], (await _store.ListRecentAsync(10, Token)).Select(p => p.Id));
    }

    [Fact]
    public async Task Applying_replaces_the_parameters_with_the_ones_the_user_confirmed()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        FolderId projects = await _fixture.CollectionAsync(account.Id, "Projects");
        FolderId receipts = await _fixture.CollectionAsync(account.Id, "Receipts");
        StoredMessage mail = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("Invoice"));
        AiProposalId move = await _store.SubmitAsync(new AiProposalRequest(Assistant, AiProposalKind.Move, [mail.Thread], new MoveParameters(projects), null), Token);
        AiProposalId draft = await _store.SubmitAsync(
            new AiProposalRequest(Assistant, AiProposalKind.CreateDraft, [], new DraftParameters(account.Id, [], [], [], "S", "B"), null),
            Token);

        await Assert.ThrowsAsync<ArgumentException>(() => _store.BeginApplyAsync(move, NoProposalParameters.Instance, Token));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _store.BeginApplyAsync(draft, new DraftParameters(new AccountId(account.Id.Value + 1), [], [], [], "S", "B"), Token));
        Assert.True((await _store.GetAsync(move, Token))!.IsOpen);

        AiProposal claimed = (await _store.BeginApplyAsync(move, new MoveParameters(receipts), Token))!;

        Assert.Equal(new MoveParameters(receipts), claimed.Parameters);
        Assert.Equal(new MoveParameters(receipts), (await _store.GetAsync(move, Token))!.Parameters);
    }

    [Fact]
    public async Task A_pending_proposal_expires_twenty_four_hours_after_it_was_created()
    {
        AiProposalId id = await ArchiveProposalAsync();
        var changed = new List<AiProposalId>();
        _store.Changed += (_, e) => changed.AddRange(e.Proposals);

        _fixture.Clock.Advance(AiProposalRules.Lifetime - TimeSpan.FromSeconds(1));
        Assert.Single(await _store.ListOpenAsync(Token));
        Assert.Equal(0, await _store.ExpireAsync(Token));

        _fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty(await _store.ListOpenAsync(Token));
        Assert.Null(await _store.BeginApplyAsync(id, NoProposalParameters.Instance, Token));

        AiProposal expired = (await _store.GetAsync(id, Token))!;
        Assert.Equal(AiProposalStatus.Expired, expired.Status);
        Assert.Equal(_fixture.Time.GetUtcNow(), expired.DecidedAt);
        Assert.Equal([id], changed);
        Assert.Equal(AiProposalStatus.Expired, await _store.GetStatusAsync(id, Assistant, Token));
    }

    [Fact]
    public async Task Restarting_expires_assistant_proposals_and_fails_interrupted_ones_but_keeps_external_ones()
    {
        AiProposalId assistant = await ArchiveProposalAsync(Assistant);
        AiProposalId agent = await ArchiveProposalAsync(Agent);
        AiProposalId interrupted = await ArchiveProposalAsync(Agent);
        Assert.NotNull(await _store.BeginApplyAsync(interrupted, NoProposalParameters.Instance, Token));

        Assert.Equal(2, await _store.RecoverAfterRestartAsync(Token));

        Assert.Equal(AiProposalStatus.Expired, (await _store.GetAsync(assistant, Token))!.Status);
        AiProposal failed = (await _store.GetAsync(interrupted, Token))!;
        Assert.Equal((AiProposalStatus.Failed, AiProposalFailure.Interrupted), (failed.Status, failed.Failure));
        Assert.Equal([agent], (await _store.ListOpenAsync(Token)).Select(p => p.Id));
    }

    [Fact]
    public async Task Removing_the_account_deletes_its_proposals_and_their_snapshots()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage mail = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("Bye"));
        AiProposalId id = await _store.SubmitAsync(new AiProposalRequest(Agent, AiProposalKind.Star, [mail.Thread], NoProposalParameters.Instance, null), Token);

        await _fixture.WriteAsync(t => _fixture.Store.DeleteAccount(t, account.Id));

        Assert.Null(await _store.GetAsync(id, Token));
        Assert.Equal(0, _fixture.Storage.Connection.ExecuteScalar<long>("SELECT count(*) FROM ai_proposal_thread"));
    }

    [Fact]
    public async Task Decided_proposals_are_cleaned_after_seven_days_while_open_ones_stay()
    {
        AiProposalId old = await ArchiveProposalAsync(Agent);
        Assert.True(await _store.RejectAsync(old, Token));
        _fixture.Clock.Advance(TimeSpan.FromDays(AiProposalStore.RetentionDays) + TimeSpan.FromMinutes(1));

        AiProposalId fresh = await ArchiveProposalAsync(Agent);

        Assert.Null(await _store.GetAsync(old, Token));
        Assert.True((await _store.GetAsync(fresh, Token))!.IsOpen);
    }

    [Fact]
    public async Task Long_origin_names_and_explanations_are_truncated_to_the_stored_limits()
    {
        string session = new('s', 300);
        var origin = new AiProposalOrigin(AiClientKind.Mcp, session, new string('n', 300));
        AiProposalId id = await ArchiveProposalAsync(origin, explanation: new string('e', 2500));

        AiProposal proposal = (await _store.GetAsync(id, Token))!;

        Assert.Equal(AiProposalStore.MaxOriginLength, proposal.Origin.SessionId.Length);
        Assert.Equal(AiProposalStore.MaxOriginLength, proposal.Origin.DisplayName.Length);
        Assert.Equal(AiProposalStore.MaxExplanationLength, proposal.Explanation!.Length);
        Assert.Equal(AiProposalStatus.Pending, await _store.GetStatusAsync(id, origin, Token));
    }

    private async Task<AiProposalId> ArchiveProposalAsync(AiProposalOrigin? origin = null, string? explanation = null)
    {
        ImapAccount account = await _fixture.ImapAccountAsync($"u{Guid.NewGuid():N}@example.com");
        StoredMessage mail = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("Subject"));
        return await _store.SubmitAsync(
            new AiProposalRequest(origin ?? Assistant, AiProposalKind.Archive, [mail.Thread], NoProposalParameters.Instance, explanation),
            Token);
    }
}
