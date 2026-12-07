using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Ai.Reading;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Ai.Reading;

/// <summary>
/// 閱讀助手的面板：結果綁定建立時的來源（切換郵件時進行中的任務繼續、結果不顯示在新的郵件、回到原郵件時顯示）、
/// 狀態與原因、頁尾的費用、先前的結果、檢視就是送出的請求，以及結果的動作只經由交接的一方。
/// </summary>
public sealed class AiReadingAssistantViewModelTests : IDisposable
{
    private readonly ReadingAssistantHarness _harness = new();

    private AiReadingAssistantViewModel Panel => _harness.Panel;

    private FakeReadingAssistant Assistant => _harness.Assistant;

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task Switching_mail_while_a_task_runs_keeps_it_running_and_its_result_appears_only_on_its_own_mail()
    {
        _harness.Source.Show(ReadingData.First);
        Panel.Open();
        await Panel.RunCommand.ExecuteAsync(null);
        AiReadingResultViewModel first = Panel.Result!;
        FakeReadingRun run = Assistant.LastRun;
        run.FakeTask.Publish(ReadingData.Snapshot(AiTaskState.Running, "{\"points\""));

        _harness.Source.Show(ReadingData.Second);

        // 新的郵件上沒有舊的結果，任務沒有被取消、也沒有停止追蹤
        Assert.Null(Panel.Result);
        Assert.Equal(0, run.FakeTask.Cancels);
        Assert.False(run.Disposed);

        Assistant.Summary = Summary("對方希望延期");
        run.FakeTask.Publish(ReadingData.Snapshot(AiTaskState.Completed, "{}") with { FinishedAt = FixedTimeProvider.Thursday });

        Assert.Null(Panel.Result);
        Assert.Equal(AiReadingStatus.Completed, first.Status);

        _harness.Source.Show(ReadingData.First);

        Assert.Same(first, Panel.Result);
        Assert.Equal("對方希望延期", Assert.Single(first.Points).Text);
    }

    [Fact]
    public async Task A_result_that_finishes_after_switching_mail_is_not_shown_on_the_new_mail_even_after_running_there()
    {
        _harness.Source.Show(ReadingData.First);
        await Panel.RunCommand.ExecuteAsync(null);
        FakeReadingRun firstRun = Assistant.LastRun;

        _harness.Source.Show(ReadingData.Second);
        Panel.SelectedAction = Panel.Actions.Single(option => option.Value == AiAction.ExtractTodos);
        await Panel.RunCommand.ExecuteAsync(null);
        AiReadingResultViewModel second = Panel.Result!;

        firstRun.FakeTask.Publish(ReadingData.Snapshot(AiTaskState.Completed) with { FinishedAt = FixedTimeProvider.Thursday });

        Assert.Same(second, Panel.Result);
        Assert.Equal(ReadingData.Second, Panel.Result!.Thread);
        Assert.Equal(AiAction.ExtractTodos, Panel.Result.Action);
    }

    [Fact]
    public async Task The_preview_is_the_request_that_is_sent_and_changing_an_option_discards_it()
    {
        _harness.Source.Show(ReadingData.First);

        await Panel.PreviewCommand.ExecuteAsync(null);
        AiReadingPreviewViewModel preview = Panel.Preview!;

        Assert.Equal("端點：http://127.0.0.1:11434/v1/chat/completions（本機）", preview.EndpointText);
        Assert.Equal("模型：Llama 3（llama3）", preview.ModelText);
        Assert.Contains("<email id=\"m1\">Hello</email>", preview.Text, StringComparison.Ordinal);
        Assert.Contains("# Instructions", preview.Text, StringComparison.Ordinal);

        await Panel.RunCommand.ExecuteAsync(null);

        Assert.Same(preview.Request, Assistant.LastRun.Request);
        Assert.Equal(["prepare Summarize", "start Summarize"], Assistant.Calls.Where(call => !call.StartsWith("find", StringComparison.Ordinal)));

        await Panel.PreviewCommand.ExecuteAsync(null);
        Panel.SelectedScope = Panel.Scopes.Single(option => option.Value == AiReadingScopeKind.Message);

        Assert.Null(Panel.Preview);
    }

