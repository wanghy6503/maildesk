using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Agent;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Ai.Access;

namespace MailDesk.Infrastructure.Tests.Ai.Agent;

/// <summary>
/// 代理迴圈：多輪工具呼叫、工具錯誤放回、同一輪的多個呼叫、正常結束、輪數與 token 的上限、取消、模型不支援工具、
/// 供應者的不透明內容原樣保留，以及歷史在問題之間維持交替與每個工具呼叫都有結果。
/// </summary>
public sealed class AskMailboxLoopTests : IDisposable
{
    private const string Denied = "Not found or not permitted.";

    private readonly AskMailboxHarness _h = new();

    public void Dispose() => _h.Dispose();

    [Fact]
    public async Task Tool_rounds_run_one_after_another_and_each_result_goes_back_until_the_model_finishes()
    {
        (_, StoredMessage mail) = await OpenMailboxAsync();
        string thread = MailboxToolIds.Format(mail.Thread);
        _h.Client.Enqueue(
            AskMailboxHarness.Call("c1", MailboxToolNames.ListAccounts),
            AskMailboxHarness.Call("c2", MailboxToolNames.GetThread, $$"""{"thread":"{{thread}}"}"""),
            AskMailboxHarness.Answer($"The budget is discussed in {thread}."));
        IAskMailboxConversation conversation = _h.Agent().StartConversation();

        (AskMailboxAnswer answer, List<AskMailboxProgress> progress) = await AskMailboxHarness.AskAsync(conversation, "Where is the budget?");

        Assert.Equal(AiTaskState.Completed, answer.State);
        Assert.Equal($"The budget is discussed in {thread}.", answer.Text);
        Assert.Equal(3, answer.Rounds);
        Assert.Empty(answer.Gaps);
        Assert.Null(answer.Failure);
        Assert.Equal(
            [(1, MailboxToolNames.ListAccounts, MailboxToolOutcome.Allowed, 1), (2, MailboxToolNames.GetThread, MailboxToolOutcome.Allowed, 1)],
            answer.Steps.Select(step => (step.Round, step.Tool, step.Outcome, step.ItemCount)));

        IReadOnlyList<FakeCall> calls = _h.Client.Calls;
        Assert.Equal(3, calls.Count);
        Assert.Equal(["user", "user assistant user", "user assistant user assistant user"], calls.Select(call => Roles(call.Request)));
        AiToolResultContent first = Assert.IsType<AiToolResultContent>(Assert.Single(calls[1].Request.Messages[^1].Content));
        Assert.Equal("c1", first.CallId);
        Assert.False(first.IsError);
        Assert.Contains("me@example.com", first.Text, StringComparison.Ordinal);
        AiToolResultContent second = Assert.IsType<AiToolResultContent>(Assert.Single(calls[2].Request.Messages[^1].Content));
        Assert.Equal("c2", second.CallId);
        Assert.Contains("Please review the budget.", second.Text, StringComparison.Ordinal);
        Assert.All(calls, call => Assert.Equal(calls[0].Request.Instructions, call.Request.Instructions));
        Assert.Equal(2, (await _h.Mailbox.AuditAsync()).Count);

        Assert.IsType<AskMailboxStarted>(progress[0]);
        Assert.Equal([1, 2, 3], progress.OfType<AskMailboxRoundStarted>().Select(round => round.Round));
        Assert.Equal(2, progress.OfType<AskMailboxToolFinished>().Count());
        Assert.Equal(answer.Text, string.Concat(progress.OfType<AskMailboxTextAdded>().Select(text => text.Text)));
        AskMailboxCitation citation = Assert.Single(answer.Citations);
        Assert.Equal((mail.Thread, true), (citation.Thread, citation.IsValid));
    }

