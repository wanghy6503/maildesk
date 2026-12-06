using System.Reflection;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sending;
using MailDesk.Core.Sending.Freezing;
using MailDesk.Presentation.Ai.Proposals;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Operations;

namespace MailDesk.Presentation.Tests.Ai.Proposals;

/// <summary>
/// 提案的執行者：沒有旁路（建立提案不執行任何東西，只有確認與「記住」會執行）、同一個提案只執行一次、執行前再次檢查存取政策、
/// 整理類與使用者自己的操作一樣可以復原、草稿類只建立並開啟草稿、寄送要求沒有任何寄出的路徑。
/// </summary>
public sealed class AiProposalExecutorTests
{
    private readonly ProposalHarness _harness = new();

    private static CancellationToken Token => ProposalHarness.Token;

    [Fact]
    public async Task Submitting_proposals_through_the_sink_performs_nothing_even_with_the_list_and_notices_listening()
    {
        using var autoApply = new AiProposalAutoApply(_harness.Store, _harness.Executor, new InlineSynchronizationContext(), _harness.Failures.Add);
        using var notice = new AiProposalNotice(_harness.Store, new NotificationBarService(new RecordingAnnouncer()), new InlineSynchronizationContext(), () => Task.CompletedTask, _harness.Failures.Add);

        await _harness.SubmitAsync(AiProposalKind.Archive, [1, 2]);
        await _harness.SubmitAsync(AiProposalKind.Snooze, [3], new SnoozeParameters(FixedTimeProvider.Thursday.AddDays(1)), ProposalHarness.Agent);
        await _harness.SubmitAsync(AiProposalKind.CreateDraft, [], ProposalHarness.Draft("a@example.com"));
        await _harness.SubmitAsync(AiProposalKind.RequestSend, [], ProposalHarness.Draft("a@example.com"), ProposalHarness.Agent);
        await autoApply.Current;
        await notice.Current;

        Assert.Equal(0, _harness.SideEffects);
        Assert.Empty(_harness.Policy.Checks);
        Assert.All(await _harness.Store.ListOpenAsync(Token), proposal => Assert.True(proposal.IsOpen));
        Assert.Empty(_harness.Failures);
    }

    [Fact]
    public void The_executor_needs_no_sending_or_freezing_service()
    {
        Type[] forbidden = [typeof(ISubmissionCommands), typeof(ISendFreezer), typeof(ISentCopyCommands), typeof(IComposeSendHandler)];

        IEnumerable<Type> used = typeof(AiProposalExecutionServices).GetProperties().Select(property => property.PropertyType)
            .Concat(typeof(AiProposalExecutor).GetFields(BindingFlags.Instance | BindingFlags.NonPublic).Select(field => field.FieldType));

        Assert.DoesNotContain(used, type => forbidden.Contains(type));
    }

    [Fact]
    public async Task Accepting_an_archive_performs_it_as_the_user_in_the_accounts_all_mail_view_and_it_can_be_undone()
    {
        AiProposalId id = await _harness.SubmitAsync(AiProposalKind.Archive, [1, 2], explanation: "Done");

        AiProposalApplyResult result = await _harness.Executor.AcceptAsync(id, new AiProposalDecision(NoProposalParameters.Instance), Token);

        Assert.Equal(AiProposalApplyStatus.Applied, result.Status);
        (MailAction action, MailboxView view, IReadOnlyList<ThreadId> threads, OperationSource source) = Assert.Single(_harness.Operations.Calls);
        Assert.Equal(MailActionKind.Archive, action.Kind);
        Assert.Equal(new MailboxView(MailboxViewKind.AllMail, Ops.Work), view);
        Assert.Equal(Ops.Ids(1, 2), threads);
        Assert.Equal(OperationSource.User, source);
        Assert.Single(_harness.Undo.Pushed);
        Assert.Equal((AiClientKind.Assistant, MailboxAccessLevel.Organize), (_harness.Policy.Checks[0].Client, _harness.Policy.Checks[0].Level));
        Assert.Equal(Ops.Ids(1, 2), _harness.Policy.Checks[0].Threads);
        AiProposal done = result.Proposal!;
        Assert.Equal(AiProposalStatus.Accepted, done.Status);
        Assert.Equal([1L], done.Result!.Batches);

        Toast toast = _harness.Toasts.CurrentToast!;
        Assert.NotNull(toast.Action);
        await _harness.Toasts.InvokeActionAsync();
        Assert.Equal([1L], _harness.Undo.Undone.Select(batch => batch!.Value));
    }

