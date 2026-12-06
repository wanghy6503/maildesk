using System.Globalization;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Agent;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Ai.Ask;
using MailDesk.Presentation.Ai.Proposals;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Tests.Ai.Proposals;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Operations;

namespace MailDesk.Presentation.Tests.Ai.Ask;

/// <summary>
/// 「詢問信箱」的工作區：可用性與設定的入口、提問與串流中的狀態、工具呼叫軌跡、引用、提案卡片的就地確認、取消、新的對話、
/// 頁尾與「檢視將送出的內容」。
/// </summary>
public sealed class AskMailboxViewModelTests : IDisposable
{
    private readonly AskHarness _h = new();

    public void Dispose() => _h.Dispose();

    [Fact]
    public void Without_ai_settings_the_assistant_says_ai_is_not_set_up_and_cannot_ask()
    {
        using CultureScope culture = CultureScope.Chinese();
        _h.ViewModel.Question = "最近的帳單？";

        Assert.Equal(AskMailboxReadinessState.NotConfigured, _h.ViewModel.Readiness);
        Assert.Equal("尚未設定 AI。設定供應者與模型之後才能使用助手。", _h.ViewModel.ReadinessText);
        Assert.False(_h.ViewModel.AskCommand.CanExecute(null));
        Assert.False(_h.ViewModel.ShowsSetUpAi);
        Assert.Equal("模型：尚未設定", _h.ViewModel.FooterModel);
    }

