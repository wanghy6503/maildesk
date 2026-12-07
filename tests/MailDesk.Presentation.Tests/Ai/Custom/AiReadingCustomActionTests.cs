using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Presentation.Ai.Reading;
using MailDesk.Presentation.Tests.Ai.Reading;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Ai.Custom;

/// <summary>
/// 閱讀助手中的自訂動作：動作清單在內建的動作之後只列出適用於目前範圍的自訂動作（依設定的順序），
/// 設定改變時重新列出；執行時由自訂動作的服務準備，結果只是文字或建議回覆。
/// </summary>
public sealed class AiReadingCustomActionTests : IDisposable
{
    private static readonly string[] BuiltIn = ["摘要", "翻譯", "擷取待辦", "建議回覆", "提問"];

    private readonly ReadingAssistantHarness _harness = new();
    private readonly FakeCustomActionService _custom = new();
    private AiReadingAssistantViewModel? _panel;

    private AiReadingAssistantViewModel Panel => _panel ??= new AiReadingAssistantViewModel(_harness.Services with { CustomActions = _custom }, _harness.Source);

    public void Dispose()
    {
        _panel?.Dispose();
        _harness.Dispose();
    }

    [Fact]
    public void Only_the_custom_actions_for_the_current_scope_follow_the_built_in_actions()
    {
        _harness.Settings.SeedCustomAction("會議決定", AiCustomActionScopes.Thread);
        _harness.Settings.SeedCustomAction("重點句", AiCustomActionScopes.Message | AiCustomActionScopes.Selection);
        _harness.Settings.SeedCustomAction("改正式", AiCustomActionScopes.Draft);
        _harness.Settings.SeedCustomAction("整串待辦", AiCustomActionScopes.Thread | AiCustomActionScopes.Draft);

        Assert.Equal(AiReadingScopeKind.Thread, Panel.SelectedScope.Value);
        Assert.Equal([.. BuiltIn, "會議決定", "整串待辦"], Panel.Actions.Select(option => option.Text));
        Assert.All(Panel.Actions.Skip(BuiltIn.Length), option => Assert.Equal(AiAction.CustomAction, option.Value));

        Panel.SelectedScope = Panel.Scopes.Single(option => option.Value == AiReadingScopeKind.Message);
        Assert.Equal([.. BuiltIn, "重點句"], Panel.Actions.Select(option => option.Text));

        Panel.SelectedScope = Panel.Scopes.Single(option => option.Value == AiReadingScopeKind.Selection);
        Assert.Equal([.. BuiltIn, "重點句"], Panel.Actions.Select(option => option.Text));
        Assert.DoesNotContain(Panel.Actions, option => option.Text == "改正式");
    }

    [Fact]
    public void Without_the_custom_action_service_only_the_built_in_actions_are_listed()
    {
        _harness.Settings.SeedCustomAction("會議決定", AiCustomActionScopes.Thread);
        _harness.Settings.Replace(settings => settings);

        Assert.Equal(BuiltIn, _harness.Panel.Actions.Select(option => option.Text));
    }

    [Fact]
    public void The_list_follows_changes_to_the_settings_and_a_selected_action_that_no_longer_applies_returns_to_the_summary()
    {
        AiCustomAction decisions = _harness.Settings.SeedCustomAction("會議決定", AiCustomActionScopes.Thread);
        Panel.SelectedAction = Panel.Actions.Single(option => option.Text == "會議決定");

        AiCustomAction added = AiCustomActionRules.Build(_harness.Settings.Current, new AiCustomActionDraft("列出日期", "List the dates.", AiCustomActionScopes.Thread, AiCustomActionOutput.Text), AiCustomActionId.New(), 1);
        _harness.Settings.Replace(settings => settings with
        {
            CustomActions = [added, decisions with { Instructions = "List the decisions and owners.", Version = 2 }],
        });

        Assert.Equal([.. BuiltIn, "列出日期", "會議決定"], Panel.Actions.Select(option => option.Text));
        Assert.Equal("List the decisions and owners.", Panel.SelectedAction.Custom!.Instructions);
        Assert.Same(Panel.Actions[^1], Panel.SelectedAction);

        _harness.Settings.Replace(settings => settings with { CustomActions = [added, decisions with { Scopes = AiCustomActionScopes.Draft, Version = 3 }] });

        Assert.Equal([.. BuiltIn, "列出日期"], Panel.Actions.Select(option => option.Text));
        Assert.Equal(AiAction.Summarize, Panel.SelectedAction.Value);
        Assert.Null(Panel.SelectedAction.Custom);
    }

    [Fact]
    public void Changing_to_a_scope_where_the_selected_action_does_not_apply_returns_to_the_summary()
    {
        _harness.Settings.SeedCustomAction("會議決定", AiCustomActionScopes.Thread);
        Panel.SelectedAction = Panel.Actions.Single(option => option.Text == "會議決定");

        Panel.SelectedScope = Panel.Scopes.Single(option => option.Value == AiReadingScopeKind.Message);

        Assert.Equal(AiAction.Summarize, Panel.SelectedAction.Value);
        Assert.Equal(BuiltIn, Panel.Actions.Select(option => option.Text));
    }