    [Fact]
    public async Task An_incomplete_result_shows_its_items_with_every_gap_and_reason()
    {
        _harness.Source.Show(ReadingData.First);
        await Panel.RunCommand.ExecuteAsync(null);
        Assistant.Summary = Summary("重點一");

        Assistant.LastRun.FakeTask.Publish(ReadingData.Snapshot(AiTaskState.Incomplete) with
        {
            Gaps =
            [
                new AiTaskGap(AiGapKind.OutputTruncated),
                new AiTaskGap(AiGapKind.SourceGap) { Source = new AiSourceGap(AiSourceGapKind.MissingBody, [new MessageId(5), new MessageId(6)]) },
                new AiTaskGap(AiGapKind.SourceChanged),
            ],
            FinishedAt = FixedTimeProvider.Thursday,
        });

        AiReadingResultViewModel result = Panel.Result!;
        Assert.Equal(AiReadingStatus.Incomplete, result.Status);
        Assert.Equal("未完整", result.StatusText);
        Assert.Equal(["輸出達到長度上限而被截斷。", "2 封郵件的內文還沒有下載，沒有送出。", "之後有新郵件，結果不包含它。"], result.Reasons);
        Assert.Equal("重點一", Assert.Single(result.Points).Text);
    }

    [Fact]
    public async Task A_failure_shows_its_reason_and_no_result()
    {
        _harness.Source.Show(ReadingData.First);
        await Panel.RunCommand.ExecuteAsync(null);
        Assistant.Summary = Summary("不應顯示");

        Assistant.LastRun.FakeTask.Publish(ReadingData.Snapshot(AiTaskState.Failed) with
        {
            Failures = [new AiFailure(AiFailureReason.ModelNotFound)],
            FinishedAt = FixedTimeProvider.Thursday,
        });

        AiReadingResultViewModel result = Panel.Result!;
        Assert.Equal(AiReadingStatus.Failed, result.Status);
        Assert.Equal([AiText.Failure(new AiFailure(AiFailureReason.ModelNotFound), _harness.Time)], result.Reasons);
        Assert.Empty(result.Points);
        Assert.True(Panel.RunCommand.CanExecute(null));
    }

    [Fact]
    public async Task Unknown_cost_is_shown_as_unknown_and_never_as_zero()
    {
        _harness.Source.Show(ReadingData.First);
        await Panel.RunCommand.ExecuteAsync(null);
        Assistant.Summary = Summary("重點");

        Assistant.LastRun.FakeTask.Publish(ReadingData.Snapshot(AiTaskState.Completed) with
        {
            Usage = new AiUsageTotals(1_200, 80, null),
            Model = new AiTaskModel(new AiModelProfileId("model"), 1, "llama3", "Llama 3", null),
            FinishedAt = FixedTimeProvider.Thursday,
        });

        string footer = Panel.Result!.FooterText!;
        Assert.Contains("費用未知", footer, StringComparison.Ordinal);
        Assert.Contains("輸入 1,200、輸出 80 token", footer, StringComparison.Ordinal);
        Assert.Contains("Llama 3", footer, StringComparison.Ordinal);
        Assert.DoesNotContain("US$0", footer, StringComparison.Ordinal);
        Assert.False(Panel.Result.IsPrevious);
    }