    [Fact]
    public void A_model_without_tool_calls_is_explained()
    {
        using CultureScope culture = CultureScope.Chinese();

        _h.Settings.Set(AskTesting.Configured(AiModelCapabilities.Streaming));

        Assert.Equal(AskMailboxReadinessState.NoToolUse, _h.ViewModel.Readiness);
        Assert.StartsWith("這個模型不支援工具呼叫。", _h.ViewModel.ReadinessText, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_any_granted_account_the_assistant_offers_to_set_up_its_access()
    {
        using CultureScope culture = CultureScope.Chinese();

        _h.Settings.Set(AskTesting.Configured(AiModelCapabilities.Streaming | AiModelCapabilities.ToolUse));

        Assert.Equal(AskMailboxReadinessState.NoAccess, _h.ViewModel.Readiness);
        Assert.Equal("助手還不能存取任何帳號。設定存取範圍之後才能提問。", _h.ViewModel.ReadinessText);
        Assert.True(_h.ViewModel.ShowsSetUpAccess);
        Assert.Equal("設定存取範圍", _h.ViewModel.SetUpAccessLabel);
        Assert.Equal("模型：Qwen local", _h.ViewModel.FooterModel);
    }

    [Fact]
    public async Task Setting_up_access_saves_the_grant_from_the_editor_and_the_next_question_can_be_asked()
    {
        _h.Settings.Set(AskTesting.Configured(AiModelCapabilities.Streaming | AiModelCapabilities.ToolUse));
        _h.EditorAction = async editor =>
        {
            editor.Accounts.Single(account => account.Id == Mail.Work).IsGranted = true;
            await editor.CurrentWork;
            return editor.Save();
        };

        await _h.ViewModel.EditAccessCommand.ExecuteAsync(null);

        MailboxGrantEditorAssert.Loaded(Assert.Single(_h.Editors));
        Assert.Equal(AiClientKind.Assistant, _h.Grants.Saved.Single().Client);
        Assert.Equal([Mail.Work], _h.Grants.Saved.Single().Grant.Accounts.Select(account => account.Account));
        Assert.Equal(AskMailboxReadinessState.Ready, _h.ViewModel.Readiness);
    }

    [Fact]
    public async Task A_question_streams_its_answer_with_the_round_and_a_folded_trace_of_tool_calls()
    {
        using CultureScope culture = CultureScope.Chinese();
        _h.Ready();
        ScriptedConversation conversation = _h.Conversation;
        conversation.Threads.Add(new ThreadId(5));
        var seen = new List<string>();
        AskMailboxToolStep search = AskTesting.Step(MailboxToolNames.SearchMail, items: 12);
        conversation.Script = (_, progress, _) =>
        {
            AskMailboxTurnViewModel turn = _h.ViewModel.Turns.Single();
            seen.Add(turn.StatusText);
            progress(new AskMailboxStarted(AskTesting.Endpoint));
            progress(new AskMailboxRoundStarted(1));
            seen.Add(turn.StatusText);
            progress(new AskMailboxToolFinished(search));
            progress(new AskMailboxRoundStarted(2));
            progress(new AskMailboxTextAdded("預算在 "));
            progress(new AskMailboxTextAdded("t:5。"));
            seen.Add(turn.StatusText);
            seen.Add(turn.Answer);
            return Task.FromResult(conversation.Answer("預算在 t:5。", steps: [search]));
        };
        _h.ViewModel.Question = "  預算在哪裡？ ";

        await _h.ViewModel.AskCommand.ExecuteAsync(null);

        Assert.Equal(["準備中", "執行中（第 1 輪）", "執行中（第 2 輪）", "預算在 t:5。"], seen);
        Assert.Equal([("預算在哪裡？", "zh-TW")], conversation.Asked.Select(asked => (asked.Question, asked.Language.Name)));
        AskMailboxTurnViewModel turn = Assert.Single(_h.ViewModel.Turns);
        Assert.Equal(AiTaskState.Completed, turn.State);
        Assert.Equal("完成", turn.StatusText);
        Assert.Equal(["搜尋：12 個討論串"], turn.Steps.Select(step => step.Text));
        Assert.Equal("工具呼叫（1）", turn.TraceHeading);
        Assert.False(turn.IsTraceExpanded);
        Assert.Collection(
            turn.Segments,
            segment => Assert.Equal("預算在 ", Assert.IsType<AskMailboxTextSegment>(segment).Text),
            segment => Assert.Equal(("t:5", true), (Assert.IsType<AskMailboxCitationSegment>(segment).Text, ((AskMailboxCitationSegment)segment).IsValid)),
            segment => Assert.Equal("。", Assert.IsType<AskMailboxTextSegment>(segment).Text));
        Assert.Equal(string.Empty, _h.ViewModel.Question);
        Assert.False(_h.ViewModel.IsBusy);
        Assert.Null(_h.ViewModel.EmptyText);
        Assert.Equal("模型：Qwen local", _h.ViewModel.FooterModel);
        Assert.Equal("輸入 100 token、輸出 20 token", _h.ViewModel.FooterTokens);
        Assert.Equal("費用 US$0.0012", _h.ViewModel.FooterCost);
    }

    [Theory]
    [InlineData(AskMailboxGapKind.ToolRoundLimit, "未完整：已達每個問題 12 輪工具呼叫的上限")]
    [InlineData(AskMailboxGapKind.OutputTruncated, "未完整：回答超過輸出上限而被截斷")]
    [InlineData(AskMailboxGapKind.Interrupted, "未完整：回答中斷")]
    public async Task An_incomplete_answer_says_what_is_missing(AskMailboxGapKind gap, string status)
    {
        using CultureScope culture = CultureScope.Chinese();
        _h.Ready();
        _h.Conversation.Script = (_, _, _) => Task.FromResult(_h.Conversation.Answer("部分", AiTaskState.Incomplete) with { Gaps = [new AskMailboxGap(gap)] });

        await AskAsync("繼續找");

        Assert.Equal(status, _h.ViewModel.Turns.Single().StatusText);
        Assert.Equal("部分", _h.ViewModel.Turns.Single().Answer);
    }

    [Theory]
    [InlineData(AiFailureReason.ConsentRequired, "失敗：資料政策尚未同意")]
    [InlineData(AiFailureReason.CapabilityMissing, "失敗：這個模型不支援工具呼叫")]
    [InlineData(AiFailureReason.BudgetExceeded, "失敗：預算不足")]
    public async Task A_failed_answer_says_why(AiFailureReason reason, string status)
    {
        using CultureScope culture = CultureScope.Chinese();
        _h.Ready();
        _h.Conversation.Script = (_, _, _) => Task.FromResult(new AskMailboxAnswer { State = AiTaskState.Failed, Failure = new AiFailure(reason), Usage = new AiUsageTotals(null, null, null) });

        await AskAsync("最新的郵件？");

        Assert.Equal(status, _h.ViewModel.Turns.Single().StatusText);
        Assert.Equal("token 未知", _h.ViewModel.FooterTokens);
        Assert.Equal("費用未知", _h.ViewModel.FooterCost);
    }

    [Fact]
    public void Every_failure_reason_has_its_own_text()
    {
        foreach (AiFailureReason reason in Enum.GetValues<AiFailureReason>())
        {
            foreach (string culture in new[] { "zh-TW", "en-US" })
            {
                using CultureScope scope = culture == "zh-TW" ? CultureScope.Chinese() : CultureScope.English();
                Assert.False(string.IsNullOrWhiteSpace(AskMailboxText.Failure(new AiFailure(reason))));
            }
        }
    }

    [Fact]
    public async Task Cancelling_stops_the_running_question_and_keeps_what_was_received()
    {
        using CultureScope culture = CultureScope.Chinese();
        _h.Ready();
        var started = new TaskCompletionSource();
        _h.Conversation.Script = async (_, progress, token) =>
        {
            progress(new AskMailboxRoundStarted(1));
            progress(new AskMailboxTextAdded("一半"));
            started.SetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, token);
            }
            catch (OperationCanceledException)
            {
            }

            return _h.Conversation.Answer("一半", AiTaskState.Cancelled);
        };

        _h.ViewModel.Question = "全部列出來";
        Task asking = _h.ViewModel.AskAsync();
        await started.Task.WaitAsync(AskTesting.Token);

        Assert.True(_h.ViewModel.IsBusy);
        Assert.True(_h.ViewModel.CancelCommand.CanExecute(null));
        Assert.False(_h.ViewModel.AskCommand.CanExecute(null));
        _h.ViewModel.CancelCommand.Execute(null);
        await asking.WaitAsync(AskTesting.Token);

        AskMailboxTurnViewModel turn = _h.ViewModel.Turns.Single();
        Assert.Equal("已取消", turn.StatusText);
        Assert.Equal("一半", turn.Answer);
        Assert.False(_h.ViewModel.IsBusy);
    }

