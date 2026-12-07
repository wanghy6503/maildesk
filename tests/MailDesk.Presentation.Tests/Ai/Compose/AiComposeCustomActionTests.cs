using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Compose;
using MailDesk.Core.Ai.Custom;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Ai.Compose;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Compose.Editor;
using MailDesk.Presentation.Tests.Compose.Editor;
using static MailDesk.Presentation.Tests.Ai.Compose.AssistantTest;
using static MailDesk.Presentation.Tests.Compose.ComposeTest;

namespace MailDesk.Presentation.Tests.Ai.Compose;

/// <summary>
/// 撰寫助手中的自訂動作：AI 選單只列出適用於草稿的自訂動作，設定改變時重新列出；執行時由自訂動作的服務建構請求（送出的就是預覽的請求），
/// 結果以撰寫助手的建議呈現，與改寫一樣綁定讀出的範圍並由編輯器核對之後才取代；重新產生使用同一個自訂動作。
/// </summary>
public sealed class AiComposeCustomActionTests
{
    private readonly AssistantHarness _harness = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Only_the_custom_actions_for_drafts_are_listed_and_the_list_follows_changes_to_the_settings()
    {
        _harness.Settings.SeedCustomAction("會議決定", AiCustomActionScopes.Thread);
        AiCustomAction formal = _harness.Settings.SeedCustomAction("改正式", AiCustomActionScopes.Draft);
        _harness.Settings.SeedCustomAction("整串待辦", AiCustomActionScopes.Thread | AiCustomActionScopes.Draft);
        (_, _, AiComposeAssistantViewModel assistant) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        List<string?> changes = [];
        assistant.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        Assert.Equal(["改正式", "整串待辦"], assistant.CustomActions.Select(action => action.Name));

        AiCustomAction decline = AiCustomActionRules.Build(
            _harness.Settings.Current,
            new AiCustomActionDraft("婉拒", "Decline politely.", AiCustomActionScopes.Draft, AiCustomActionOutput.ReplySuggestions),
            AiCustomActionId.New(),
            1);
        _harness.Settings.Replace(settings => settings with { CustomActions = [decline, formal, formal with { Id = AiCustomActionId.New(), Name = "只給閱讀", Scopes = AiCustomActionScopes.Message }] });

        Assert.Equal(["婉拒", "改正式"], assistant.CustomActions.Select(action => action.Name));
        Assert.Contains(nameof(AiComposeAssistantViewModel.CustomActions), changes);
    }

    [Fact]
    public async Task Running_a_text_custom_action_sends_the_prepared_request_and_shows_a_diff_bound_to_the_range()
    {
        AiCustomAction action = _harness.Settings.SeedCustomAction("改正式", AiCustomActionScopes.Draft, instructions: "Make it formal.");
        (_, FakeComposeEditor editor, AiComposeAssistantViewModel assistant) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        editor.SelectionResult = Selection("我們明天 meeting\n");
        _harness.CustomActions.Text = "\r\n我們後天 meeting  ";

        await assistant.RunCustomAsync(action);

        (AiCustomDraftRequest request, AiOutputLanguage language) = Assert.Single(_harness.CustomActions.Prepared);
        Assert.Equal(action, request.Action);
        Assert.Equal(
            (new DraftId(1), 1L, "我們明天 meeting\n", true, (AccountId?)Work),
            (request.Input.Draft, request.Input.Revision, request.Input.Text, request.Input.IsSelection, request.Input.Account));
        Assert.Equal(AiOutputLanguage.TraditionalChinese, language);
        Assert.Same(request, Assert.Single(_harness.CustomActions.Started));
        Assert.All(request.Definition.Segments, segment => Assert.Empty(segment.Request.Tools));
        Assert.Empty(_harness.Assistant.Prepared);
        Assert.Empty(_harness.Assistant.Started);
        Assert.True(assistant.IsOpen);
        Assert.True(assistant.IsCustomMode);
        Assert.Equal(action, assistant.CustomAction);
        Assert.Equal(AiComposeStrings.Get("Sharing.Custom"), assistant.Sharing);

        AiComposeSuggestionViewModel suggestion = assistant.Suggestion!;
        Assert.Equal(AiComposePhase.Ready, assistant.Phase);
        Assert.Equal(AiComposeMode.Custom, suggestion.Mode);
        Assert.Same(request, suggestion.CustomRequest);
        Assert.Null(suggestion.Request);
        // 輸出整理成 LF 並去掉前後空白，再保留原文結尾的換行
        Assert.Equal("我們後天 meeting\n", suggestion.Text);
        Assert.Equal(
            [(TextDiffKind.Unchanged, "我們"), (TextDiffKind.Deleted, "明"), (TextDiffKind.Inserted, "後"), (TextDiffKind.Unchanged, "天 meeting\n")],
            suggestion.Segments.Select(segment => (segment.Kind, segment.Text)));
        Assert.Equal(AiComposeStrings.Get("Suggestion.Selection"), suggestion.ScopeText);
        Assert.Empty(assistant.Choices);
        Assert.True(assistant.CanAdopt);
        Assert.Empty(editor.Commands);
    }