    [Fact]
    public async Task A_move_goes_to_a_folder_or_a_label_as_the_destination_is()
    {
        AiProposalId toFolder = await _harness.SubmitAsync(AiProposalKind.Move, [1], new MoveParameters(Ops.Projects));
        AiProposalId toLabel = await _harness.SubmitAsync(AiProposalKind.Move, [40], new MoveParameters(Ops.Travel));

        await _harness.Executor.AcceptAsync(toFolder, new AiProposalDecision(new MoveParameters(Ops.Receipts)), Token);
        await _harness.Executor.AcceptAsync(toLabel, new AiProposalDecision(new MoveParameters(Ops.Travel)), Token);

        Assert.Equal(
            [(MailActionKind.MoveToFolder, (FolderId?)Ops.Receipts, Ops.Work), (MailActionKind.MoveToLabel, Ops.Travel, Ops.Personal)],
            _harness.Operations.Calls.Select(call => (call.Action.Kind, call.Action.Target, call.View.Account!.Value)));
        Assert.Equal(new MoveParameters(Ops.Receipts), (await _harness.GetAsync(toFolder))!.Parameters);
    }

    [Fact]
    public async Task A_label_proposal_adds_and_removes_each_label_and_one_undo_reverts_every_batch()
    {
        AiProposalId id = await _harness.SubmitAsync(AiProposalKind.Label, [40, 41], new LabelParameters([Ops.Travel], [Ops.News]));

        AiProposalApplyResult result = await _harness.Executor.AcceptAsync(id, new AiProposalDecision(new LabelParameters([Ops.Travel], [Ops.News])), Token);

        Assert.Equal(
            [(MailActionKind.AddLabel, (FolderId?)Ops.Travel), (MailActionKind.RemoveLabel, Ops.News)],
            _harness.Operations.Calls.Select(call => (call.Action.Kind, call.Action.Target)));
        Assert.Equal([1L, 2L], result.Proposal!.Result!.Batches);
        await _harness.Toasts.InvokeActionAsync();
        Assert.Equal([2L, 1L], _harness.Undo.Undone.Select(batch => batch!.Value));
    }

    [Fact]
    public async Task A_snooze_uses_the_snooze_service_and_its_notice_can_undo_it()
    {
        DateTimeOffset until = FixedTimeProvider.Thursday.AddDays(2);
        AiProposalId id = await _harness.SubmitAsync(AiProposalKind.Snooze, [5, 6], new SnoozeParameters(until));

        AiProposalApplyResult result = await _harness.Executor.AcceptAsync(id, new AiProposalDecision(new SnoozeParameters(until)), Token);

        Assert.Equal(AiProposalApplyStatus.Applied, result.Status);
        (IReadOnlyList<ThreadId> snoozed, DateTimeOffset wakeAt) = Assert.Single(_harness.Snooze.Snoozed);
        Assert.Equal(Ops.Ids(5, 6), snoozed);
        Assert.Equal(until, wakeAt);
        Assert.Empty(_harness.Operations.Calls);
        await _harness.Toasts.InvokeActionAsync();
        Assert.Single(_harness.Snooze.Undone);
    }