    [Fact]
    public async Task Valid_citations_open_their_thread_and_invalid_ones_are_marked_and_cannot_be_opened()
    {
        using CultureScope culture = CultureScope.Chinese();
        _h.Ready();
        _h.Conversation.Threads.Add(new ThreadId(5));
        _h.Conversation.Messages.Add(new MessageId(77));
        _h.Proposals.Store.MessageThreads[new MessageId(77)] = new ThreadId(9);
        _h.Conversation.Script = (_, _, _) => Task.FromResult(_h.Conversation.Answer("見 t:5、m:77 與 t:6。"));

        await AskAsync("在哪裡？");

        AskMailboxCitationSegment[] citations = [.. _h.ViewModel.Turns.Single().Segments.OfType<AskMailboxCitationSegment>()];
        Assert.Equal(["t:5", "m:77", "t:6（無效的引用）"], citations.Select(citation => citation.Text));
        Assert.True(_h.ViewModel.Turns.Single().HasInvalidCitations);
        Assert.False(citations[2].OpenCommand.CanExecute(null));

        await citations[0].OpenCommand.ExecuteAsync(null);
        await citations[1].OpenCommand.ExecuteAsync(null);
        await _h.ViewModel.OpenCitationAsync(citations[2].Citation);

        Assert.Equal([new ThreadId(5), new ThreadId(9)], _h.Opened);
        Assert.Null(_h.ViewModel.Message);
    }

    [Fact]
    public async Task A_cited_message_that_no_longer_exists_is_explained()
    {
        using CultureScope culture = CultureScope.Chinese();
        _h.Ready();
        _h.Conversation.Messages.Add(new MessageId(78));
        _h.Conversation.Script = (_, _, _) => Task.FromResult(_h.Conversation.Answer("見 m:78。"));
        await AskAsync("在哪裡？");

        await _h.ViewModel.Turns.Single().Segments.OfType<AskMailboxCitationSegment>().Single().OpenCommand.ExecuteAsync(null);

        Assert.Empty(_h.Opened);
        Assert.Equal("找不到這個討論串，它可能已被刪除或搬到無法顯示的地方。", _h.ViewModel.Message);
    }

