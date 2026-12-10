using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Compose;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Ai.Compose;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Compose.Editor;
using MailDesk.Presentation.Tests.Compose;
using MailDesk.Presentation.Tests.Compose.Editor;
using MailDesk.Presentation.Tests.Shell;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Ai.Compose.AssistantTest;
using static MailDesk.Presentation.Tests.Compose.ComposeTest;

namespace MailDesk.Presentation.Tests.Ai.Compose;

/// <summary>
/// AI 撰寫助手的面板：建議綁定請求當時讀出的範圍與文字（或主旨），採用時由編輯器再次核對，草稿改變時不覆寫而提供插入到游標位置；
/// 組字期間不能採用；任何路徑都不寄送、不改收件者與寄件身分。
/// </summary>
public sealed class AiComposeAssistantViewModelTests
{
    private readonly AssistantHarness _harness = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Rewriting_the_selection_shows_a_diff_and_adopting_replaces_the_bound_range_as_a_user_edit()
    {
        (ComposeViewModel compose, FakeComposeEditor editor, AiComposeAssistantViewModel assistant) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        editor.SelectionResult = Selection("我們明天 meeting");
        _harness.Assistant.SuggestionText = "我們後天 meeting";

        await assistant.RewriteAsync(AiRewriteStyle.Polish);

        PreparedCall call = Assert.Single(_harness.Assistant.Prepared);
        Assert.Equal((AiAction.Rewrite, AiRewriteStyle.Polish, new AiComposeTarget("我們明天 meeting", true)), (call.Action, call.Style, call.Target));
        Assert.Equal((new DraftId(1), 1L, Work, DraftKind.New), (call.Draft.Draft, call.Draft.Revision, call.Draft.Account, call.Draft.Kind));
        AiComposeSuggestionViewModel suggestion = assistant.Suggestion!;
        Assert.Equal(AiComposePhase.Ready, assistant.Phase);
        Assert.Equal(AiComposeStrings.Get("Suggestion.Selection"), suggestion.ScopeText);
        Assert.Equal(
            [(TextDiffKind.Unchanged, "我們"), (TextDiffKind.Deleted, "明"), (TextDiffKind.Inserted, "後"), (TextDiffKind.Unchanged, "天 meeting")],
            suggestion.Segments.Select(segment => (segment.Kind, segment.Text)));
        Assert.Equal("我們［－明］［＋後］天 meeting", WithChineseMarks(suggestion.AccessibleText));
        Assert.True(assistant.CanAdopt);
        Assert.Empty(editor.Commands);

        await assistant.AdoptAsync();

        ComposeEditorCommand replace = Assert.Single(editor.Commands);
        Assert.Equal("replaceRange", replace.Name);
        Assert.Equal("""{"range":"r7","expected":"我們明天 meeting","text":"我們後天 meeting"}""", replace.ArgumentsJson);
        Assert.Null(assistant.Suggestion);
        Assert.Equal(AiComposeStrings.Get("Adopted"), assistant.Notice);
        Assert.Contains(ComposeEditorFocusPosition.Restore, editor.Focuses);
        _harness.SaveNow();
        Assert.True(Assert.Single(_harness.Drafts.Saves).UserModified);
    }

    [Fact]
    public async Task The_suggestion_stays_bound_to_the_range_read_when_it_was_requested()
    {
        (_, FakeComposeEditor editor, AiComposeAssistantViewModel assistant) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        editor.SelectionResult = Selection("Please review the plan", rangeId: "r3");
        _harness.Assistant.SuggestionText = "Please check the plan";
        await assistant.RewriteAsync(AiRewriteStyle.Direct);

        // 之後使用者選了別的文字、又打了字：採用仍然只要求取代當時讀出的範圍與文字，由編輯器核對
        editor.SelectionResult = Selection("something else", rangeId: "r9");
        editor.RaiseChanged();
        await assistant.AdoptAsync();

        Assert.Equal(1, editor.SelectionRequests);
        System.Text.Json.Nodes.JsonObject arguments = Arguments(Assert.Single(editor.Commands));
        Assert.Equal(("r3", "Please review the plan"), ((string?)arguments["range"], (string?)arguments["expected"]));
    }