    [Fact]
    public async Task Accepting_the_same_proposal_twice_at_once_performs_it_once()
    {
        AiProposalId id = await _harness.SubmitAsync(AiProposalKind.MarkRead, [1]);
        _harness.Store.ReadGate = new TaskCompletionSource();

        Task<AiProposalApplyResult> first = _harness.Executor.AcceptAsync(id, new AiProposalDecision(NoProposalParameters.Instance), Token);
        Task<AiProposalApplyResult> second = _harness.Executor.AcceptAsync(id, new AiProposalDecision(NoProposalParameters.Instance), Token);
        _harness.Store.ReadGate.SetResult();
        AiProposalApplyResult[] results = await Task.WhenAll(first, second);

        Assert.Single(_harness.Operations.Calls);
        Assert.Single(results, result => result.Status == AiProposalApplyStatus.Applied);
        Assert.Single(results, result => result.Status == AiProposalApplyStatus.Unavailable);
    }

    [Fact]
    public async Task Rejected_expired_and_failed_proposals_cannot_be_accepted()
    {
        AiProposalId rejected = await _harness.SubmitAsync(AiProposalKind.Star, [1]);
        AiProposalId failed = await _harness.SubmitAsync(AiProposalKind.Star, [2]);
        Assert.True(await _harness.Executor.RejectAsync(rejected, Token));
        _harness.Policy.DeniedThreads.Add(new ThreadId(2));
        Assert.Equal(AiProposalApplyStatus.Failed, (await _harness.Executor.AcceptAsync(failed, new AiProposalDecision(NoProposalParameters.Instance), Token)).Status);
        AiProposalId expired = await _harness.SubmitAsync(AiProposalKind.Star, [3]);
        _harness.Time.Now += AiProposalRules.Lifetime;
        _harness.Policy.DeniedThreads.Clear();

        foreach (AiProposalId id in new[] { rejected, failed, expired })
        {
            Assert.Equal(AiProposalApplyStatus.Unavailable, (await _harness.Executor.AcceptAsync(id, new AiProposalDecision(NoProposalParameters.Instance), Token)).Status);
            Assert.False(await _harness.Executor.RejectAsync(id, Token));
        }

        Assert.Equal(0, _harness.SideEffects);
        Assert.Equal(AiProposalStatus.Expired, (await _harness.GetAsync(expired))!.Status);
    }

    [Fact]
    public async Task When_access_is_withdrawn_or_a_thread_moves_to_an_excluded_folder_the_proposal_fails_without_any_call()
    {
        AiProposalId withdrawn = await _harness.SubmitAsync(AiProposalKind.Archive, [1, 2]);
        AiProposalId excluded = await _harness.SubmitAsync(AiProposalKind.Archive, [3, 4]);
        AiProposalId draft = await _harness.SubmitAsync(AiProposalKind.CreateDraft, [], ProposalHarness.Draft("a@example.com"));

        _harness.Policy.AllowsEverything = false;
        AiProposalApplyResult first = await _harness.Executor.AcceptAsync(withdrawn, new AiProposalDecision(NoProposalParameters.Instance), Token);
        AiProposalApplyResult third = await _harness.Executor.AcceptAsync(draft, new AiProposalDecision(ProposalHarness.Draft("a@example.com")), Token);
        _harness.Policy.AllowsEverything = true;
        _harness.Policy.DeniedThreads.Add(new ThreadId(4));
        AiProposalApplyResult second = await _harness.Executor.AcceptAsync(excluded, new AiProposalDecision(NoProposalParameters.Instance), Token);

        Assert.All(new[] { first, second, third }, result =>
        {
            Assert.Equal(AiProposalApplyStatus.Failed, result.Status);
            Assert.Equal(AiProposalFailure.NotAllowed, result.Failure);
            Assert.Equal(AiProposalStatus.Failed, result.Proposal!.Status);
        });
        Assert.Equal(0, _harness.SideEffects);
        Assert.Equal(MailboxAccessLevel.Draft, _harness.Policy.Checks.Single(check => check.Account is not null).Level);
    }