    [Fact]
    public async Task A_cached_result_is_marked_as_an_earlier_result_with_its_time_and_model()
    {
        _harness.Source.Show(ReadingData.First);
        await Panel.RunCommand.ExecuteAsync(null);
        Assistant.Summary = Summary("重點");
        DateTimeOffset earlier = FixedTimeProvider.Thursday.AddDays(-2);

        Assistant.LastRun.FakeTask.Publish(ReadingData.Snapshot(AiTaskState.Completed) with
        {
            Cached = new AiCachedResultInfo(earlier, "Claude", "claude-opus-5-5", new AiUsageTotals(300, 40, 0.0123m)),
            FinishedAt = FixedTimeProvider.Thursday,
        });

        AiReadingResultViewModel result = Panel.Result!;
        Assert.True(result.IsPrevious);
        Assert.Equal($"先前的結果（{AiText.LocalTime(earlier, _harness.Time)}，Claude）", result.PreviousText);
        Assert.Contains("US$0.0123", result.FooterText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Preparing_problems_are_shown_as_failures_with_their_reasons()
    {
        _harness.Source.Show(ReadingData.First);
        Assistant.PrepareFailure = new AiReadingException(AiReadingProblem.NoContent);

        await Panel.RunCommand.ExecuteAsync(null);

        Assert.Equal(AiReadingStatus.Failed, Panel.Result!.Status);
        Assert.Equal(["範圍內的郵件都還沒有內文，沒有可以送出的內容。"], Panel.Result.Reasons);

        Assistant.PrepareFailure = new AiGatewayException(new AiFailure(AiFailureReason.NotConfigured));
        await Panel.RunCommand.ExecuteAsync(null);

        Assert.Equal([AiText.Failure(new AiFailure(AiFailureReason.NotConfigured), _harness.Time)], Panel.Result.Reasons);
        Assert.DoesNotContain(Assistant.Calls, call => call.StartsWith("start", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_configured_ai_the_panel_explains_it_offers_set_up_and_cannot_run()
    {
        _harness.Source.Show(ReadingData.First);
        _harness.Availability.IsConfigured = false;

        Assert.False(Panel.IsAvailable);
        Assert.Equal("尚未設定 AI", Panel.UnavailableText);
        Assert.False(Panel.RunCommand.CanExecute(null));
        Assert.False(Panel.PreviewCommand.CanExecute(null));

        Panel.SetUpCommand.Execute(null);

        Assert.Equal(["openSettings"], _harness.Availability.Calls);
        await Panel.RunCommand.ExecuteAsync(null);
        Assert.Empty(Assistant.Calls);
    }

    [Fact]
    public async Task Cancelling_while_running_cancels_the_task_and_shows_it_was_cancelled()
    {
        _harness.Source.Show(ReadingData.First);
        Panel.SelectedAction = Panel.Actions.Single(option => option.Value == AiAction.Translate);
        await Panel.RunCommand.ExecuteAsync(null);
        AiReadingResultViewModel result = Panel.Result!;
        Assistant.LastRun.FakeTask.Publish(ReadingData.Snapshot(AiTaskState.Running, "第一段"));

        Assert.Equal("第一段", result.StreamingText);
        Assert.True(result.CancelCommand.CanExecute(null));

        result.CancelCommand.Execute(null);

        Assert.Equal(1, Assistant.LastRun.FakeTask.Cancels);
        Assert.Equal(AiReadingStatus.Cancelled, result.Status);
        Assert.Equal(["你取消了這次執行。"], result.Reasons);
        Assert.Equal("第一段", result.StreamingText);
    }

    [Fact]
    public async Task Structured_actions_show_progress_while_running_instead_of_raw_output()
    {
        _harness.Source.Show(ReadingData.First);
        await Panel.RunCommand.ExecuteAsync(null);

        Assistant.LastRun.FakeTask.Publish(ReadingData.Snapshot(AiTaskState.Running, "{\"points\":["));

        Assert.Null(Panel.Result!.StreamingText);
        Assert.Equal("已收到 11 個字元", Panel.Result.ProgressText);
        Assert.Equal("執行中", Panel.Result.StatusText);
    }

    [Fact]
    public async Task Retry_runs_the_same_request_again_without_reading_the_cache()
    {
        _harness.Source.Show(ReadingData.First);
        Panel.SelectedScope = Panel.Scopes.Single(option => option.Value == AiReadingScopeKind.Message);
        await Panel.RunCommand.ExecuteAsync(null);
        Assistant.LastRun.FakeTask.Publish(ReadingData.Snapshot(AiTaskState.Failed) with { Failures = [new AiFailure(AiFailureReason.Network)] });

        Panel.Result!.RetryCommand.Execute(null);
        await Panel.CurrentRun;

        Assert.Equal(2, Assistant.Prepared.Count);
        Assert.True(Assistant.Prepared[0].Options.ReadCache);
        Assert.False(Assistant.Prepared[1].Options.ReadCache);
        Assert.Equal(Assistant.Prepared[0].Scope, Assistant.Prepared[1].Scope);
        Assert.Equal(AiReadingStatus.Queued, Panel.Result!.Status);
    }

    [Fact]
    public async Task New_mail_after_the_result_is_marked_and_can_be_run_again()
    {
        _harness.Source.Show(ReadingData.First);
        await Panel.RunCommand.ExecuteAsync(null);
        Assistant.Summary = Summary("重點");
        Assistant.LastRun.FakeTask.Publish(ReadingData.Snapshot(AiTaskState.Completed));

        Assistant.LastRun.RaiseNewerMessages();

        Assert.True(Panel.Result!.HasNewerMessages);
        Assert.Equal("之後有新郵件，結果不包含它。", Panel.Result.NewerMessagesText);

        Panel.Result.RerunCommand.Execute(null);
        await Panel.CurrentRun;

        Assert.Equal(2, Assistant.Runs.Count);
        Assert.True(Assistant.Prepared[1].Options.ReadCache);
    }

    [Fact]
    public async Task Opening_with_a_selection_uses_the_selected_text_of_the_focused_message()
    {
        _harness.Source.Show(ReadingData.First);
        _harness.Source.FocusedMessage = new MessageId(55);

        Panel.OpenWithSelection("請在週五前回覆報價");
        await Panel.RunCommand.ExecuteAsync(null);

        Assert.True(Panel.IsOpen);
        Assert.True(Panel.IsSelectionScope);
        Assert.Equal("選取的文字：「請在週五前回覆報價」", Panel.SelectionText);
        AiReadingScope scope = Assistant.Prepared[0].Scope;
        Assert.Equal(AiReadingScopeKind.Selection, scope.Kind);
        Assert.Equal(new MessageId(55), scope.Message);
        Assert.Equal("請在週五前回覆報價", scope.SelectedText);

        // 選取屬於那個討論串：換到別的討論串時範圍回到整串
        _harness.Source.Show(ReadingData.Second);
        Assert.False(Panel.HasSelection);
        Assert.Equal(AiReadingScopeKind.Thread, Panel.SelectedScope.Value);
    }

    [Fact]
    public async Task Questions_carry_the_earlier_answers_of_the_same_thread_only()
    {
        _harness.Source.Show(ReadingData.First);
        Panel.SelectedAction = Panel.Actions.Single(option => option.Value == AiAction.AskThread);

        Assert.False(Panel.RunCommand.CanExecute(null));
        Panel.Question = "誰負責報價？";
        await Panel.RunCommand.ExecuteAsync(null);
        Assistant.Answer = new AiThreadAnswer("林小姐負責 [m1]。", [new AiCitation("m1", ReadingData.MessageOf(ReadingData.First))], []);
        Assistant.LastRun.FakeTask.Publish(ReadingData.Snapshot(AiTaskState.Completed, "林小姐負責 [m1]。"));

        Assert.Equal(string.Empty, Panel.Question);
        Assert.Equal("問題：誰負責報價？", Panel.Result!.QuestionText);
        Assert.Equal("林小姐負責 [m1]。", Panel.Result.AnswerText);

        Panel.Question = "期限呢？";
        await Panel.RunCommand.ExecuteAsync(null);

        Assert.Equal("期限呢？", Assistant.Prepared[1].Question);
        Assert.Equal([new AiThreadExchange("誰負責報價？", "林小姐負責 [m1]。")], Assistant.Prepared[1].History);

        _harness.Source.Show(ReadingData.Second);
        Panel.Question = "第三個問題";
        await Panel.RunCommand.ExecuteAsync(null);

        Assert.Empty(Assistant.Prepared[2].History);
    }

    [Fact]
    public async Task Citations_in_an_answer_resolve_only_codes_that_were_sent_and_reveal_their_message()
    {
        _harness.Source.Show(ReadingData.First);
        Panel.SelectedAction = Panel.Actions.Single(option => option.Value == AiAction.AskThread);
        Panel.Question = "摘要";
        await Panel.RunCommand.ExecuteAsync(null);
        Assistant.Answer = new AiThreadAnswer("見 [m1] 與 [m7]", [new AiCitation("m1", ReadingData.MessageOf(ReadingData.First))], ["m7"]);
        Assistant.LastRun.FakeTask.Publish(ReadingData.Snapshot(AiTaskState.Completed, "見 [m1] 與 [m7]"));
        AiReadingResultViewModel result = Panel.Result!;

        AiCitationInfo valid = result.ResolveCitation("M01#2")!;
        AiCitationInfo invalid = result.ResolveCitation("m7")!;

        Assert.True(valid.IsValid);
        Assert.Equal("m1", valid.Label);
        Assert.Equal(ReadingData.MessageOf(ReadingData.First), valid.Message);
        Assert.StartsWith("林小姐，", valid.Description, StringComparison.Ordinal);
        Assert.False(invalid.IsValid);
        Assert.Null(invalid.Message);
        Assert.Equal("回答中有無效的引用：m7", result.InvalidCitationsText);

        result.CitationCommand.Execute(valid.Message);
        Assert.Single(result.Sources).RevealCommand.Execute(null);

        Assert.Equal([ReadingData.MessageOf(ReadingData.First), ReadingData.MessageOf(ReadingData.First)], _harness.Source.Revealed);
    }

    [Fact]
    public async Task Snoozing_a_todo_only_opens_the_snooze_picker_through_the_handoff()
    {
        _harness.Source.Show(ReadingData.First);
        Panel.SelectedAction = Panel.Actions.Single(option => option.Value == AiAction.ExtractTodos);
        await Panel.RunCommand.ExecuteAsync(null);
        MessageId source = ReadingData.MessageOf(ReadingData.First);
        Assistant.Todos = new AiTodoResult(
        [
            new AiTodoItem("回覆報價", "林小姐", "12月30日", new DateOnly(2026, 12, 30), "請在 12月30日 前回覆", [new AiCitation("m1", source)], AiItemMarks.None),
            new AiTodoItem("確認場地", null, "盡快", null, "盡快確認場地", [], AiItemMarks.DueNotResolved | AiItemMarks.NoSource),
        ]);
        Assistant.LastRun.FakeTask.Publish(ReadingData.Snapshot(AiTaskState.Completed));

        IReadOnlyList<AiTodoItemViewModel> todos = Panel.Result!.Todos;
        todos[0].SnoozeCommand.Execute(null);
        todos[1].SnoozeCommand.Execute(null);

        Assert.Equal(["snooze 10 2026-12-30", "snooze 10 none"], _harness.Handoff.Calls);
        Assert.Equal("稍後處理到期限", todos[0].SnoozeText);
        Assert.Equal("稍後處理…", todos[1].SnoozeText);
        Assert.Equal("負責人：林小姐", todos[0].OwnerText);
        Assert.StartsWith("期限：", todos[0].DueText, StringComparison.Ordinal);
        Assert.EndsWith("（原文：12月30日）", todos[0].DueText, StringComparison.Ordinal);
        Assert.Equal("期限：未提供明確日期", todos[1].DueText);
        Assert.Equal(["沒有來源", "未提供明確日期"], todos[1].Marks);
        Assert.Equal("m1", Assert.Single(todos[0].Sources).Code);
    }

    [Fact]
    public async Task A_suggested_reply_goes_into_a_reply_draft_only_through_the_handoff()
    {
        _harness.Source.Show(ReadingData.First);
        Panel.SelectedAction = Panel.Actions.Single(option => option.Value == AiAction.SuggestReplies);
        await Panel.RunCommand.ExecuteAsync(null);
        Assistant.Replies = new AiReplySuggestionsResult([new AiReplySuggestion(AiReplyTone.Friendly, "好的，週五前回覆。")]);
        Assistant.LastRun.FakeTask.Publish(ReadingData.Snapshot(AiTaskState.Completed));

        AiReplySuggestionViewModel reply = Assert.Single(Panel.Result!.Replies);
        await reply.InsertCommand.ExecuteAsync(null);
        reply.CopyCommand.Execute(null);

        Assert.Equal("友善", reply.ToneText);
        Assert.Equal([$"reply {ReadingData.MessageOf(ReadingData.First).Value} 好的，週五前回覆。"], _harness.Handoff.Calls);
        Assert.Equal(["好的，週五前回覆。"], _harness.Clipboard.Texts);
    }

    [Fact]
    public void Without_a_handoff_the_result_actions_are_not_offered()
    {
        using var harness = new ReadingAssistantHarness(withHandoff: false);
        harness.Source.Show(ReadingData.First);
        harness.Panel.SelectedAction = harness.Panel.Actions.Single(option => option.Value == AiAction.SuggestReplies);
        harness.Panel.RunCommand.Execute(null);
        harness.Assistant.Replies = new AiReplySuggestionsResult([new AiReplySuggestion(AiReplyTone.Formal, "收到。")]);
        harness.Assistant.LastRun.FakeTask.Publish(ReadingData.Snapshot(AiTaskState.Completed));

        AiReplySuggestionViewModel reply = Assert.Single(harness.Panel.Result!.Replies);
        Assert.False(reply.CanInsert);
        Assert.False(reply.InsertCommand.CanExecute(null));
    }

    [Fact]
    public async Task Opening_the_panel_shows_a_cached_summary_without_running_anything()
    {
        MessageId message = ReadingData.MessageOf(ReadingData.First);
        _harness.Threads.Threads[ReadingData.First] = ReadingData.Thread(ReadingData.First, ReadingData.Message(message.Value, "lin@example.com", "Hello"));
        _harness.Assistant.CachedSummaries[ReadingData.First] = new AiCachedSummary(
            Summary("快取的重點", message),
            new AiCachedResult("{}", FixedTimeProvider.Thursday.AddHours(-3), new AiModelProfileId("model"), 1, "Llama 3", null, new AiUsageTotals(10, 5, null)));
        _harness.Source.Show(ReadingData.First);

        Panel.Open();
        await Panel.CurrentCachedLookup;

        AiReadingResultViewModel result = Panel.Result!;
        Assert.True(result.IsPrevious);
        Assert.Equal(AiReadingStatus.Completed, result.Status);
        Assert.Equal("快取的重點", Assert.Single(result.Points).Text);
        Assert.Equal("m1", Assert.Single(result.Sources).Code);
        Assert.Contains("費用未知", result.FooterText, StringComparison.Ordinal);
        Assert.Equal(["findCachedSummary 10"], Assistant.Calls);
    }

    [Fact]
    public async Task Copy_puts_the_result_as_plain_text_on_the_clipboard()
    {
        _harness.Source.Show(ReadingData.First);
        await Panel.RunCommand.ExecuteAsync(null);
        Assistant.Summary = new AiSummaryResult(
            [new AiSourcedText("重點一", [new AiCitation("m1", ReadingData.MessageOf(ReadingData.First))], AiItemMarks.None)],
            [new AiSourcedText("請回覆", [], AiItemMarks.NoSource)],
            AiNeedsAction.Yes,
            "對方在等");
        Assistant.LastRun.FakeTask.Publish(ReadingData.Snapshot(AiTaskState.Completed));

        Panel.Result!.CopyCommand.Execute(null);

        Assert.Equal("- 重點一 [m1]\n對方的要求\n- 請回覆\n需要你處理", Assert.Single(_harness.Clipboard.Texts));
        Assert.Equal("已複製", Panel.Result.CopyStatus);
        Assert.Equal(["沒有來源"], Panel.Result.Asks[0].Marks);
        Assert.Equal("理由：對方在等", Panel.Result.NeedsActionReason);
    }

    [Fact]
    public async Task The_model_choices_start_with_the_action_default_and_the_choice_is_sent()
    {
        _harness.Source.Show(ReadingData.First);

        Assert.Equal("動作的預設（llama3）", Panel.Models[0].Text);
        Panel.SelectedModel = Panel.Models[1];
        Panel.SelectedAction = Panel.Actions.Single(option => option.Value == AiAction.Translate);
        Panel.SelectedTargetLanguage = Panel.TargetLanguages.Single(option => option.Value == "ja");
        await Panel.RunCommand.ExecuteAsync(null);

        AiReadingOptions options = Assistant.Prepared[0].Options;
        Assert.Equal(Panel.Models[1].Value, options.Model);
        Assert.Equal("ja", options.Language.Tag);
    }

    [Fact]
    public void Toggle_opens_and_closes_and_closing_keeps_the_question()
    {
        _harness.Source.Show(ReadingData.First);
        Panel.Question = "還沒送出的問題";

        Panel.Toggle();
        Assert.True(Panel.IsOpen);
        Panel.Toggle();

        Assert.False(Panel.IsOpen);
        Assert.Equal("還沒送出的問題", Panel.Question);
    }

    private static AiSummaryResult Summary(string point, MessageId? message = null) => new(
        [new AiSourcedText(point, [new AiCitation("m1", message ?? ReadingData.MessageOf(ReadingData.First))], AiItemMarks.None)],
        [],
        AiNeedsAction.Unclear,
        string.Empty);
}