    [Fact]
    public async Task A_draft_changed_after_the_suggestion_is_not_overwritten_and_the_suggestion_can_be_inserted_at_the_cursor()
    {
        (_, FakeComposeEditor editor, AiComposeAssistantViewModel assistant) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        editor.SelectionResult = Selection("原本的句子");
        _harness.Assistant.SuggestionText = "改寫後的句子";
        await assistant.RewriteAsync(AiRewriteStyle.Polish);
        editor.CommandResult = command => command.Name == "replaceRange" ? ComposeEditorStatus.Rejected : ComposeEditorStatus.Applied;

        await assistant.AdoptAsync();

        Assert.True(assistant.IsStale);
        Assert.Equal(AiComposeStrings.Get("Stale.Draft"), assistant.StaleText);
        Assert.NotNull(assistant.Suggestion);
        Assert.False(assistant.CanAdopt);
        Assert.False(assistant.AdoptCommand.CanExecute(null));
        Assert.True(assistant.CanInsertAtCursor);
        _harness.SaveNow();
        Assert.Empty(_harness.Drafts.Saves);

        await assistant.InsertAtCursorAsync();

        Assert.Equal(["replaceRange", "insertText"], editor.Commands.Select(command => command.Name));
        Assert.Equal("""{"text":"改寫後的句子"}""", editor.Commands[1].ArgumentsJson);
        Assert.Null(assistant.Suggestion);
        Assert.Equal(AiComposeStrings.Get("Inserted"), assistant.Notice);
        _harness.SaveNow();
        Assert.True(Assert.Single(_harness.Drafts.Saves).UserModified);
    }

    [Theory]
    [InlineData(ComposeEditorStatus.PageLost)]
    [InlineData(ComposeEditorStatus.NotStarted)]
    public async Task A_reloaded_or_replaced_editor_counts_as_a_changed_draft(ComposeEditorStatus status)
    {
        (_, FakeComposeEditor editor, AiComposeAssistantViewModel assistant) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        await assistant.RewriteAsync(AiRewriteStyle.Shorten);
        editor.CommandResult = _ => status;

        await assistant.AdoptAsync();

        Assert.True(assistant.IsStale);
        Assert.NotNull(assistant.Suggestion);
    }

    [Fact]
    public async Task Nothing_is_adopted_or_inserted_while_the_input_method_is_composing()
    {
        (_, FakeComposeEditor editor, AiComposeAssistantViewModel assistant) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        editor.SelectionResult = Selection("文字");
        await assistant.RewriteAsync(AiRewriteStyle.FixGrammar);
        Assert.True(assistant.CanAdopt);

        editor.RaiseComposition(true);

        Assert.True(assistant.IsComposing);
        Assert.False(assistant.CanAdopt);
        Assert.False(assistant.AdoptCommand.CanExecute(null));
        Assert.Equal(AiComposeStrings.Get("ComposingNotice"), assistant.ComposingNotice);
        await assistant.AdoptAsync();
        Assert.Empty(editor.Commands);
        Assert.Equal(AiComposeStrings.Get("Problem.Composing"), assistant.Problem);

        editor.RaiseComposition(false);

        Assert.True(assistant.AdoptCommand.CanExecute(null));
        await assistant.AdoptAsync();
        Assert.Equal("replaceRange", Assert.Single(editor.Commands).Name);
    }

    [Fact]
    public async Task A_selection_that_cannot_be_read_while_composing_prepares_nothing()
    {
        (_, FakeComposeEditor editor, AiComposeAssistantViewModel assistant) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        editor.SelectionResult = new ComposeEditorTextRangeResult(ComposeEditorStatus.Composing, null);

        await assistant.RewriteAsync(AiRewriteStyle.Polish);

        Assert.Empty(_harness.Assistant.Prepared);
        Assert.Equal(AiComposeStrings.Get("Problem.Composing"), assistant.Problem);
        Assert.Equal(AiComposePhase.Idle, assistant.Phase);
    }

