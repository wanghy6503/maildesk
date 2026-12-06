using System.Text.RegularExpressions;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Ai.Inputs;
using MailDesk.Infrastructure.Ai.Reading;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Ai.Reading;

/// <summary>閱讀助手與真正的閘道（假的配接器、本機的供應者）一起執行。</summary>
public sealed partial class AiReadingAssistantTests : IDisposable
{
    private static readonly AiReadingOptions Chinese = new(AiOutputLanguage.TraditionalChinese);

    private readonly AiGatewayFixture _gateway = new();
    private readonly ReadingInputFixture _inputs = new();
    private readonly AiReadingAssistant _assistant;

    public AiReadingAssistantTests() =>
        _assistant = new AiReadingAssistant(_gateway.Gateway, _inputs.Builder, _inputs.Mailbox, _inputs.Mailbox, NullLogger<AiReadingAssistant>.Instance);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private FakeMailbox Mailbox => _inputs.Mailbox;

    private FakeAiAdapter Adapter => _gateway.Adapter;

    public void Dispose() => _gateway.Dispose();

    [Fact]
    public async Task The_preview_is_exactly_what_is_sent_and_the_instructions_contain_no_mail_content()
    {
        AddModel();
        Mailbox.Add("Please review the BLUEBERRY-42 plan.", minute: 0);
        Mailbox.Add("Looks fine to me.", minute: 10, from: FakeMailbox.Me);
        Adapter.Default = Respond(SegmentSummary);

        AiReadingRequest request = await _assistant.PrepareSummaryAsync(AiReadingScope.ForThread(FakeMailbox.Thread), Chinese, Token);
        string[] previewed = [.. request.Preview.Segments.Select(s => s.Text)];
        using IAiReadingRun run = await _assistant.StartAsync(request, Token);
        AiTaskSnapshot final = await run.Task.Completion.WaitAsync(Token);

        Assert.Equal(AiTaskState.Completed, final.State);
        FakeCall call = Assert.Single(Adapter.Calls);
        AiPreviewSegment segment = Assert.Single(request.Preview.Segments);
        Assert.Same(segment.Request, call.Request);
        Assert.Equal(previewed[0], AiPreviewSegment.Render(call.Request));
        Assert.Equal(request.Preview.Endpoint.ModelId, call.Model.ModelId);
        Assert.Equal(request.Preview.EstimatedInputTokens, AiTokenEstimator.Estimate(call.Request));
        Assert.DoesNotContain("BLUEBERRY", call.Request.Instructions, StringComparison.Ordinal);
        Assert.Contains("<email id=\"m1\">", UserText(call), StringComparison.Ordinal);
        Assert.Contains("BLUEBERRY-42", UserText(call), StringComparison.Ordinal);
        Assert.Equal(AiOutputFormat.Text, call.Request.Output);
        Assert.Contains("\"needsAction\"", call.Request.Instructions, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_model_with_structured_output_gets_the_schema_through_the_provider()
    {
        AddModel(capabilities: AiModelCapabilities.Streaming | AiModelCapabilities.StructuredOutput);
        Mailbox.Add("Hello.");

        AiReadingRequest request = await _assistant.PrepareTodosAsync(AiReadingScope.ForThread(FakeMailbox.Thread), Chinese, Token);

        AiModelRequest sent = Assert.Single(request.Definition.Segments).Request;
        AiOutputFormat.JsonSchemaFormat format = Assert.IsType<AiOutputFormat.JsonSchemaFormat>(sent.Output);
        Assert.Equal("action_items", format.Name);
        Assert.DoesNotContain(format.SchemaJson, sent.Instructions, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_long_thread_is_processed_per_message_and_combined_into_a_complete_result()
    {
        AddModel(context: 3_000, maxOutput: 400);
        string filler = string.Concat(Enumerable.Repeat("The quarterly budget needs another review. ", 40));
        MessageId[] ids = [Mailbox.Add("One. " + filler, minute: 0), Mailbox.Add("Two. " + filler, minute: 5), Mailbox.Add("Three. " + filler, minute: 10)];
        Adapter.Default = Respond(call => IsCombine(call) ? CombinedSummary(call) : SegmentSummary(call));

        AiReadingRequest request = await _assistant.PrepareSummaryAsync(AiReadingScope.ForThread(FakeMailbox.Thread), Chinese, Token);
        using IAiReadingRun run = await _assistant.StartAsync(request, Token);
        AiTaskSnapshot final = await run.Task.Completion.WaitAsync(Token);

        Assert.Equal(["m1", "m2", "m3"], request.Definition.Segments.Select(s => s.Id));
        Assert.True(request.Preview.HasCombineStep);
        Assert.Equal(AiTaskState.Completed, final.State);
        Assert.Equal(4, Adapter.Calls.Count);
        string combine = UserText(Adapter.Calls[3]);
        Assert.Contains("<data id=\"part3\">", combine, StringComparison.Ordinal);
        Assert.DoesNotContain("<email", combine, StringComparison.Ordinal);
        AiSummaryResult summary = _assistant.ParseSummary(request, final)!;
        Assert.Equal(ids, summary.Points.Select(p => Assert.Single(p.Sources).Message));
        Assert.All(summary.Points, p => Assert.Equal(AiItemMarks.None, p.Marks));
    }

    [Fact]
    public async Task A_failed_or_truncated_part_makes_the_result_incomplete()
    {
        AddModel(context: 3_000, maxOutput: 400);
        string filler = string.Concat(Enumerable.Repeat("The quarterly budget needs another review. ", 40));
        Mailbox.Add("One. " + filler, minute: 0);
        Mailbox.Add("Two. " + filler, minute: 5);
        Mailbox.Add("Three. " + filler, minute: 10);
        Adapter.Default = (call, cancellationToken) => Codes(call).FirstOrDefault() switch
        {
            "m2" => FakeAiAdapter.Fail(FakeAiAdapter.Error(AiFailureKind.InvalidRequest, 400))(call, cancellationToken),
            "m3" => FakeAiAdapter.Reply("{\"points\":[{\"text\":\"cut", reason: AiFinishReason.MaxTokens)(call, cancellationToken),
            _ => Respond(c => IsCombine(c) ? CombinedSummary(c) : SegmentSummary(c))(call, cancellationToken),
        };

        AiReadingRequest request = await _assistant.PrepareSummaryAsync(AiReadingScope.ForThread(FakeMailbox.Thread), Chinese, Token);
        using IAiReadingRun run = await _assistant.StartAsync(request, Token);
        AiTaskSnapshot final = await run.Task.Completion.WaitAsync(Token);

        Assert.Equal(AiTaskState.Incomplete, final.State);
        Assert.Contains(final.Gaps, gap => gap is { Kind: AiGapKind.SegmentFailed, Segment: "m2" });
        Assert.Contains(final.Gaps, gap => gap is { Kind: AiGapKind.OutputTruncated, Segment: "m3" });
        string combine = UserText(Adapter.Calls[^1]);
        Assert.Contains("<data id=\"part1\">", combine, StringComparison.Ordinal);
        Assert.DoesNotContain("<data id=\"part2\">", combine, StringComparison.Ordinal);
        Assert.Single(_assistant.ParseSummary(request, final)!.Points);
    }

    [Fact]
    public async Task A_message_whose_body_does_not_arrive_in_time_is_listed_and_the_result_is_incomplete()
    {
        AddModel();
        MessageId missing = Mailbox.Add(null, minute: 0);
        Mailbox.Add("Present.", minute: 5);
        _inputs.Downloads!.Behavior = (_, cancellationToken) => Task.Delay(Timeout.Infinite, cancellationToken);
        Adapter.Default = Respond(SegmentSummary);

        Task<AiReadingRequest> preparing = _assistant.PrepareSummaryAsync(AiReadingScope.ForThread(FakeMailbox.Thread), Chinese, Token);
        await _inputs.Downloads.Requested.Task.WaitAsync(Token);
        _inputs.Clock.Advance(AiReadingInputBuilder.DownloadWait);
        AiReadingRequest request = await preparing.WaitAsync(Token);
        using IAiReadingRun run = await _assistant.StartAsync(request, Token);
        AiTaskSnapshot final = await run.Task.Completion.WaitAsync(Token);

        Assert.Equal([missing], request.MissingBodies);
        Assert.Equal(["m1"], request.Sources.Select(s => s.Code));
        Assert.Equal(AiTaskState.Incomplete, final.State);
        AiTaskGap gap = Assert.Single(final.Gaps);
        Assert.Equal(AiSourceGapKind.MissingBody, gap.Source!.Kind);
        Assert.Equal([missing], gap.Source.Messages);
    }

    [Fact]
    public async Task New_mail_after_the_task_starts_makes_the_result_incomplete_and_is_reported()
    {
        AddModel();
        Mailbox.Add("Shall we meet?", minute: 0);
        var gate = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        Adapter.Default = FakeAiAdapter.Gated(gate, started, Summary("m1"));

        AiReadingRequest request = await _assistant.PrepareSummaryAsync(AiReadingScope.ForThread(FakeMailbox.Thread), Chinese, Token);
        using IAiReadingRun run = await _assistant.StartAsync(request, Token);
        var arrived = new TaskCompletionSource();
        run.NewerMessagesArrived += (_, _) => arrived.TrySetResult();
        await started.Task.WaitAsync(Token);
        Mailbox.Add("Yes, Friday.", minute: 30);
        Mailbox.Notify();
        await arrived.Task.WaitAsync(Token);
        gate.SetResult();
        AiTaskSnapshot final = await run.Task.Completion.WaitAsync(Token);

        Assert.True(run.HasNewerMessages);
        Assert.Equal(AiTaskState.Incomplete, final.State);
        Assert.Equal(AiGapKind.SourceChanged, Assert.Single(final.Gaps).Kind);
    }

    [Fact]
    public async Task New_mail_after_the_result_is_reported_without_changing_the_result()
    {
        AddModel();
        Mailbox.Add("Shall we meet?", minute: 0);
        Adapter.Default = Respond(SegmentSummary);

        AiReadingRequest request = await _assistant.PrepareSummaryAsync(AiReadingScope.ForThread(FakeMailbox.Thread), Chinese, Token);
        using IAiReadingRun run = await _assistant.StartAsync(request, Token);
        var arrived = new TaskCompletionSource();
        run.NewerMessagesArrived += (_, _) => arrived.TrySetResult();
        AiTaskSnapshot final = await run.Task.Completion.WaitAsync(Token);
        Mailbox.Add("Draft only", minute: 20, draft: true);
        Mailbox.Notify();
        Mailbox.Add("Yes, Friday.", minute: 30);
        Mailbox.Notify();
        await arrived.Task.WaitAsync(Token);

        Assert.Equal(AiTaskState.Completed, final.State);
        Assert.True(run.HasNewerMessages);
        Assert.Equal(AiTaskState.Completed, run.Task.Current.State);
    }

    [Fact]
    public async Task Only_a_thread_scope_watches_the_thread_and_disposing_stops_watching()
    {
        AddModel();
        MessageId message = Mailbox.Add("Hello.");
        Adapter.Default = Respond(SegmentSummary);

        AiReadingRequest single = await _assistant.PrepareSummaryAsync(AiReadingScope.ForMessage(FakeMailbox.Thread, message), Chinese, Token);
        using (IAiReadingRun run = await _assistant.StartAsync(single, Token))
        {
            Assert.Equal(0, Mailbox.Watchers);
            await run.Task.Completion.WaitAsync(Token);
        }

        AiReadingRequest thread = await _assistant.PrepareSummaryAsync(AiReadingScope.ForThread(FakeMailbox.Thread), Chinese with { ReadCache = false }, Token);
        IAiReadingRun threadRun = await _assistant.StartAsync(thread, Token);
        Assert.Equal(1, Mailbox.Watchers);
        threadRun.Dispose();
        Assert.Equal(0, Mailbox.Watchers);
        await threadRun.Task.Completion.WaitAsync(Token);
    }

    [Fact]
    public async Task Invalid_structured_output_is_retried_once_with_the_error_and_then_fails()
    {
        AddModel();
        Mailbox.Add("Hello.");
        Adapter.Enqueue(FakeAiAdapter.Reply("Sure, here is a summary."), FakeAiAdapter.Reply(Summary("m1")));

        AiReadingRequest request = await _assistant.PrepareSummaryAsync(AiReadingScope.ForThread(FakeMailbox.Thread), Chinese, Token);
        using IAiReadingRun first = await _assistant.StartAsync(request, Token);
        AiTaskSnapshot repaired = await first.Task.Completion.WaitAsync(Token);

        Assert.Equal(AiTaskState.Completed, repaired.State);
        Assert.Equal(2, Adapter.Calls.Count);
        Assert.Contains("The output is not a single JSON object.", UserText(Adapter.Calls[1]), StringComparison.Ordinal);
        Assert.NotNull(_assistant.ParseSummary(request, repaired));

        Adapter.Enqueue(FakeAiAdapter.Reply("no"), FakeAiAdapter.Reply("still no"));
        AiReadingRequest retry = await _assistant.PrepareSummaryAsync(AiReadingScope.ForThread(FakeMailbox.Thread), Chinese with { ReadCache = false }, Token);
        using IAiReadingRun second = await _assistant.StartAsync(retry, Token);
        AiTaskSnapshot failed = await second.Task.Completion.WaitAsync(Token);

        Assert.Equal(AiTaskState.Failed, failed.State);
        Assert.Equal(AiFailureReason.InvalidResponse, Assert.Single(failed.Failures).Reason);
    }

    [Fact]
    public async Task The_cache_key_includes_the_output_language_and_the_reasoning_effort()
    {
        AiModelProfile model = AddAnthropicModel();
        await SeedAsync(Mailbox.Add("Hello."));
        _gateway.Anthropic.Default = Respond(SegmentSummary);
        AiReadingScope scope = AiReadingScope.ForThread(FakeMailbox.Thread);

        AiReadingRequest chinese = await _assistant.PrepareSummaryAsync(scope, Chinese, Token);
        await Run(chinese);
        AiReadingRequest english = await _assistant.PrepareSummaryAsync(scope, new AiReadingOptions(AiOutputLanguage.English), Token);
        await Run(english);
        AiTaskSnapshot again = await Run(await _assistant.PrepareSummaryAsync(scope, Chinese, Token));
        _gateway.Settings.SetAction(AiAction.Summarize, model.Id, AiEffort.High);
        AiReadingRequest high = await _assistant.PrepareSummaryAsync(scope, Chinese, Token);
        AiTaskSnapshot highResult = await Run(high);

        Assert.Equal("scope=thread;lang=zh-TW;effort=low", chinese.Definition.OutputOptions);
        Assert.Equal("scope=thread;lang=en;effort=low", english.Definition.OutputOptions);
        Assert.Equal("scope=thread;lang=zh-TW;effort=high", high.Definition.OutputOptions);
        Assert.NotNull(again.Cached);
        Assert.Null(highResult.Cached);
        Assert.Equal(3, _gateway.Anthropic.Calls.Count);
        Assert.Equal(AiEffort.High, _gateway.Anthropic.Calls[^1].Model.Effort);
    }

    [Fact]
    public async Task A_question_carries_its_history_and_its_own_cache_key()
    {
        AddModel();
        Mailbox.Add("The meeting is on Friday.");
        Adapter.Default = FakeAiAdapter.Reply("It is on Friday [m1].");
        AiReadingScope scope = AiReadingScope.ForThread(FakeMailbox.Thread);
        AiThreadExchange[] history = [new("Who wrote it?", "Alice [m1].")];

        AiReadingRequest first = await _assistant.PrepareQuestionAsync(scope, "When is the meeting?", history, Chinese, Token);
        AiReadingRequest other = await _assistant.PrepareQuestionAsync(scope, "Where is the meeting?", history, Chinese, Token);
        AiTaskSnapshot answer = await Run(first);

        Assert.NotEqual(first.Definition.OutputOptions, other.Definition.OutputOptions);
        Assert.StartsWith("scope=thread;lang=zh-TW;effort=none;q=", first.Definition.OutputOptions, StringComparison.Ordinal);
        Assert.True(first.Definition.Content.HasFlag(AiOutboundContent.UserText));
        IReadOnlyList<AiMessage> messages = Assert.Single(first.Definition.Segments).Request.Messages;
        Assert.Equal([AiRole.User, AiRole.Assistant, AiRole.User], messages.Select(m => m.Role));
        Assert.EndsWith("Question from the user:\nWhen is the meeting?", ((AiTextContent)messages[2].Content[0]).Text, StringComparison.Ordinal);
        AiThreadAnswer parsed = _assistant.ParseAnswer(first, answer)!;
        Assert.Equal([new AiCitation("m1", Assert.Single(first.Sources).Message)], parsed.Citations);
        await Assert.ThrowsAsync<ArgumentException>(() => _assistant.PrepareQuestionAsync(scope, "  ", [], Chinese, Token));
    }

    [Fact]
    public async Task Reply_suggestions_send_only_the_latest_messages_that_fit()
    {
        AddModel(context: 2_500, maxOutput: 400);
        string filler = string.Concat(Enumerable.Repeat("Some long earlier discussion. ", 150));
        MessageId oldest = Mailbox.Add("Oldest. " + filler, minute: 0);
        Mailbox.Add("Latest question: can you join on Friday?", minute: 10);
        Adapter.Default = FakeAiAdapter.Reply("{\"replies\":[{\"tone\":\"friendly\",\"body\":\"Yes, I can join.\"}]}");

        AiReadingRequest request = await _assistant.PrepareReplySuggestionsAsync(AiReadingScope.ForThread(FakeMailbox.Thread), Chinese, Token);
        AiTaskSnapshot final = await Run(request);

        Assert.Equal([oldest], request.OmittedForLength);
        Assert.Equal(["m2"], request.Sources.Select(s => s.Code));
        Assert.Equal(AiTaskState.Incomplete, final.State);
        Assert.Equal(AiSourceGapKind.InputTruncated, Assert.Single(final.Gaps).Source!.Kind);
        Assert.Equal([new AiReplySuggestion(AiReplyTone.Friendly, "Yes, I can join.")], _assistant.ParseReplySuggestions(request, final)!.Replies);
    }

    [Fact]
    public async Task A_translation_uses_the_target_language_and_is_parsed_per_message()
    {
        AddModel();
        MessageId message = Mailbox.Add("Hello Bob.\n\nSee you Friday.\n\nOn Mon, Dec 14, 2026 Alice Chen wrote:\n> earlier");
        Adapter.Default = FakeAiAdapter.Reply("[m1]\nBob 你好。\n\n星期五見。");

        AiReadingRequest request = await _assistant.PrepareTranslationAsync(AiReadingScope.ForMessage(FakeMailbox.Thread, message), Chinese, Token);
        AiTaskSnapshot final = await Run(request);

        Assert.Contains("Translate into Traditional Chinese as written in Taiwan", Assert.Single(request.Definition.Segments).Request.Instructions, StringComparison.Ordinal);
        Assert.DoesNotContain("earlier", UserText(Adapter.Calls[0]), StringComparison.Ordinal);
        AiTranslatedMessage translated = Assert.Single(_assistant.ParseTranslation(request, final)!.Messages);
        Assert.Equal(["Hello Bob.", "See you Friday."], translated.SourceParagraphs);
        Assert.Equal(["Bob 你好。", "星期五見。"], translated.TranslatedParagraphs);
        Assert.Throws<ArgumentException>(() => _assistant.ParseSummary(request, final));
    }

    [Fact]
    public async Task A_selection_is_bound_to_its_message_and_selected_text()
    {
        AddModel();
        MessageId message = Mailbox.Add("Full text of the message.");
        Adapter.Default = Respond(SegmentSummary);

        AiReadingRequest request = await _assistant.PrepareSummaryAsync(AiReadingScope.ForSelection(FakeMailbox.Thread, message, "text of the"), Chinese, Token);

        AiTaskSource.SelectionSource source = Assert.IsType<AiTaskSource.SelectionSource>(request.Definition.Source);
        Assert.Equal(message, source.Message.Message);
        Assert.Equal(AiOutboundContent.MessageText | AiOutboundContent.Selection, request.Definition.Content);
        Assert.StartsWith("scope=selection;", request.Definition.OutputOptions, StringComparison.Ordinal);
        Assert.Contains("<selection id=\"m1\">", Assert.Single(request.Preview.Segments).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_cached_summary_of_a_thread_is_found_without_running_anything()
    {
        AddModel();
        MessageId message = Mailbox.Add("Hello.");
        await SeedAsync(message);
        Adapter.Default = Respond(SegmentSummary);

        Assert.Null(await _assistant.FindCachedSummaryAsync(FakeMailbox.Thread, Chinese, Token));
        await Run(await _assistant.PrepareSummaryAsync(AiReadingScope.ForThread(FakeMailbox.Thread), Chinese, Token));
        AiCachedSummary? cached = await _assistant.FindCachedSummaryAsync(FakeMailbox.Thread, Chinese, Token);

        Assert.NotNull(cached);
        Assert.Equal(message, Assert.Single(Assert.Single(cached.Summary.Points).Sources).Message);
        Assert.Null(await _assistant.FindCachedSummaryAsync(FakeMailbox.Thread, new AiReadingOptions(AiOutputLanguage.English), Token));
        Assert.Single(Adapter.Calls);

        Mailbox.Add(null, minute: 30);
        Assert.Null(await _assistant.FindCachedSummaryAsync(FakeMailbox.Thread, Chinese, Token));
        Assert.Empty(_inputs.Downloads!.Requests);
    }

    [Fact]
    public async Task Without_a_configured_model_preparing_fails_with_not_configured()
    {
        Mailbox.Add("Hello.");

        AiGatewayException exception = await Assert.ThrowsAsync<AiGatewayException>(() =>
            _assistant.PrepareSummaryAsync(AiReadingScope.ForThread(FakeMailbox.Thread), Chinese, Token));

        Assert.Equal(AiFailureReason.NotConfigured, exception.Failure.Reason);
        Assert.Null(await _assistant.FindCachedSummaryAsync(FakeMailbox.Thread, Chinese, Token));
    }

    /// <summary>結果快取記錄它的來源郵件，郵件與帳號要存在於資料庫。</summary>
    private Task SeedAsync(params MessageId[] messages) => _gateway.ExecuteAsync(
        "INSERT INTO account (id, address, display_name, identity_color, provider, sort_order, created_at) VALUES (3, 'me@example.com', 'Me', 1, 'imap', 0, 0);"
        + "INSERT INTO thread (id, account_id) VALUES (7, 3);"
        + string.Concat(messages.Select(m => $"INSERT INTO message (id, account_id, thread_id, identity_key, received_at) VALUES ({m.Value}, 3, 7, 'h:{m.Value}', 0);")));

    private async Task<AiTaskSnapshot> Run(AiReadingRequest request)
    {
        using IAiReadingRun run = await _assistant.StartAsync(request, Token);
        return await run.Task.Completion.WaitAsync(Token);
    }

    private void AddModel(int context = 100_000, int maxOutput = 1_000, AiModelCapabilities capabilities = AiModelCapabilities.Streaming | AiModelCapabilities.UsageReporting)
    {
        AiProviderSettings provider = _gateway.Settings.AddProvider(AiProviderKind.OpenAiCompatible, "Local", "http://127.0.0.1:11434/v1", apiKey: null);
        AiModelProfile profile = _gateway.Settings.AddModel(new AiModelProfileDraft(provider.Id, "local-model", "Local model", context, maxOutput, capabilities));
        _gateway.Settings.SetDefaultModel(profile.Id);
    }

    private AiModelProfile AddAnthropicModel()
    {
        AiProviderSettings provider = _gateway.Settings.AddProvider(AiProviderKind.Anthropic, "Claude", "http://127.0.0.1:8099", apiKey: null);
        AiModelProfile profile = _gateway.Settings.AddModel(new AiModelProfileDraft(
            provider.Id, "claude-test", "Claude", 100_000, 1_000, AiModelCapabilities.Streaming, SupportsEffort: true));
        _gateway.Settings.SetDefaultModel(profile.Id);
        return profile;
    }

    private static FakeBehavior Respond(Func<FakeCall, string> reply) => (call, cancellationToken) => FakeAiAdapter.Reply(reply(call))(call, cancellationToken);

    private static string UserText(FakeCall call) => string.Concat(call.Request.Messages[^1].Content.OfType<AiTextContent>().Select(t => t.Text));

    private static bool IsCombine(FakeCall call) => UserText(call).StartsWith("Partial results of the", StringComparison.Ordinal);

    private static List<string> Codes(FakeCall call) => [.. EmailCode().Matches(UserText(call)).Select(m => m.Groups[1].Value)];

    /// <summary>每封郵件一個重點，來源是它的代號。</summary>
    private static string SegmentSummary(FakeCall call) => Summary([.. Codes(call)]);

    /// <summary>彙整：取各段結果中的代號，每個代號一個重點。</summary>
    private static string CombinedSummary(FakeCall call) => Summary([.. SourceCode().Matches(UserText(call)).Select(m => m.Groups[1].Value).Distinct()]);

    private static string Summary(params string[] codes) =>
        "{\"points\":[" + string.Join(',', codes.Select(c => $"{{\"text\":\"Point from {c}\",\"sources\":[\"{c}\"]}}"))
        + "],\"asks\":[],\"needsAction\":\"no\",\"reason\":\"Nothing to do.\"}";

    [GeneratedRegex("<email id=\"(m\\d+)\">")]
    private static partial Regex EmailCode();

    [GeneratedRegex("\"sources\":\\[\"(m\\d+)\"\\]")]
    private static partial Regex SourceCode();
}