    [Fact]
    public async Task The_preview_of_a_custom_action_shows_what_it_sends_and_is_the_request_that_is_sent()
    {
        AiCustomAction action = _harness.Settings.SeedCustomAction("改正式", AiCustomActionScopes.Draft, instructions: "Make it formal.");
        (_, FakeComposeEditor editor, AiComposeAssistantViewModel assistant) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        editor.SelectionResult = Selection("預覽的文字");
        await assistant.RunCustomAsync(action);

        assistant.IsPreviewVisible = true;
        await assistant.CurrentWork.WaitAsync(Token);

        Assert.Equal(2, _harness.CustomActions.Prepared.Count);
        Assert.Same(_harness.CustomActions.Prepared[^1].Request.Preview, assistant.Preview);
        Assert.Contains("Make it formal.", assistant.PreviewText, StringComparison.Ordinal);
        Assert.Contains("預覽的文字", assistant.PreviewText, StringComparison.Ordinal);
        Assert.Single(_harness.CustomActions.Started);

        await assistant.RegenerateAsync();

        Assert.Same(_harness.CustomActions.Started[^1].Preview, assistant.Preview);
        Assert.Same(_harness.CustomActions.Prepared[^1].Request, _harness.CustomActions.Started[^1]);
        Assert.Empty(_harness.Assistant.Prepared);
    }

    [Fact]
    public async Task Adopting_a_custom_suggestion_replaces_the_bound_range_only_while_it_is_unchanged()
    {
        AiCustomAction action = _harness.Settings.SeedCustomAction("改正式", AiCustomActionScopes.Draft);
        (ComposeViewModel compose, FakeComposeEditor editor, AiComposeAssistantViewModel assistant) =
            await _harness.OpenAsync(State(1, identity: WorkAccount.Id, subject: "Plan"));
        editor.SelectionResult = Selection("原本的句子", rangeId: "r4");
        _harness.CustomActions.Text = "改寫後的句子";

        await assistant.RunCustomAsync(action);
        await assistant.AdoptAsync();

        ComposeEditorCommand replace = Assert.Single(editor.Commands);
        Assert.Equal("replaceRange", replace.Name);
        Assert.Equal("""{"range":"r4","expected":"原本的句子","text":"改寫後的句子"}""", replace.ArgumentsJson);
        Assert.Equal("Plan", compose.Subject);
        Assert.Null(assistant.Suggestion);
        Assert.Equal(AiComposeStrings.Get("Adopted"), assistant.Notice);

        await assistant.RunCustomAsync(action);
        editor.CommandResult = command => command.Name == "replaceRange" ? ComposeEditorStatus.Rejected : ComposeEditorStatus.Applied;
        await assistant.AdoptAsync();

        Assert.True(assistant.IsStale);
        Assert.Equal(AiComposeStrings.Get("Stale.Draft"), assistant.StaleText);
        Assert.False(assistant.CanAdopt);
        Assert.True(assistant.CanInsertAtCursor);
        Assert.Equal("Plan", compose.Subject);

        await assistant.InsertAtCursorAsync();

        Assert.Equal(["replaceRange", "replaceRange", "insertText"], editor.Commands.Select(command => command.Name));
        Assert.Equal("""{"text":"改寫後的句子"}""", editor.Commands[^1].ArgumentsJson);
    }