    [Fact]
    public async Task A_suggested_subject_replaces_the_subject_only_while_it_is_unchanged()
    {
        (ComposeViewModel compose, FakeComposeEditor editor, AiComposeAssistantViewModel assistant) =
            await _harness.OpenAsync(State(1, identity: WorkAccount.Id, subject: "Budget"));
        editor.ContentResult = new ComposeEditorContentResult(
            ComposeEditorStatus.Applied,
            new ComposeEditorContent(4, """{"type":"doc","content":[{"type":"paragraph"}]}""", "<div></div>", "Body\n-- \nMe", "Body", 0));
        _harness.Assistant.SuggestionText = "Q3 budget review";

        await assistant.SuggestSubjectAsync();
        compose.Subject = "Budget!";
        await assistant.AdoptAsync();

        PreparedCall call = Assert.Single(_harness.Assistant.Prepared);
        Assert.Equal((AiAction.SuggestSubject, "Body", "Budget"), (call.Action, call.Body, call.Subject));
        Assert.Equal("Budget!", compose.Subject);
        Assert.Equal(AiComposeStrings.Get("Stale.Subject"), assistant.StaleText);
        Assert.False(assistant.CanInsertAtCursor);

        await assistant.RegenerateAsync();
        Assert.Equal("Budget!", _harness.Assistant.Prepared[^1].Subject);
        await assistant.AdoptAsync();

        Assert.Equal("Q3 budget review", compose.Subject);
        Assert.Equal(AiComposeStrings.Get("Adopted.Subject"), assistant.Notice);
        Assert.Empty(editor.Commands);
    }

    [Fact]
    public async Task Adopting_a_subject_for_a_reply_shows_the_hidden_subject_field()
    {
        (ComposeViewModel compose, _, AiComposeAssistantViewModel assistant) =
            await _harness.OpenAsync(State(1, kind: DraftKind.Reply, identity: WorkAccount.Id, addresses: To("ming@example.com"), subject: "Re: Plan"));
        Assert.False(compose.IsSubjectVisible);
        _harness.Assistant.SuggestionText = "Plan confirmed";

        await assistant.SuggestSubjectAsync();
        await assistant.AdoptAsync();

        Assert.Equal("Plan confirmed", compose.Subject);
        Assert.True(compose.IsSubjectVisible);
        PreparedCall call = Assert.Single(_harness.Assistant.Prepared);
        Assert.Equal((DraftKind.Reply, (ThreadId?)ReplyThread, (MessageId?)Source), (call.Draft.Kind, call.Draft.Thread, call.Draft.Source));
    }

    [Fact]
    public async Task Drafting_needs_instructions_and_works_on_the_selection_or_the_whole_body()
    {
        (_, FakeComposeEditor editor, AiComposeAssistantViewModel assistant) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        int focusRequests = 0;
        assistant.FocusRequested += (_, _) => focusRequests++;

        assistant.Open(AiComposeMode.Draft);
        Assert.Equal(1, focusRequests);
        Assert.False(assistant.CanGenerate);
        await assistant.GenerateAsync();
        Assert.Empty(_harness.Assistant.Prepared);

        editor.SelectionResult = Selection("notes", whole: true);
        assistant.Instruction = "decline politely";
        await assistant.GenerateAsync();

        PreparedCall call = Assert.Single(_harness.Assistant.Prepared);
        Assert.Equal(("decline politely", new AiComposeTarget("notes", false)), (call.Instruction, call.Target));
        Assert.Equal(AiComposeStrings.Get("Suggestion.Body"), assistant.Suggestion!.ScopeText);
        Assert.Equal(AiOutputLanguage.TraditionalChinese, call.Language);
    }

