using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Presentation.Ai.Proposals;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Operations;

namespace MailDesk.Presentation.Tests.Ai.Proposals;

/// <summary>提案卡片：來源、種類、受影響的討論串與展開、模型的說明、參數的修改與檢查、狀態與按鈕、「不再詢問」只在整理類。</summary>
public sealed class AiProposalCardViewModelTests
{
    private readonly ProposalHarness _harness = new();

    [Fact]
    public async Task A_card_shows_the_source_the_kind_the_threads_and_the_explanation_as_plain_text()
    {
        using CultureScope culture = CultureScope.Chinese();
        AiProposalCardViewModel card = await CardAsync(AiProposalKind.Archive, [.. Enumerable.Range(1, 12).Select(i => (long)i)], origin: ProposalHarness.Agent, explanation: "  <b>These are done</b>  ");

        Assert.Equal("外部代理「Desk agent」", card.SourceText);
        Assert.Equal("封存 12 個討論串", card.Title);
        Assert.Equal("待確認", card.StatusText);
        Assert.Equal("<b>These are done</b>", card.Explanation);
        Assert.True(card.HasExplanation);
        Assert.Equal(12, card.Threads.Count);
        Assert.Equal(("Sender 1", "Subject 1"), (card.Threads[0].Sender, card.Threads[0].Subject));
        Assert.False(card.IsDraftKind);
        Assert.True(card.ShowsRemember);
        Assert.True(card.CanRemember);
        Assert.True(card.AcceptCommand.CanExecute(null));
    }

    [Fact]
    public async Task More_than_ten_threads_are_collapsed_until_expanded()
    {
        using CultureScope culture = CultureScope.Chinese();
        AiProposalCardViewModel card = await CardAsync(AiProposalKind.MarkRead, [.. Enumerable.Range(1, 13).Select(i => (long)i)]);

        Assert.Equal(AiProposalCardViewModel.CollapsedThreadCount, card.VisibleThreads.Count);
        Assert.True(card.CanExpand);
        Assert.Equal("顯示其餘 3 個", card.ExpandText);

        card.ExpandCommand.Execute(null);

        Assert.Equal(13, card.VisibleThreads.Count);
        Assert.False(card.CanExpand);
        Assert.False(card.ExpandCommand.CanExecute(null));
    }

    [Fact]
    public async Task Ten_threads_or_fewer_need_no_expanding()
    {
        using CultureScope culture = CultureScope.Chinese();
        AiProposalCardViewModel card = await CardAsync(AiProposalKind.Star, [.. Enumerable.Range(1, 10).Select(i => (long)i)]);

        Assert.Equal(10, card.VisibleThreads.Count);
        Assert.False(card.CanExpand);
    }

    [Fact]
    public async Task The_move_destination_can_be_changed_before_accepting()
    {
        using CultureScope culture = CultureScope.Chinese();
        AiProposalCardViewModel card = await CardAsync(AiProposalKind.Move, [1], new MoveParameters(Ops.Projects));
        Assert.Equal(Ops.Projects, card.SelectedDestination!.Id);
        Assert.DoesNotContain(card.Destinations, target => target.Id == Ops.Sent || target.Id == Ops.Drafts);

        card.SelectedDestination = card.Destinations.Single(target => target.Id == Ops.Receipts);
        await card.AcceptAsync();

        Assert.Equal(Ops.Receipts, _harness.Operations.Last.Action.Target);
        Assert.Equal("已採用", card.StatusText);
        Assert.False(card.IsOpen);
        Assert.False(card.AcceptCommand.CanExecute(null));
        Assert.False(card.CanRemember);
    }

    [Fact]
    public async Task A_destination_that_no_longer_exists_must_be_chosen_again()
    {
        using CultureScope culture = CultureScope.Chinese();
        AiProposalCardViewModel card = await CardAsync(AiProposalKind.Move, [1], new MoveParameters(new FolderId(999)));

        Assert.Null(card.SelectedDestination);
        await card.AcceptAsync();

        Assert.Equal("請選擇要搬移到的資料夾或標籤。", card.Message);
        Assert.Empty(_harness.Operations.Calls);
        Assert.True(card.IsOpen);
    }