    [Fact]
    public async Task A_draft_proposal_creates_a_new_message_the_way_mailto_does_and_opens_it_without_sending()
    {
        AiProposalId id = await _harness.SubmitAsync(AiProposalKind.CreateDraft, [], ProposalHarness.Draft("a@example.com"));

        AiProposalApplyResult result = await _harness.Executor.AcceptAsync(id, new AiProposalDecision(ProposalHarness.Draft("Bob <bob@example.com>", "c@example.net")), Token);

        DraftCreateRequest request = Assert.Single(_harness.Drafts.Created);
        Assert.Equal((DraftKind.New, (AccountId?)Ops.Work, (MessageId?)null), (request.Kind, request.ViewAccount, request.Source));
        MailtoMessage mailto = request.Mailto!;
        Assert.Equal(["bob@example.com", "c@example.net"], mailto.To.Select(address => address.Address));
        Assert.Equal("Bob", mailto.To[0].DisplayName);
        Assert.Equal(["cc@example.org"], mailto.Cc.Select(address => address.Address));
        Assert.Equal("Hello", mailto.Subject);
        Assert.Equal(["First line", "Second line"], mailto.BodyLines);
        (DraftId draft, ComposeOpenOptions? options) = Assert.Single(_harness.Compose.Opened);
        Assert.Equal(new ComposeOpenOptions { SaveWhenLoaded = true }, options);
        Assert.Equal(draft, result.Proposal!.Result!.Draft);
        Assert.Equal(new[] { "create", "openWithOptions" }, _harness.Drafts.Calls.Concat(_harness.Compose.Calls));
        Assert.Empty(_harness.Operations.Calls);
    }

    [Fact]
    public async Task A_send_request_only_creates_and_opens_the_draft_with_send_focused()
    {
        AiProposalId id = await _harness.SubmitAsync(AiProposalKind.RequestSend, [], ProposalHarness.Draft("a@example.com"), ProposalHarness.Agent);

        AiProposalApplyResult result = await _harness.Executor.AcceptAsync(id, new AiProposalDecision(ProposalHarness.Draft("a@example.com")), Token);

        Assert.Equal(AiProposalApplyStatus.Applied, result.Status);
        Assert.Equal(new ComposeOpenOptions { FocusSend = true, SaveWhenLoaded = true }, Assert.Single(_harness.Compose.Opened).Options);
        Assert.Equal(["create"], _harness.Drafts.Calls);
        Assert.Equal(MailboxAccessLevel.Send, Assert.Single(_harness.Policy.Checks).Level);
    }

    [Fact]
    public async Task A_send_request_without_recipients_is_not_applied()
    {
        AiProposalId id = await _harness.SubmitAsync(AiProposalKind.RequestSend, [], ProposalHarness.Draft("a@example.com"));

        AiProposalApplyResult result = await _harness.Executor.AcceptAsync(id, new AiProposalDecision(ProposalHarness.Draft()), Token);

        Assert.Equal((AiProposalApplyStatus.Invalid, "Invalid.NoRecipient"), (result.Status, result.Problem));
        Assert.True((await _harness.GetAsync(id))!.IsOpen);
        Assert.Equal(0, _harness.SideEffects);
    }

    [Fact]
    public async Task Choosing_an_alias_saves_it_into_the_draft_before_opening()
    {
        AiProposalId id = await _harness.SubmitAsync(AiProposalKind.CreateDraft, [], ProposalHarness.Draft("a@example.com"));

        await _harness.Executor.AcceptAsync(id, new AiProposalDecision(ProposalHarness.Draft("a@example.com")) { Identity = ProposalHarness.WorkAlias.Id }, Token);

        DraftSaveRequest saved = Assert.Single(_harness.Drafts.Saved);
        Assert.Equal((ProposalHarness.WorkAlias.Id, false), (saved.Identity!.Value, saved.UserModified));
        Assert.Equal(["create", "save"], _harness.Drafts.Calls);
    }