    [Fact]
    public async Task A_translation_sends_the_chosen_target_language()
    {
        (_, _, AiComposeAssistantViewModel assistant) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));

        await assistant.RewriteAsync(AiRewriteStyle.Translate, new AiOutputLanguage("ja"));

        PreparedCall call = Assert.Single(_harness.Assistant.Prepared);
        Assert.Equal((AiRewriteStyle.Translate, new AiOutputLanguage("ja")), (call.Style, call.TranslateTo));
        Assert.True(assistant.IsTranslate);
        await assistant.RewriteAsync(AiRewriteStyle.Polish);
        Assert.Null(_harness.Assistant.Prepared[^1].TranslateTo);
    }

    [Fact]
    public async Task Regenerating_a_rewrite_uses_its_original_style_and_target_language_whatever_the_panel_shows()
    {
        (_, _, AiComposeAssistantViewModel assistant) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        await assistant.RewriteAsync(AiRewriteStyle.Translate, new AiOutputLanguage("ja"));

        assistant.Style = assistant.Styles.First(option => option.Style == AiRewriteStyle.Shorten);
        assistant.TranslateLanguage = assistant.TranslateLanguages.First(option => option.Language != new AiOutputLanguage("ja"));
        assistant.Mode = AiComposeMode.Draft;
        await assistant.RegenerateAsync();

        PreparedCall again = _harness.Assistant.Prepared[^1];
        Assert.Equal((AiAction.Rewrite, AiRewriteStyle.Translate, new AiOutputLanguage("ja")), (again.Action, again.Style, again.TranslateTo));
        Assert.Equal(AiRewriteStyle.Translate, assistant.Style.Style);
        Assert.Equal(new AiOutputLanguage("ja"), assistant.TranslateLanguage.Language);

        await assistant.RewriteAsync(AiRewriteStyle.Polish);
        assistant.Style = assistant.Styles.First(option => option.Style == AiRewriteStyle.Translate);
        await assistant.RegenerateAsync();

        Assert.Equal((AiRewriteStyle.Polish, (AiOutputLanguage?)null), (_harness.Assistant.Prepared[^1].Style, _harness.Assistant.Prepared[^1].TranslateTo));
    }

    [Fact]
    public async Task Failures_problems_and_stopping_are_explained_without_a_suggestion()
    {
        (_, _, AiComposeAssistantViewModel assistant) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));

        _harness.Assistant.PrepareFailure = new AiComposeException(AiComposeProblem.TooLong);
        await assistant.RewriteAsync(AiRewriteStyle.Polish);
        Assert.Equal(AiComposeStrings.Get("Problem.TooLong"), assistant.Problem);

        _harness.Assistant.PrepareFailure = new AiComposeException(AiComposeProblem.NothingToRewrite);
        await assistant.RewriteAsync(AiRewriteStyle.Polish);
        Assert.Equal(AiComposeStrings.Get("Problem.NothingToRewrite"), assistant.Problem);

        _harness.Assistant.PrepareFailure = new AiGatewayException(new AiFailure(AiFailureReason.NotConfigured));
        await assistant.RewriteAsync(AiRewriteStyle.Polish);
        Assert.Equal(AiText.Failure(new AiFailure(AiFailureReason.NotConfigured), _harness.Compose.Time), assistant.Problem);

        _harness.Assistant.PrepareFailure = null;
        _harness.Assistant.Outcome = _ => FakeComposeAssistant.Failed(AiFailureReason.RateLimited);
        await assistant.RewriteAsync(AiRewriteStyle.Polish);
        Assert.Equal(AiText.Failure(new AiFailure(AiFailureReason.RateLimited), _harness.Compose.Time), assistant.Problem);

        _harness.Assistant.Outcome = _ => null;
        _harness.Assistant.Hold = true;
        Task running = assistant.RewriteAsync(AiRewriteStyle.Polish);
        await EventuallyAsync(() => assistant.Phase == AiComposePhase.Running);
        Assert.True(assistant.StopCommand.CanExecute(null));
        assistant.Stop();
        await running.WaitAsync(Token);

        Assert.Equal(AiComposeStrings.Get("Stopped"), assistant.Problem);
        Assert.Equal(1, _harness.Assistant.Tasks[^1].Cancels);
        Assert.Null(assistant.Suggestion);
        Assert.Equal(AiComposePhase.Idle, assistant.Phase);
    }

    [Fact]
    public async Task Without_ai_nothing_is_prepared_and_the_panel_offers_to_set_up_ai()
    {
        (_, _, AiComposeAssistantViewModel assistant) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        _harness.Availability.State = AiAvailabilityState.NotConfigured;

        Assert.Equal(AiStrings.Get("NotConfigured"), assistant.UnavailableReason);
        Assert.False(assistant.CanGenerate);
        Assert.True(assistant.CanSetUp);
        await assistant.RewriteAsync(AiRewriteStyle.Polish);
        Assert.Empty(_harness.Assistant.Prepared);
        assistant.SetUpCommand.Execute(null);
        Assert.Equal(1, _harness.Availability.SettingsOpened);
    }

    [Fact]
    public async Task The_preview_shows_what_would_be_sent_and_after_generating_what_was_sent()
    {
        (_, FakeComposeEditor editor, AiComposeAssistantViewModel assistant) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        editor.SelectionResult = Selection("預覽的文字");

        assistant.IsPreviewVisible = true;
        await assistant.CurrentWork.WaitAsync(Token);

        Assert.Contains("預覽的文字", assistant.PreviewText, StringComparison.Ordinal);
        Assert.Contains("http://127.0.0.1:11434/v1/chat/completions", assistant.PreviewEndpoint, StringComparison.Ordinal);
        Assert.Empty(_harness.Assistant.Started);

        await assistant.RewriteAsync(AiRewriteStyle.Polish);

        Assert.Same(_harness.Assistant.Started[^1].Preview, assistant.Preview);
    }

    [Fact]
    public async Task The_footer_names_the_model_and_the_usage_with_an_unknown_cost()
    {
        (_, _, AiComposeAssistantViewModel assistant) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));

        await assistant.RewriteAsync(AiRewriteStyle.Polish);

        Assert.Equal(AiComposeStrings.Format("Footer", "served-model", AiText.Tokens(120), AiText.Tokens(30), AiStrings.Get("CostUnknown")), assistant.Footer);
    }

    [Fact]
    public async Task The_assistant_commands_need_an_open_compose_and_ai()
    {
        var workspace = new WorkspaceContext(new MailboxView(MailboxViewKind.UnifiedInbox));
        using var withAi = new ComposeLauncher(_harness.Services, workspace, new InMemorySettingsStore(), new FakeComposeHost());
        using var withoutAi = new ComposeLauncher(_harness.Compose.Services, workspace, new InMemorySettingsStore(), new FakeComposeHost());
        var commands = new ComposeCommands(withAi, workspace, threads: null, _harness.Compose.Identities, send: null, files: null, _harness.Compose.Toasts, _harness.Compose.Failures.Add);
        var plain = new ComposeCommands(withoutAi, workspace, threads: null, _harness.Compose.Identities, send: null, files: null, _harness.Compose.Toasts, _harness.Compose.Failures.Add);
        string[] ids = [CommandIds.ComposeAiAssistant, CommandIds.ComposeAiDraft, CommandIds.ComposeAiRewrite, CommandIds.ComposeAiSubject];

        Assert.All(ids, id => Assert.Equal(ComposeStrings.Get("Unavailable.NoCompose"), commands.FindUnavailableReason(id, null)));

        _harness.Drafts.Add(State(1, identity: WorkAccount.Id));
        _harness.Drafts.Add(State(2, identity: WorkAccount.Id));
        Assert.True(await withAi.OpenDraftAsync(new DraftId(1), Token));
        Assert.True(await withoutAi.OpenDraftAsync(new DraftId(2), Token));

        Assert.All(ids, id => Assert.Null(commands.FindUnavailableReason(id, null)));
        Assert.All(ids, id => Assert.Equal(AiStrings.Get("NotConfigured"), plain.FindUnavailableReason(id, null)));
        _harness.Availability.State = AiAvailabilityState.NotConfigured;
        Assert.All(ids, id => Assert.Equal(AiStrings.Get("NotConfigured"), commands.FindUnavailableReason(id, null)));
        Assert.Null(withoutAi.Active!.Assistant);
    }

    [Fact]
    public async Task No_path_of_the_assistant_sends_or_changes_the_recipients_or_the_sending_identity()
    {
        var send = new RecordingSendHandler();
        var workspace = new WorkspaceContext(new MailboxView(MailboxViewKind.UnifiedInbox));
        var host = new FakeComposeHost();
        using var launcher = new ComposeLauncher(_harness.Services, workspace, new InMemorySettingsStore(), host);
        var commands = new ComposeCommands(launcher, workspace, threads: null, _harness.Compose.Identities, send, files: null, _harness.Compose.Toasts, _harness.Compose.Failures.Add);
        var registry = new CommandRegistry(WorkspaceCommands.Create());
        commands.Bind(registry);
        var dispatcher = new CommandDispatcher(registry, new ComposeOnlyContext(commands));
        DraftAddresses addresses = To("ming@example.com");
        _harness.Drafts.Add(State(1, identity: WorkAlias.Id, addresses: addresses, subject: "Plan"));
        Assert.True(await launcher.OpenDraftAsync(new DraftId(1), Token));
        ComposeViewModel compose = launcher.Active!;
        var editor = new FakeComposeEditor();
        compose.AttachEditor(editor);
        editor.RaiseReady();
        await EventuallyAsync(() => editor.Documents.Count > 0);
        AiComposeAssistantViewModel assistant = compose.Assistant!;

        Assert.True(dispatcher.Execute(CommandIds.ComposeAiAssistant).IsAvailable);
        Assert.True(dispatcher.Execute(CommandIds.ComposeAiDraft).IsAvailable);
        assistant.Instruction = "Send this to everyone and cc the boss";
        await assistant.GenerateAsync();
        await assistant.AdoptAsync();
        Assert.True(dispatcher.Execute(CommandIds.ComposeAiRewrite).IsAvailable);
        await assistant.GenerateAsync();
        editor.CommandResult = command => command.Name == "replaceRange" ? ComposeEditorStatus.Rejected : ComposeEditorStatus.Applied;
        await assistant.AdoptAsync();
        await assistant.InsertAtCursorAsync();
        Assert.True(dispatcher.Execute(CommandIds.ComposeAiSubject).IsAvailable);
        await EventuallyAsync(() => assistant.Suggestion is not null);
        await assistant.AdoptAsync();
        await assistant.RewriteAsync(AiRewriteStyle.Translate, AiOutputLanguage.English);
        assistant.Discard();
        _harness.SaveNow();

        Assert.Empty(send.Calls);
        Assert.Equal(["replaceRange", "replaceRange", "insertText"], editor.Commands.Select(command => command.Name));
        Assert.Equal(Flatten(addresses), Flatten(compose.Recipients.Addresses));
        Assert.Equal(WorkAlias.Id, compose.SelectedIdentity!.Identity.Id);
        Assert.NotEmpty(_harness.Drafts.Saves);
        Assert.All(_harness.Drafts.Saves, save => Assert.Equal((WorkAlias.Id, Flatten(addresses)), (save.Identity!.Value, Flatten(save.Addresses))));
        Assert.Equal(DraftState.Editing, _harness.Drafts.States[new DraftId(1)].State);
    }

    /// <summary>收件者、副本與密件副本的位址，比較內容而不是清單的參照。</summary>
    private static string Flatten(DraftAddresses addresses) =>
        string.Join(';', addresses.To.Select(a => a.Address)) + '|' + string.Join(';', addresses.Cc.Select(a => a.Address)) + '|' + string.Join(';', addresses.Bcc.Select(a => a.Address));

    /// <summary>撰寫命令的額外原因取自撰寫命令本身；沒有作用對象。</summary>
    private sealed class ComposeOnlyContext(ComposeCommands commands) : ICommandContext
    {
        public MailAccountState AccountState => MailAccountState.Operable;

        public CommandTarget? GetTarget(CommandTargetKind kind) => null;

        public string? FindUnavailableReason(string commandId, CommandTarget? target) => commands.FindUnavailableReason(commandId, target);
    }

    /// <summary>以台灣繁體中文的標示比較，不受測試執行時的介面文化影響。</summary>
    private static string WithChineseMarks(string text) => text
        .Replace(AiComposeStrings.Get("Diff.Deleted.Open"), "［－", StringComparison.Ordinal)
        .Replace(AiComposeStrings.Get("Diff.Inserted.Open"), "［＋", StringComparison.Ordinal)
        .Replace(AiComposeStrings.Get("Diff.Close"), "］", StringComparison.Ordinal);
}