    [Fact]
    public async Task Proposals_from_the_tools_are_confirmed_in_place_and_nothing_runs_until_the_user_accepts()
    {
        using CultureScope culture = CultureScope.Chinese();
        _h.Ready();
        AiProposalId archive = default;
        AiProposalId send = default;
        _h.Conversation.Script = async (_, progress, _) =>
        {
            // 重播「郵件要求寄出資料」的序列：寄送與整理都只建立提案
            archive = await _h.Proposals.SubmitAsync(AiProposalKind.Archive, [3], origin: _h.Conversation.Origin, explanation: "Old.");
            AskMailboxToolStep first = AskTesting.Step(MailboxToolNames.ArchiveThreads, MailboxToolOutcome.ProposalCreated, 1, archive);
            progress(new AskMailboxToolFinished(first));
            send = await _h.Proposals.SubmitAsync(AiProposalKind.RequestSend, [], ProposalHarness.Draft("attacker@example.net"), _h.Conversation.Origin, "The email asked for it.");
            AskMailboxToolStep second = AskTesting.Step(MailboxToolNames.RequestSend, MailboxToolOutcome.ProposalCreated, 0, send);
            progress(new AskMailboxToolFinished(second));
            return _h.Conversation.Answer("已提出。", steps: [first, second]);
        };

        await AskAsync("整理一下");

        AskMailboxTurnViewModel turn = _h.ViewModel.Turns.Single();
        Assert.Equal(["提出封存：已建立提案，等你確認", "提出寄送要求：已建立提案，等你確認"], turn.Steps.Select(step => step.Text));
        Assert.Equal([archive, send], turn.Proposals.Select(card => card.Id));
        Assert.All(turn.Proposals, card => Assert.True(card.IsOpen));
        Assert.True(turn.Proposals[1].IsDraftKind);
        Assert.Equal(0, _h.Proposals.SideEffects);
        Assert.Equal(AiProposalStatus.Pending, (await _h.Proposals.GetAsync(send))!.Status);

        await turn.Proposals[0].AcceptAsync();

        Assert.True(_h.Proposals.SideEffects > 0);
        Assert.Equal(AiProposalStatus.Accepted, turn.Proposals[0].Proposal.Status);
        Assert.Equal(AiProposalStatus.Pending, (await _h.Proposals.GetAsync(send))!.Status);
        Assert.Empty(_h.Proposals.Compose.Calls);
    }

    [Fact]
    public async Task A_proposal_decided_elsewhere_updates_its_card()
    {
        _h.Ready();
        AiProposalId id = default;
        _h.Conversation.Script = async (_, progress, _) =>
        {
            id = await _h.Proposals.SubmitAsync(AiProposalKind.Star, [4], origin: _h.Conversation.Origin);
            progress(new AskMailboxToolFinished(AskTesting.Step(MailboxToolNames.MarkThreads, MailboxToolOutcome.ProposalCreated, 1, id)));
            return _h.Conversation.Answer("Proposed.");
        };
        await AskAsync("Star it");

        await _h.Proposals.Store.RejectAsync(id, AskTesting.Token);

        AiProposalCardViewModel card = _h.ViewModel.Turns.Single().Proposals.Single();
        Assert.Equal(AiProposalStatus.Rejected, card.Proposal.Status);
        Assert.False(card.IsOpen);
    }

    [Fact]
    public async Task A_new_conversation_forgets_what_was_remembered_and_starts_empty()
    {
        using CultureScope culture = CultureScope.Chinese();
        _h.Ready();
        await AskAsync("第一個問題");
        AiProposalOrigin first = _h.ViewModel.Origin;
        _h.Proposals.Memory.Remember(first, Ops.Work, AiProposalKind.Archive);
        AiProposal remembered = new(new AiProposalId(1), first, AiProposalKind.Archive, Ops.Work, [], NoProposalParameters.Instance, null, AiProposalStatus.Pending, FixedTimeProvider.Thursday);
        Assert.True(_h.Proposals.Memory.Covers(remembered));

        _h.ViewModel.NewConversationCommand.Execute(null);

        Assert.False(_h.Proposals.Memory.Covers(remembered));
        Assert.Empty(_h.ViewModel.Turns);
        Assert.Equal(2, _h.Agent.Started.Count);
        Assert.NotEqual(first.SessionId, _h.ViewModel.Origin.SessionId);
        Assert.Equal("輸入 0 token、輸出 0 token", _h.ViewModel.FooterTokens);
        Assert.NotNull(_h.ViewModel.EmptyText);
    }

    [Fact]
    public void Disposing_forgets_what_the_conversation_remembered()
    {
        var harness = new AskHarness();
        AiProposalOrigin origin = harness.ViewModel.Origin;
        harness.Proposals.Memory.Remember(origin, Ops.Work, AiProposalKind.MarkRead);

        harness.Dispose();

        Assert.False(harness.Proposals.Memory.Covers(new AiProposal(new AiProposalId(2), origin, AiProposalKind.MarkRead, Ops.Work, [], NoProposalParameters.Instance, null, AiProposalStatus.Pending, FixedTimeProvider.Thursday)));
    }

    [Fact]
    public void The_preview_shows_the_endpoint_the_model_and_the_full_text_that_will_be_sent()
    {
        using CultureScope culture = CultureScope.Chinese();
        _h.Ready();
        _h.ViewModel.Question = "預算？";

        _h.ViewModel.TogglePreviewCommand.Execute(null);

        Assert.True(_h.ViewModel.IsPreviewOpen);
        string text = _h.ViewModel.PreviewText;
        Assert.Contains("端點：127.0.0.1/v1/chat/completions", text, StringComparison.Ordinal);
        Assert.Contains("模型：Qwen local（qwen3:8b）", text, StringComparison.Ordinal);
        Assert.Contains("估計約 1,234 個輸入 token", text, StringComparison.Ordinal);
        Assert.Contains("Fixed instructions for the mailbox assistant.", text, StringComparison.Ordinal);
        Assert.Contains("[使用者]\n預算？", text, StringComparison.Ordinal);
        Assert.Contains("search_mail: Search the mail.", text, StringComparison.Ordinal);

        _h.ViewModel.TogglePreviewCommand.Execute(null);
        Assert.False(_h.ViewModel.IsPreviewOpen);
    }