    [Fact]
    public async Task Label_changes_are_exclusive_per_label_and_at_least_one_is_needed()
    {
        using CultureScope culture = CultureScope.Chinese();
        AiProposalCardViewModel card = await CardAsync(AiProposalKind.Label, [40], new LabelParameters([Ops.Travel], []));
        AiProposalLabelOption travel = card.Labels.Single(option => option.Id == Ops.Travel);
        AiProposalLabelOption news = card.Labels.Single(option => option.Id == Ops.News);
        Assert.True(travel.Add);

        travel.Remove = true;
        Assert.False(travel.Add);
        travel.Remove = false;
        await card.AcceptAsync();
        Assert.Equal("請至少選擇一個要加上或去掉的標籤。", card.Message);

        news.Add = true;
        await card.AcceptAsync();

        Assert.Equal((MailActionKind.AddLabel, (FolderId?)Ops.News), (Assert.Single(_harness.Operations.Calls).Action.Kind, _harness.Operations.Last.Action.Target));
        Assert.Null(card.Message);
    }

    [Fact]
    public async Task The_snooze_time_shows_in_local_time_and_can_be_changed()
    {
        using CultureScope culture = CultureScope.Chinese();
        AiProposalCardViewModel card = await CardAsync(AiProposalKind.Snooze, [1], new SnoozeParameters(new DateTimeOffset(2026, 12, 25, 1, 0, 0, TimeSpan.Zero)));
        Assert.Equal((new DateTime(2026, 12, 25), "09:00"), (card.SnoozeDate!.Value, card.SnoozeTime));

        card.SnoozeTime = "9 o'clock";
        await card.AcceptAsync();
        Assert.Equal("時間要寫成「時:分」，例如 14:30。", card.Message);

        card.SnoozeTime = "07:00";
        card.SnoozeDate = new DateTime(2026, 12, 24);
        await card.AcceptAsync();
        Assert.Equal("喚回時間必須晚於現在。", card.Message);

        card.SnoozeTime = "18:30";
        await card.AcceptAsync();

        Assert.Equal(new DateTimeOffset(2026, 12, 24, 18, 30, 0, TimeSpan.FromHours(8)), Assert.Single(_harness.Snooze.Snoozed).WakeAt);
    }

    [Fact]
    public async Task Draft_fields_can_be_edited_and_invalid_recipients_are_explained_without_any_call()
    {
        using CultureScope culture = CultureScope.Chinese();
        AiProposalCardViewModel card = await CardAsync(AiProposalKind.CreateDraft, [], ProposalHarness.Draft("a@example.com"));
        Assert.True(card.IsNewDraft);
        Assert.True(card.IsDraftKind);
        Assert.False(card.ShowsRemember);
        Assert.Equal("採用後建立草稿並開啟撰寫視窗；不會自動寄出。", card.NoAutoSendText);
        Assert.Equal(("a@example.com", "cc@example.org", "Hello", "First line\nSecond line"), (card.To, card.Cc, card.Subject, card.Body));
        Assert.Equal(["Me <me@example.com>", "Sales <sales@example.com>"], card.Identities.Select(option => option.Text));
        Assert.Equal(ProposalHarness.WorkIdentity.Id, card.SelectedIdentity!.Id);

        card.To = "a@example.com, not an address";
        await card.AcceptAsync();
        Assert.Equal("收件者要是電子郵件位址，以逗號分隔。", card.Message);
        Assert.Equal(0, _harness.SideEffects);

        card.To = "x@example.com; y@example.net";
        card.Subject = "Changed";
        card.Body = "New body";
        card.SelectedIdentity = card.Identities[1];
        card.RememberForSession = true;
        await card.AcceptAsync();

        var draft = (DraftParameters)(await _harness.GetAsync(card.Id))!.Parameters;
        Assert.Equal(["x@example.com", "y@example.net"], draft.To);
        Assert.Equal(("Changed", "New body"), (draft.Subject, draft.Body));
        Assert.Equal(ProposalHarness.WorkAlias.Id, Assert.Single(_harness.Drafts.Saved).Identity);
        Assert.False(_harness.Memory.Covers((await _harness.GetAsync(card.Id))! with { Status = AiProposalStatus.Pending }));
    }