    [Fact]
    public void The_default_model_shown_is_the_model_of_the_custom_action()
    {
        AiModelProfile other = _harness.Settings.SeedModel(new AiProviderId("local"), "qwen3");
        _harness.Settings.SeedCustomAction("會議決定", AiCustomActionScopes.Thread, model: other.Id);

        Assert.Equal("動作的預設（llama3）", Panel.Models[0].Text);
        Panel.SelectedAction = Panel.Actions.Single(option => option.Text == "會議決定");

        Assert.Equal("動作的預設（qwen3）", Panel.Models[0].Text);
    }

    [Fact]
    public async Task Running_a_text_action_is_prepared_by_the_custom_action_service_and_shows_its_text_with_sources()
    {
        AiCustomAction action = _harness.Settings.SeedCustomAction("會議決定", AiCustomActionScopes.Thread);
        _harness.Source.Show(ReadingData.First);
        Panel.SelectedAction = Panel.Actions.Single(option => option.Text == "會議決定");

        await Panel.RunCommand.ExecuteAsync(null);
        AiReadingResultViewModel result = Panel.Result!;
        _custom.Text = new AiThreadAnswer("週五上線 [m1]。", [new AiCitation("m1", ReadingData.MessageOf(ReadingData.First))], []);
        _harness.Assistant.LastRun.FakeTask.Publish(ReadingData.Snapshot(AiTaskState.Completed, "週五上線 [m1]。") with { FinishedAt = FixedTimeProvider.Thursday });

        (AiCustomAction prepared, AiReadingScope scope, _) = Assert.Single(_custom.Prepared);
        Assert.Equal(action, prepared);
        Assert.Equal(AiReadingScopeKind.Thread, scope.Kind);
        Assert.Equal(ReadingData.First, scope.Thread);
        Assert.Equal(["start CustomAction"], _harness.Assistant.Calls.Where(call => !call.StartsWith("find", StringComparison.Ordinal)));
        Assert.Equal(AiAction.CustomAction, result.Action);
        Assert.Equal("會議決定　·　整串", result.Title);
        Assert.True(result.IsAnswer);
        Assert.False(result.IsReplies);
        Assert.Equal(AiReadingStatus.Completed, result.Status);
        Assert.Equal("週五上線 [m1]。", result.AnswerText);
        Assert.Contains("parseText", _custom.Calls);
        Assert.Empty(_harness.Handoff.Calls);
    }

    [Fact]
    public async Task An_empty_text_result_says_that_nothing_was_produced()
    {
        _harness.Settings.SeedCustomAction("會議決定", AiCustomActionScopes.Thread);
        _harness.Source.Show(ReadingData.First);
        Panel.SelectedAction = Panel.Actions.Single(option => option.Text == "會議決定");

        await Panel.RunCommand.ExecuteAsync(null);
        _harness.Assistant.LastRun.FakeTask.Publish(ReadingData.Snapshot(AiTaskState.Completed) with { FinishedAt = FixedTimeProvider.Thursday });

        Assert.Null(Panel.Result!.AnswerText);
        Assert.Equal("沒有產生任何結果。", Panel.Result.EmptyText);
    }

    [Fact]
    public async Task A_reply_suggestion_action_shows_replies_that_go_into_a_reply_draft_only_through_the_handoff()
    {
        _harness.Settings.SeedCustomAction("婉拒", AiCustomActionScopes.Thread, AiCustomActionOutput.ReplySuggestions, "Decline politely.");
        _harness.Source.Show(ReadingData.First);
        Panel.SelectedAction = Panel.Actions.Single(option => option.Text == "婉拒");

        await Panel.RunCommand.ExecuteAsync(null);
        _custom.Replies = new AiReplySuggestionsResult([new AiReplySuggestion(AiReplyTone.Formal, "謝謝邀請，這次無法參加。")]);
        _harness.Assistant.LastRun.FakeTask.Publish(ReadingData.Snapshot(AiTaskState.Completed) with { FinishedAt = FixedTimeProvider.Thursday });

        AiReadingResultViewModel result = Panel.Result!;
        Assert.True(result.IsReplies);
        Assert.False(result.IsAnswer);
        Assert.Equal("婉拒　·　整串", result.Title);
        Assert.Contains("parseReplies", _custom.Calls);
        AiReplySuggestionViewModel reply = Assert.Single(result.Replies);
        Assert.Empty(_harness.Handoff.Calls);

        await reply.InsertCommand.ExecuteAsync(null);

        Assert.Equal([$"reply {ReadingData.MessageOf(ReadingData.First).Value} 謝謝邀請，這次無法參加。"], _harness.Handoff.Calls);
    }
}