    [Fact]
    public async Task Nothing_from_a_custom_action_is_adopted_while_the_input_method_is_composing()
    {
        AiCustomAction action = _harness.Settings.SeedCustomAction("改正式", AiCustomActionScopes.Draft);
        (_, FakeComposeEditor editor, AiComposeAssistantViewModel assistant) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        editor.SelectionResult = Selection("文字");
        await assistant.RunCustomAsync(action);

        editor.RaiseComposition(true);
        await assistant.AdoptAsync();

        Assert.False(assistant.CanAdopt);
        Assert.Empty(editor.Commands);
        Assert.Equal(AiComposeStrings.Get("Problem.Composing"), assistant.Problem);
    }

    [Fact]
    public async Task Regenerating_uses_the_same_custom_action_with_its_latest_content_whatever_the_panel_shows()
    {
        AiCustomAction formal = _harness.Settings.SeedCustomAction("改正式", AiCustomActionScopes.Draft, instructions: "Make it formal.");
        _harness.Settings.SeedCustomAction("精簡版", AiCustomActionScopes.Draft, instructions: "Shorten it.");
        (_, FakeComposeEditor editor, AiComposeAssistantViewModel assistant) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        editor.SelectionResult = Selection("文字");
        await assistant.RunCustomAsync(formal);

        assistant.Mode = AiComposeMode.Rewrite;
        assistant.Style = assistant.Styles.First(option => option.Style == AiRewriteStyle.Shorten);
        Assert.False(assistant.IsCustomMode);
        Assert.Null(assistant.CustomAction);
        AiCustomAction edited = formal with { Instructions = "Make it formal and short.", Version = 2 };
        _harness.Settings.Replace(settings => settings with { CustomActions = [edited, .. settings.CustomActions.Skip(1)] });

        await assistant.RegenerateAsync();

        Assert.Equal([formal, edited], _harness.CustomActions.Prepared.Select(prepared => prepared.Request.Action));
        Assert.Empty(_harness.Assistant.Prepared);
        Assert.True(assistant.IsCustomMode);
        Assert.Equal(edited, assistant.CustomAction);
        Assert.Same(_harness.CustomActions.Started[^1], assistant.Suggestion!.CustomRequest);
    }

    [Fact]
    public async Task Removing_the_current_custom_action_returns_the_panel_to_rewriting()
    {
        AiCustomAction formal = _harness.Settings.SeedCustomAction("改正式", AiCustomActionScopes.Draft);
        (_, FakeComposeEditor editor, AiComposeAssistantViewModel assistant) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        editor.SelectionResult = Selection("文字");
        await assistant.RunCustomAsync(formal);

        _harness.Settings.Replace(settings => settings with { CustomActions = [formal with { Scopes = AiCustomActionScopes.Thread, Version = 2 }] });

        Assert.Empty(assistant.CustomActions);
        Assert.Equal(AiComposeMode.Rewrite, assistant.Mode);
        Assert.Null(assistant.CustomAction);
        Assert.NotNull(assistant.Suggestion);
    }