    [Fact]
    public async Task An_identity_of_another_account_is_refused()
    {
        AiProposalId id = await _harness.SubmitAsync(AiProposalKind.CreateDraft, [], ProposalHarness.Draft("a@example.com"));

        AiProposalApplyResult result = await _harness.Executor.AcceptAsync(
            id,
            new AiProposalDecision(ProposalHarness.Draft("a@example.com")) { Identity = ProposalHarness.PersonalIdentity.Id },
            Token);

        Assert.Equal((AiProposalApplyStatus.Invalid, "Invalid.Identity"), (result.Status, result.Problem));
        Assert.Equal(0, _harness.SideEffects);
    }

    [Fact]
    public async Task A_reply_draft_puts_the_body_in_place_of_the_empty_lead_paragraph_and_opens_it()
    {
        var message = new MessageId(77);
        _harness.Store.MessageThreads[message] = new ThreadId(7);
        AiProposalId id = await _harness.SubmitAsync(AiProposalKind.CreateReplyDraft, [], new ReplyDraftParameters(message, false, "Thanks!\n\nSee you"));

        AiProposalApplyResult result = await _harness.Executor.AcceptAsync(id, new AiProposalDecision(new ReplyDraftParameters(message, true, "Thanks!\n\nSee you")), Token);

        Assert.Equal(AiProposalApplyStatus.Applied, result.Status);
        Assert.Equal(Ops.Ids(7), Assert.Single(_harness.Policy.Checks).Threads);
        DraftCreateRequest request = Assert.Single(_harness.Drafts.Created);
        Assert.Equal((DraftKind.ReplyAll, (MessageId?)message), (request.Kind, request.Source));
        DraftSaveRequest saved = Assert.Single(_harness.Drafts.Saved);
        Assert.False(saved.UserModified);
        Assert.StartsWith(
            """{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"Thanks!"}]},{"type":"paragraph"},{"type":"paragraph","content":[{"type":"text","text":"See you"}]},{"type":"quote""",
            saved.Document,
            StringComparison.Ordinal);
        Assert.Equal(new ComposeOpenOptions { SaveWhenLoaded = true }, Assert.Single(_harness.Compose.Opened).Options);
    }

    [Fact]
    public async Task A_reply_draft_for_a_message_with_a_reply_in_progress_creates_nothing()
    {
        var message = new MessageId(77);
        _harness.Store.MessageThreads[message] = new ThreadId(7);
        _harness.Drafts.ExistingReply = new DraftId(9);
        AiProposalId id = await _harness.SubmitAsync(AiProposalKind.CreateReplyDraft, [], new ReplyDraftParameters(message, false, "Hi"));

        AiProposalApplyResult result = await _harness.Executor.AcceptAsync(id, new AiProposalDecision(new ReplyDraftParameters(message, false, "Hi")), Token);

        Assert.Equal((AiProposalApplyStatus.Failed, AiProposalFailure.ReplyDraftExists), (result.Status, result.Failure));
        Assert.Equal(["findReply"], _harness.Drafts.Calls);
        Assert.Empty(_harness.Compose.Calls);
    }

    [Fact]
    public async Task A_reply_whose_message_is_gone_is_not_allowed()
    {
        AiProposalId id = await _harness.SubmitAsync(AiProposalKind.CreateReplyDraft, [], new ReplyDraftParameters(new MessageId(88), false, "Hi"));

        AiProposalApplyResult result = await _harness.Executor.AcceptAsync(id, new AiProposalDecision(new ReplyDraftParameters(new MessageId(88), false, "Hi")), Token);

        Assert.Equal(AiProposalFailure.NotAllowed, result.Failure);
        Assert.Equal(0, _harness.SideEffects);
    }