    [Fact]
    public async Task Several_calls_in_one_response_run_in_order_and_their_errors_return_together_in_one_message()
    {
        await OpenMailboxAsync();
        _h.Client.Enqueue(
            AskMailboxHarness.Calls(
                [
                    new ScriptedCall("c1", MailboxToolNames.GetThread, """{"thread":"t:987654"}"""),
                    new ScriptedCall("c2", MailboxToolNames.GetThread, """{"thread":12}"""),
                    new ScriptedCall("c3", "delete_everything", "{}"),
                ],
                new AiUsage(100, 10)),
            AskMailboxHarness.Answer("I could not find it."));
        IAskMailboxConversation conversation = _h.Agent().StartConversation();

        (AskMailboxAnswer answer, _) = await AskMailboxHarness.AskAsync(conversation, "Open the thread.");

        Assert.Equal(AiTaskState.Completed, answer.State);
        Assert.Equal(
            [MailboxToolOutcome.Denied, MailboxToolOutcome.InvalidArguments, MailboxToolOutcome.Denied],
            answer.Steps.Select(step => step.Outcome));
        AiMessage results = _h.Client.Calls[1].Request.Messages[^1];
        Assert.Equal(AiRole.User, results.Role);
        Assert.Collection(
            results.Content.Cast<AiToolResultContent>(),
            result => Assert.Equal(("c1", Denied, true), (result.CallId, result.Text, result.IsError)),
            result => Assert.Equal(("c2", true), (result.CallId, result.IsError)),
            result => Assert.Equal(("c3", Denied, true), (result.CallId, result.Text, result.IsError)));
        Assert.StartsWith("Invalid arguments", ((AiToolResultContent)results.Content[1]).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Opaque_provider_content_stays_in_the_history_exactly_as_received()
    {
        await OpenMailboxAsync();
        AiProviderSettings provider = _h.Gateway.Settings.AddProvider(AiProviderKind.Anthropic, "Claude", "http://127.0.0.1:9", apiKey: null);
        AiModelProfile claude = _h.Gateway.AddModel(provider, null, null, 1000, AiModelCapabilities.Streaming | AiModelCapabilities.ToolUse);
        _h.Gateway.Settings.SetAction(AiAction.AskMailbox, claude.Id, AiEffort.Medium);
        var thinking = new AiOpaqueContent(AiProviderKind.Anthropic, """[{"type":"thinking","thinking":"","signature":"sig-1"},{"type":"tool_use","id":"c1","name":"list_accounts","input":{}}]""");
        var closing = new AiOpaqueContent(AiProviderKind.Anthropic, """[{"type":"thinking","thinking":"","signature":"sig-2"},{"type":"text","text":"One account."}]""");
        _h.Gateway.Anthropic.Enqueue(
            AskMailboxHarness.Calls([new ScriptedCall("c1", MailboxToolNames.ListAccounts, "{}")], extra: [thinking]),
            FakeAiAdapter.Sequence(
                new AiTextDelta("One account."),
                new AiResponseCompleted(AiFinishReason.EndTurn, new AiMessage(AiRole.Assistant, [new AiTextContent("One account."), closing]))),
            AskMailboxHarness.Answer("Still one."));
        IAskMailboxConversation conversation = _h.Agent().StartConversation();

        await AskMailboxHarness.AskAsync(conversation, "How many accounts?");
        await AskMailboxHarness.AskAsync(conversation, "And now?");

        IReadOnlyList<FakeCall> calls = _h.Gateway.Anthropic.Calls;
        Assert.Equal(3, calls.Count);
        Assert.Empty(_h.Client.Calls);
        Assert.Contains(thinking, calls[1].Request.Messages[1].Content);
        IReadOnlyList<AiMessage> later = calls[2].Request.Messages;
        Assert.Equal("user assistant user assistant user", Roles(calls[2].Request));
        Assert.Contains(thinking, later[1].Content);
        Assert.Contains(closing, later[3].Content);
        Assert.Same(thinking, later[1].Content.OfType<AiOpaqueContent>().Single());
    }

    [Fact]
    public async Task The_question_stops_after_the_tool_round_limit_and_the_unanswered_call_gets_an_error_result_next_time()
    {
        await OpenMailboxAsync();
        _h.Client.Enqueue(
            AskMailboxHarness.Call("c1", MailboxToolNames.ListAccounts),
            AskMailboxHarness.Call("c2", MailboxToolNames.ListAccounts),
            AskMailboxHarness.Call("c3", MailboxToolNames.ListAccounts),
            AskMailboxHarness.Answer("Done."));
        IAskMailboxConversation conversation = _h.Agent(new AskMailboxLimits { MaxToolRounds = 2 }).StartConversation();

        (AskMailboxAnswer answer, _) = await AskMailboxHarness.AskAsync(conversation, "Keep looking.");

        Assert.Equal(AiTaskState.Incomplete, answer.State);
        Assert.Equal(AskMailboxGapKind.ToolRoundLimit, Assert.Single(answer.Gaps).Kind);
        Assert.Equal(2, answer.Steps.Count);
        Assert.Equal(3, answer.Rounds);
        Assert.Equal(3, _h.Client.Calls.Count);

        await AskMailboxHarness.AskAsync(conversation, "Summarize what you found.");

        AiModelRequest next = _h.Client.Calls[3].Request;
        Assert.Equal("user assistant user assistant user assistant user", Roles(next));
        AiMessage carried = next.Messages[^1];
        AiToolResultContent notRun = Assert.IsType<AiToolResultContent>(carried.Content[0]);
        Assert.Equal(("c3", true), (notRun.CallId, notRun.IsError));
        Assert.Contains("limit", notRun.Text, StringComparison.Ordinal);
        Assert.Equal("Summarize what you found.", Assert.IsType<AiTextContent>(carried.Content[1]).Text);
    }

    [Fact]
    public async Task The_question_stops_before_a_round_that_would_pass_the_token_limit_counting_the_reported_usage()
    {
        await OpenMailboxAsync();
        long firstRound = _h.Agent().StartConversation().Preview("How many accounts?", AskMailboxHarness.English).EstimatedInputTokens;
        _h.Client.Enqueue(AskMailboxHarness.Call("c1", MailboxToolNames.ListAccounts, usage: new AiUsage(firstRound * 2, 10)));
        IAskMailboxConversation conversation = _h.Agent(new AskMailboxLimits { MaxInputTokens = firstRound * 3 }).StartConversation();

        (AskMailboxAnswer answer, _) = await AskMailboxHarness.AskAsync(conversation, "How many accounts?");

        Assert.Equal(AiTaskState.Incomplete, answer.State);
        Assert.Equal(AskMailboxGapKind.TokenLimit, Assert.Single(answer.Gaps).Kind);
        Assert.Single(_h.Client.Calls);
        Assert.Single(answer.Steps);
        Assert.Equal(firstRound * 2, answer.Usage.InputTokens);
    }

    [Fact]
    public async Task Unknown_usage_counts_toward_the_token_limit_by_its_estimate()
    {
        await OpenMailboxAsync();
        long firstRound = _h.Agent().StartConversation().Preview("How many accounts?", AskMailboxHarness.English).EstimatedInputTokens;
        _h.Client.Enqueue(AskMailboxHarness.Calls([new ScriptedCall("c1", MailboxToolNames.ListAccounts, "{}")], usage: null), AskMailboxHarness.Answer("One."));
        IAskMailboxConversation conversation = _h.Agent(new AskMailboxLimits { MaxInputTokens = (firstRound * 2) + 10 }).StartConversation();

        (AskMailboxAnswer answer, _) = await AskMailboxHarness.AskAsync(conversation, "How many accounts?");

        Assert.Equal(AskMailboxGapKind.TokenLimit, Assert.Single(answer.Gaps).Kind);
        Assert.Single(_h.Client.Calls);
        Assert.Null(answer.Usage.InputTokens);
    }

    [Fact]
    public async Task The_first_round_is_not_sent_when_it_alone_passes_the_token_limit()
    {
        _h.Client.Enqueue(AskMailboxHarness.Answer("Hello."));
        IAskMailboxConversation conversation = _h.Agent(new AskMailboxLimits { MaxInputTokens = 10 }).StartConversation();

        (AskMailboxAnswer answer, _) = await AskMailboxHarness.AskAsync(conversation, "Hello?");

        Assert.Equal(AiTaskState.Incomplete, answer.State);
        Assert.Equal(AskMailboxGapKind.TokenLimit, Assert.Single(answer.Gaps).Kind);
        Assert.Empty(_h.Client.Calls);
        Assert.Equal(0, answer.Rounds);
    }

    [Fact]
    public async Task Cancelling_while_the_answer_streams_keeps_the_received_text_and_leaves_no_history()
    {
        _h.Client.Enqueue(FakeAiAdapter.Stall(new AiTextDelta("Partial answer")), AskMailboxHarness.Answer("Fresh."));
        IAskMailboxConversation conversation = _h.Agent().StartConversation();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(AskMailboxHarness.Token);

        (AskMailboxAnswer answer, _) = await AskMailboxHarness.AskAsync(
            conversation,
            "Tell me everything.",
            cancel.Token,
            update =>
            {
                if (update is AskMailboxTextAdded)
                {
                    cancel.Cancel();
                }
            });

        Assert.Equal(AiTaskState.Cancelled, answer.State);
        Assert.Equal("Partial answer", answer.Text);
        Assert.False(conversation.IsAsking);

        (AskMailboxAnswer next, _) = await AskMailboxHarness.AskAsync(conversation, "Start over.");

        Assert.Equal(AiTaskState.Completed, next.State);
        Assert.Equal("user", Roles(_h.Client.Calls[1].Request));
        Assert.Equal("Start over.", Assert.IsType<AiTextContent>(Assert.Single(_h.Client.Calls[1].Request.Messages[0].Content)).Text);
    }

    [Fact]
    public async Task Cancelling_between_tool_calls_keeps_the_results_already_run_and_marks_the_rest_as_not_run()
    {
        (_, StoredMessage mail) = await OpenMailboxAsync(MailboxAccessLevel.Organize);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(AskMailboxHarness.Token);
        _h.Mailbox.Proposals.BeforeSubmit = token =>
        {
            cancel.Cancel();
            token.ThrowIfCancellationRequested();
        };
        _h.Client.Enqueue(
            AskMailboxHarness.Calls(
                [
                    new ScriptedCall("c1", MailboxToolNames.ListAccounts, "{}"),
                    new ScriptedCall("c2", MailboxToolNames.ArchiveThreads, $$"""{"threads":["{{MailboxToolIds.Format(mail.Thread)}}"]}"""),
                    new ScriptedCall("c3", MailboxToolNames.ListAccounts, "{}"),
                ],
                new AiUsage(100, 10)),
            AskMailboxHarness.Answer("Fine."));
        IAskMailboxConversation conversation = _h.Agent().StartConversation();

        (AskMailboxAnswer answer, _) = await AskMailboxHarness.AskAsync(conversation, "Archive it.", cancel.Token);

        Assert.Equal(AiTaskState.Cancelled, answer.State);
        Assert.Equal([MailboxToolNames.ListAccounts], answer.Steps.Select(step => step.Tool));
        Assert.Empty(_h.Mailbox.Proposals.Submitted);

        await AskMailboxHarness.AskAsync(conversation, "Never mind.");

        AiMessage carried = _h.Client.Calls[1].Request.Messages[^1];
        Assert.Equal("user assistant user", Roles(_h.Client.Calls[1].Request));
        Assert.Collection(
            carried.Content,
            content => Assert.Equal(("c1", false), (((AiToolResultContent)content).CallId, ((AiToolResultContent)content).IsError)),
            content => Assert.Equal(("c2", true), (((AiToolResultContent)content).CallId, ((AiToolResultContent)content).IsError)),
            content => Assert.Equal(("c3", true), (((AiToolResultContent)content).CallId, ((AiToolResultContent)content).IsError)),
            content => Assert.Equal("Never mind.", Assert.IsType<AiTextContent>(content).Text));
        Assert.Contains("cancelled", ((AiToolResultContent)carried.Content[2]).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_model_without_tool_use_does_not_start()
    {
        using var harness = new AskMailboxHarness(AiModelCapabilities.Streaming | AiModelCapabilities.UsageReporting);
        IAskMailboxConversation conversation = harness.Agent().StartConversation();

        (AskMailboxAnswer answer, List<AskMailboxProgress> progress) = await AskMailboxHarness.AskAsync(conversation, "Anything new?");

        Assert.Equal(AiTaskState.Failed, answer.State);
        Assert.Equal(AiFailureReason.CapabilityMissing, answer.Failure!.Reason);
        Assert.Equal(AiModelCapabilities.ToolUse, answer.Failure.MissingCapabilities);
        Assert.Empty(harness.Client.Calls);
        Assert.Empty(progress);
        Assert.Null(answer.Endpoint);
    }

    [Fact]
    public async Task A_failure_before_any_answer_fails_the_question_and_leaves_no_history()
    {
        _h.Client.Enqueue(FakeAiAdapter.Fail(FakeAiAdapter.Error(AiFailureKind.Authentication, 401)), AskMailboxHarness.Answer("Hi."));
        IAskMailboxConversation conversation = _h.Agent().StartConversation();

        (AskMailboxAnswer failed, _) = await AskMailboxHarness.AskAsync(conversation, "First?");
        await AskMailboxHarness.AskAsync(conversation, "Second?");

        Assert.Equal(AiTaskState.Failed, failed.State);
        Assert.Equal(AiFailureReason.Authentication, failed.Failure!.Reason);
        Assert.Equal("user", Roles(_h.Client.Calls[1].Request));
    }

    [Fact]
    public async Task A_refusal_fails_with_its_category_and_a_truncated_answer_is_incomplete()
    {
        _h.Client.Enqueue(
            FakeAiAdapter.Reply(string.Empty, reason: AiFinishReason.Refusal, refusalCategory: "cyber"),
            FakeAiAdapter.Reply("The list goes on", reason: AiFinishReason.MaxTokens));
        IAskMailboxConversation conversation = _h.Agent().StartConversation();

        (AskMailboxAnswer refused, _) = await AskMailboxHarness.AskAsync(conversation, "First?");
        (AskMailboxAnswer truncated, _) = await AskMailboxHarness.AskAsync(conversation, "Second?");

        Assert.Equal((AiTaskState.Failed, AiFailureReason.Refusal, "cyber"), (refused.State, refused.Failure!.Reason, refused.Failure.RefusalCategory));
        Assert.Equal(AiTaskState.Incomplete, truncated.State);
        Assert.Equal(AskMailboxGapKind.OutputTruncated, Assert.Single(truncated.Gaps).Kind);
        Assert.Equal("The list goes on", truncated.Text);
    }

    [Fact]
    public async Task A_stream_that_ends_without_its_end_signal_leaves_an_incomplete_answer_and_no_history()
    {
        _h.Client.Enqueue(FakeAiAdapter.Sequence(new AiTextDelta("Half an answer")), AskMailboxHarness.Answer("Whole."));
        IAskMailboxConversation conversation = _h.Agent().StartConversation();

        (AskMailboxAnswer answer, _) = await AskMailboxHarness.AskAsync(conversation, "First?");
        await AskMailboxHarness.AskAsync(conversation, "Second?");

        Assert.Equal(AiTaskState.Incomplete, answer.State);
        Assert.Equal("Half an answer", answer.Text);
        Assert.Equal(AskMailboxGapKind.Interrupted, Assert.Single(answer.Gaps).Kind);
        Assert.Equal("user", Roles(_h.Client.Calls[1].Request));
    }

    [Fact]
    public async Task Text_from_several_rounds_is_joined_with_a_blank_line()
    {
        await OpenMailboxAsync();
        _h.Client.Enqueue(
            FakeAiAdapter.Sequence(
                new AiTextDelta("Let me check."),
                new AiToolCallRequested("c1", MailboxToolNames.ListAccounts, "{}"),
                new AiResponseCompleted(AiFinishReason.ToolUse, new AiMessage(AiRole.Assistant, [new AiTextContent("Let me check."), new AiToolCallContent("c1", MailboxToolNames.ListAccounts, "{}")]))),
            AskMailboxHarness.Answer("You have one account."));
        IAskMailboxConversation conversation = _h.Agent().StartConversation();

        (AskMailboxAnswer answer, List<AskMailboxProgress> progress) = await AskMailboxHarness.AskAsync(conversation, "Accounts?");

        Assert.Equal("Let me check.\n\nYou have one account.", answer.Text);
        Assert.Equal(answer.Text, string.Concat(progress.OfType<AskMailboxTextAdded>().Select(text => text.Text)));
    }

    [Fact]
    public async Task Only_one_question_runs_at_a_time()
    {
        var gate = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        _h.Client.Enqueue(FakeAiAdapter.Gated(gate, started));
        IAskMailboxConversation conversation = _h.Agent().StartConversation();

        Task<(AskMailboxAnswer, List<AskMailboxProgress>)> first = AskMailboxHarness.AskAsync(conversation, "First?");
        await started.Task.WaitAsync(AskMailboxHarness.Token);

        Assert.True(conversation.IsAsking);
        await Assert.ThrowsAsync<InvalidOperationException>(() => conversation.AskAsync("Second?", AskMailboxHarness.English, null, AskMailboxHarness.Token));
        gate.SetResult();
        Assert.Equal(AiTaskState.Completed, (await first).Item1.State);
        Assert.False(conversation.IsAsking);
    }

    private async Task<(ImapAccount Account, StoredMessage Mail)> OpenMailboxAsync(MailboxAccessLevel level = MailboxAccessLevel.ReadOnly)
    {
        ImapAccount account = await _h.Mailbox.ImapAccountAsync();
        StoredMessage mail = await _h.Mailbox.DeliverAsync(account.Id, account.Inbox, new TestMail("Budget") { Body = "Please review the budget." });
        _h.Mailbox.Grant(level, MailboxAccessFixture.Open(account.Id, account.Junk, account.Trash));
        return (account, mail);
    }

    private static string Roles(AiModelRequest request) =>
        string.Join(' ', request.Messages.Select(message => message.Role == AiRole.User ? "user" : "assistant"));
}