    [Fact]
    public async Task A_reply_suggestion_action_offers_each_reply_and_adopts_the_chosen_one_through_the_same_check()
    {
        AiCustomAction decline = _harness.Settings.SeedCustomAction("婉拒", AiCustomActionScopes.Draft, AiCustomActionOutput.ReplySuggestions, "Decline politely.");
        (_, FakeComposeEditor editor, AiComposeAssistantViewModel assistant) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        editor.SelectionResult = Selection("草稿", rangeId: "r5", whole: true);
        _harness.CustomActions.Replies = new AiReplySuggestionsResult(
        [
            new AiReplySuggestion(AiReplyTone.Formal, "謝謝邀請，這次無法參加。"),
            new AiReplySuggestion(AiReplyTone.Direct, "   "),
            new AiReplySuggestion(AiReplyTone.Friendly, "謝啦，這次先不去！"),
        ]);

        await assistant.RunCustomAsync(decline);

        Assert.True(assistant.HasChoices);
        Assert.Equal(
            [
                AiComposeStrings.Format("Reply.Choice", 1, AiComposeStrings.Get("Reply.Tone.Formal")),
                AiComposeStrings.Format("Reply.Choice", 2, AiComposeStrings.Get("Reply.Tone.Friendly")),
            ],
            assistant.Choices.Select(choice => choice.Label));
        Assert.Same(assistant.Choices[0], assistant.Suggestion);
        Assert.Same(assistant.Choices[0], assistant.SelectedChoice);
        Assert.Equal(AiComposeStrings.Get("Suggestion.Body"), assistant.Suggestion!.ScopeText);
        Assert.All(assistant.Choices, choice => Assert.Equal(AiComposeMode.Custom, choice.Mode));

        assistant.SelectedChoice = assistant.Choices[1];
        await assistant.AdoptAsync();

        Assert.Equal("""{"range":"r5","expected":"草稿","text":"謝啦，這次先不去！"}""", Assert.Single(editor.Commands).ArgumentsJson);
        Assert.Null(assistant.Suggestion);
        Assert.Empty(assistant.Choices);
        Assert.False(assistant.HasChoices);
    }

    [Fact]
    public async Task Blank_text_prepares_nothing_and_a_truncated_result_is_not_offered()
    {
        AiCustomAction action = _harness.Settings.SeedCustomAction("改正式", AiCustomActionScopes.Draft);
        (_, FakeComposeEditor editor, AiComposeAssistantViewModel assistant) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        editor.SelectionResult = Selection(" \n ", whole: true);

        await assistant.RunCustomAsync(action);

        Assert.Empty(_harness.CustomActions.Prepared);
        Assert.Equal(AiComposeStrings.Get("Problem.NothingToRewrite"), assistant.Problem);

        editor.SelectionResult = Selection("一段文字");
        _harness.CustomActions.Outcome = _ => FakeComposeAssistant.Completed("一段被截") with
        {
            State = AiTaskState.Incomplete,
            Gaps = [new AiTaskGap(AiGapKind.OutputTruncated)],
        };
        await assistant.RunCustomAsync(action);

        Assert.Null(assistant.Suggestion);
        Assert.Equal(AiComposeStrings.Get("Problem.Truncated"), assistant.Problem);
        Assert.Equal(AiComposePhase.Idle, assistant.Phase);
    }

    [Fact]
    public async Task Without_the_custom_action_service_nothing_is_listed_and_the_assistant_works_as_before()
    {
        var harness = new AssistantHarness(customActions: false);
        AiCustomAction action = harness.Settings.SeedCustomAction("改正式", AiCustomActionScopes.Draft);
        (_, FakeComposeEditor editor, AiComposeAssistantViewModel assistant) = await harness.OpenAsync(State(1, identity: WorkAccount.Id));

        Assert.Empty(assistant.CustomActions);
        await assistant.RunCustomAsync(action);
        assistant.Mode = AiComposeMode.Custom;
        harness.Settings.Replace(settings => settings with { CustomActions = [action, action with { Id = AiCustomActionId.New(), Name = "另一個" }] });

        Assert.Empty(harness.CustomActions.Prepared);
        Assert.Empty(assistant.CustomActions);
        Assert.False(assistant.IsCustomMode);
        Assert.Null(assistant.CustomAction);

        editor.SelectionResult = Selection("文字");
        await assistant.RewriteAsync(AiRewriteStyle.Polish);

        Assert.Equal(AiAction.Rewrite, Assert.Single(harness.Assistant.Prepared).Action);
        Assert.Equal(AiComposeMode.Rewrite, assistant.Suggestion!.Mode);
        await assistant.AdoptAsync();
        Assert.Equal("replaceRange", Assert.Single(editor.Commands).Name);
    }
}