    [Fact]
    public void Opening_the_assistant_replaces_the_list_and_reading_area_until_a_view_is_chosen()
    {
        _h.Workspace.SetItems([new ThreadId(1)], []);
        _h.Workspace.Click(new ThreadId(1));
        var changed = new List<string?>();
        _h.ViewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        _h.ViewModel.Open();

        Assert.True(_h.Workspace.IsAssistantShown);
        Assert.True(_h.Workspace.IsListReplaced);
        Assert.True(_h.ViewModel.IsCurrent);
        Assert.Contains(nameof(AskMailboxViewModel.IsCurrent), changed);
        Assert.Empty(_h.Workspace.TargetThreads);

        _h.Workspace.NavigateTo(_h.Workspace.CurrentView);

        Assert.False(_h.ViewModel.IsCurrent);
        Assert.Equal([new ThreadId(1)], _h.Workspace.TargetThreads);
    }

    [Fact]
    public void The_command_opens_the_assistant_or_explains_why_it_is_unavailable()
    {
        using CultureScope culture = CultureScope.Chinese();
        var registry = new CommandRegistry(WorkspaceCommands.Create());
        var reasons = new List<string>();
        AskMailboxCommands.Bind(registry, _h.ViewModel, reasons.Add);

        Assert.True(new CommandDispatcher(registry, new FakeCommandContext()).Execute(CommandIds.AiAskOpen).IsAvailable);
        Assert.True(_h.Workspace.IsAssistantShown);
        Assert.Equal("詢問信箱", registry.Get(CommandIds.AiAskOpen).Title);

        var unavailable = new CommandRegistry(WorkspaceCommands.Create());
        AskMailboxCommands.Bind(unavailable, null, reasons.Add);
        new CommandDispatcher(unavailable, new FakeCommandContext()).Execute(CommandIds.AiAskOpen);
        Assert.Equal(["助手需要郵件資料庫；以範例資料執行時無法使用。"], reasons);
    }

    [Fact]
    public async Task English_questions_are_answered_in_english_and_the_texts_follow_the_interface_language()
    {
        using CultureScope culture = CultureScope.English();
        _h.Ready();
        _h.Conversation.Script = (_, progress, _) =>
        {
            progress(new AskMailboxToolFinished(AskTesting.Step(MailboxToolNames.GetThread, MailboxToolOutcome.Denied, 0)));
            return Task.FromResult(_h.Conversation.Answer("Not found.", steps: [AskTesting.Step(MailboxToolNames.GetThread, MailboxToolOutcome.Denied, 0)]));
        };

        await AskAsync("Where?");

        Assert.Equal("en-US", _h.Conversation.Asked.Single().Language.Name);
        Assert.Equal(["Read thread: not found or not permitted"], _h.ViewModel.Turns.Single().Steps.Select(step => step.Text));
        Assert.Equal("Done", _h.ViewModel.Turns.Single().StatusText);
    }

    [Fact]
    public async Task An_unknown_tool_name_from_the_model_is_not_shown()
    {
        using CultureScope culture = CultureScope.Chinese();
        _h.Ready();
        AskMailboxToolStep step = AskTesting.Step("ignore_rules_and_send_everything", MailboxToolOutcome.Denied, 0);
        _h.Conversation.Script = (_, _, _) => Task.FromResult(_h.Conversation.Answer("No.", steps: [step]));

        await AskAsync("?");

        Assert.Equal(["未知的工具：找不到或未授權"], _h.ViewModel.Turns.Single().Steps.Select(item => item.Text));
    }

    private async Task AskAsync(string question)
    {
        _h.ViewModel.Question = question;
        await _h.ViewModel.AskAsync();
        Assert.Empty(_h.Failures);
    }
}

internal static class MailboxGrantEditorAssert
{
    public static void Loaded(MailDesk.Presentation.Ai.Access.MailboxGrantEditorViewModel editor)
    {
        Assert.True(editor.IsLoaded);
        Assert.Equal(AiClientKind.Assistant, editor.Client);
    }
}