    [Fact]
    public async Task A_send_request_card_needs_a_recipient_and_says_the_user_presses_send()
    {
        using CultureScope culture = CultureScope.Chinese();
        AiProposalCardViewModel card = await CardAsync(AiProposalKind.RequestSend, [], ProposalHarness.Draft("a@example.com"));
        Assert.Equal("採用後開啟草稿並把焦點放在「傳送」；不會自動寄出，由你按下傳送。", card.NoAutoSendText);

        card.To = string.Empty;
        await card.AcceptAsync();

        Assert.Equal("寄送要求至少要有一位收件者。", card.Message);
        Assert.Equal(0, _harness.SideEffects);
    }

    [Fact]
    public async Task Remembering_from_the_card_covers_the_same_conversation_account_and_kind()
    {
        using CultureScope culture = CultureScope.Chinese();
        AiProposalCardViewModel card = await CardAsync(AiProposalKind.Archive, [1]);
        card.RememberForSession = true;

        await card.AcceptAsync();

        AiProposalId next = await _harness.SubmitAsync(AiProposalKind.Archive, [2]);
        Assert.True(_harness.Memory.Covers((await _harness.GetAsync(next))!));
    }

    [Fact]
    public async Task Rejecting_marks_the_card_rejected_and_runs_nothing()
    {
        using CultureScope culture = CultureScope.Chinese();
        AiProposalCardViewModel card = await CardAsync(AiProposalKind.Archive, [1]);

        Assert.True(await card.RejectAsync());

        Assert.Equal("已拒絕", card.StatusText);
        Assert.False(card.IsOpen);
        Assert.False(card.RejectCommand.CanExecute(null));
        Assert.Equal(0, _harness.SideEffects);
    }

    [Fact]
    public async Task A_proposal_handled_elsewhere_is_explained_and_the_card_follows_its_status()
    {
        using CultureScope culture = CultureScope.Chinese();
        AiProposalCardViewModel card = await CardAsync(AiProposalKind.Archive, [1]);
        await _harness.Executor.RejectAsync(card.Id, ProposalHarness.Token);

        await card.AcceptAsync();

        Assert.Equal("這個提案已經處理過或已過期。", card.Message);
        Assert.Equal("已拒絕", card.StatusText);
        Assert.Equal(0, _harness.SideEffects);
    }

    [Fact]
    public async Task A_failed_proposal_shows_the_reason_without_saying_which_item()
    {
        using CultureScope culture = CultureScope.Chinese();
        AiProposalCardViewModel card = await CardAsync(AiProposalKind.Archive, [1, 2]);
        _harness.Policy.DeniedThreads.Add(new ThreadId(2));

        await card.AcceptAsync();

        Assert.Equal("執行失敗：授權已改變，或作用的郵件已不存在或不在授權範圍內；沒有做任何變更。", card.StatusText);
        Assert.DoesNotContain("2", card.StatusText, StringComparison.Ordinal);
    }

    private async Task<AiProposalCardViewModel> CardAsync(
        AiProposalKind kind,
        long[] threads,
        AiProposalParameters? parameters = null,
        AiProposalOrigin? origin = null,
        string? explanation = null)
    {
        AiProposalId id = await _harness.SubmitAsync(kind, threads, parameters, origin, explanation);
        return _harness.Card((await _harness.GetAsync(id))!);
    }
}