    [Fact]
    public async Task A_snooze_time_in_the_past_leaves_the_proposal_waiting()
    {
        AiProposalId id = await _harness.SubmitAsync(AiProposalKind.Snooze, [1], new SnoozeParameters(FixedTimeProvider.Thursday.AddHours(1)));

        AiProposalApplyResult result = await _harness.Executor.AcceptAsync(id, new AiProposalDecision(new SnoozeParameters(FixedTimeProvider.Thursday.AddHours(-1))), Token);

        Assert.Equal((AiProposalApplyStatus.Invalid, "Invalid.SnoozeTime"), (result.Status, result.Problem));
        Assert.True((await _harness.GetAsync(id))!.IsOpen);
        Assert.Equal(0, _harness.SideEffects);
    }

    [Fact]
    public async Task A_failing_operation_marks_the_proposal_failed_and_reports_it()
    {
        _harness.Operations.Failure = new InvalidOperationException("disk full");
        AiProposalId id = await _harness.SubmitAsync(AiProposalKind.Archive, [1]);

        AiProposalApplyResult result = await _harness.Executor.AcceptAsync(id, new AiProposalDecision(NoProposalParameters.Instance), Token);

        Assert.Equal((AiProposalApplyStatus.Failed, AiProposalFailure.Error), (result.Status, result.Failure));
        Assert.Equal(AiProposalStatus.Failed, result.Proposal!.Status);
        Assert.IsType<InvalidOperationException>(Assert.Single(_harness.Failures));
    }

    [Fact]
    public async Task Remembering_applies_later_proposals_of_the_same_conversation_account_and_kind_only()
    {
        using var autoApply = new AiProposalAutoApply(_harness.Store, _harness.Executor, new InlineSynchronizationContext(), _harness.Failures.Add);
        AiProposalId first = await _harness.SubmitAsync(AiProposalKind.Archive, [1]);
        await _harness.Executor.AcceptAsync(first, new AiProposalDecision(NoProposalParameters.Instance) { RememberForSession = true }, Token);

        AiProposalId same = await _harness.SubmitAsync(AiProposalKind.Archive, [2]);
        await autoApply.Current;
        AiProposalId otherChat = await _harness.SubmitAsync(AiProposalKind.Archive, [3], origin: ProposalHarness.OtherChat);
        await autoApply.Current;
        AiProposalId otherAccount = await _harness.SubmitAsync(AiProposalKind.Archive, [40]);
        await autoApply.Current;
        AiProposalId otherKind = await _harness.SubmitAsync(AiProposalKind.MarkRead, [4]);
        await autoApply.Current;

        Assert.Equal(Ops.Ids(1, 2), _harness.Operations.Calls.Select(call => call.Threads.Single()));
        Assert.Equal(2, _harness.Undo.Pushed.Count);
        Assert.Equal(AiProposalStatus.Accepted, (await _harness.GetAsync(same))!.Status);
        foreach (AiProposalId id in new[] { otherChat, otherAccount, otherKind })
        {
            Assert.True((await _harness.GetAsync(id))!.IsOpen);
        }
        Assert.StartsWith(AiProposalStrings.Format("Toast.Automatic", string.Empty), _harness.Toasts.CurrentToast!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Draft_and_send_proposals_are_never_remembered()
    {
        using var autoApply = new AiProposalAutoApply(_harness.Store, _harness.Executor, new InlineSynchronizationContext(), _harness.Failures.Add);
        AiProposalId first = await _harness.SubmitAsync(AiProposalKind.CreateDraft, [], ProposalHarness.Draft("a@example.com"));
        await _harness.Executor.AcceptAsync(first, new AiProposalDecision(ProposalHarness.Draft("a@example.com")) { RememberForSession = true }, Token);
        int afterFirst = _harness.SideEffects;

        await _harness.SubmitAsync(AiProposalKind.CreateDraft, [], ProposalHarness.Draft("b@example.com"));
        await autoApply.Current;

        Assert.Equal(afterFirst, _harness.SideEffects);
        Assert.Throws<ArgumentException>(() => _harness.Memory.Remember(ProposalHarness.Chat, Ops.Work, AiProposalKind.RequestSend));
    }
}
