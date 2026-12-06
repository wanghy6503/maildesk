using MailDesk.Core.Ai.Proposals;
using MailDesk.Presentation.Ai.Proposals;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Ai.Proposals;

/// <summary>提案清單：待確認在前、最近處理過的在後，狀態改變時沿用同一張卡片；外部代理的通知依來源合併；開啟清單的命令。</summary>
public sealed class AiProposalListAndNoticeTests
{
    private readonly ProposalHarness _harness = new();
    private readonly QueuedSynchronizationContext _ui = new();

    [Fact]
    public async Task The_list_shows_waiting_proposals_oldest_first_then_recently_handled_ones()
    {
        using CultureScope culture = CultureScope.Chinese();
        AiProposalId first = await _harness.SubmitAsync(AiProposalKind.Archive, [1]);
        _harness.Time.Now += TimeSpan.FromMinutes(1);
        AiProposalId second = await _harness.SubmitAsync(AiProposalKind.Star, [2], origin: ProposalHarness.Agent);
        _harness.Time.Now += TimeSpan.FromMinutes(1);
        AiProposalId handled = await _harness.SubmitAsync(AiProposalKind.MarkRead, [3]);
        await _harness.Executor.RejectAsync(handled, ProposalHarness.Token);
        using AiProposalListViewModel list = List();

        await list.LoadAsync();

        Assert.Equal([first, second, handled], list.Items.Select(card => card.Id));
        Assert.Equal(2, list.PendingCount);
        Assert.Equal("待確認 2 項", list.PendingHeading);
        Assert.Equal(string.Empty, list.EmptyText);
        Assert.Equal(first, list.Selected!.Id);
        Assert.Equal("已拒絕", list.Items[2].StatusText);
    }

    [Fact]
    public async Task Accepting_from_the_list_keeps_the_same_card_selected_and_moves_it_to_the_handled_part()
    {
        AiProposalId first = await _harness.SubmitAsync(AiProposalKind.Archive, [1]);
        AiProposalId second = await _harness.SubmitAsync(AiProposalKind.Archive, [2]);
        using AiProposalListViewModel list = List();
        await list.LoadAsync(second);
        AiProposalCardViewModel card = list.Selected!;
        Assert.Equal(second, card.Id);

        await card.AcceptAsync();
        _ui.RunAll();
        await list.CurrentRefresh;

        Assert.Same(card, list.Selected);
        Assert.Equal([first, second], list.Items.Select(item => item.Id));
        Assert.Equal(1, list.PendingCount);
        Assert.False(list.Items[1].IsOpen);
    }

    [Fact]
    public async Task New_proposals_appear_in_the_open_list_and_expired_ones_leave_the_waiting_part()
    {
        using AiProposalListViewModel list = List();
        await list.LoadAsync();
        Assert.Empty(list.Items);

        AiProposalId id = await _harness.SubmitAsync(AiProposalKind.Archive, [1]);
        _ui.RunAll();
        await list.CurrentRefresh;
        Assert.Equal([id], list.Items.Select(item => item.Id));

        _harness.Time.Now += AiProposalRules.Lifetime;
        await _harness.Store.ExpireAsync(ProposalHarness.Token);
        _ui.RunAll();
        await list.CurrentRefresh;

        Assert.Equal(0, list.PendingCount);
        Assert.Equal(AiProposalStatus.Expired, Assert.Single(list.Items).Proposal.Status);
    }

    [Fact]
    public async Task Proposals_from_one_external_agent_share_one_notice_that_counts_them()
    {
        using CultureScope culture = CultureScope.Chinese();
        var bar = new NotificationBarService(new RecordingAnnouncer());
        int opened = 0;
        using var notice = new AiProposalNotice(_harness.Store, bar, new InlineSynchronizationContext(), () => { opened++; return Task.CompletedTask; }, _harness.Failures.Add);

        await _harness.SubmitAsync(AiProposalKind.Archive, [1], origin: ProposalHarness.Agent);
        await notice.Current;
        AiProposalId second = await _harness.SubmitAsync(AiProposalKind.Star, [2], origin: ProposalHarness.Agent);
        await notice.Current;
        await _harness.SubmitAsync(AiProposalKind.Archive, [3]);
        await notice.Current;

        Notification only = Assert.Single(bar.Items);
        Assert.Equal(AiProposalNotice.NotificationId("mcp-1"), only.Id);
        Assert.Equal("外部代理「Desk agent」提出 2 項待確認的動作", only.Title);

        await bar.InvokeActionAsync(only.Id, 0);
        Assert.Equal(1, opened);

        await _harness.Executor.RejectAsync(second, ProposalHarness.Token);
        await notice.Current;
        Assert.Equal("外部代理「Desk agent」提出 1 項待確認的動作", Assert.Single(bar.Items).Title);
    }

    [Fact]
    public async Task The_notice_goes_away_when_every_proposal_of_the_agent_is_handled_and_returns_for_a_new_one_after_dismissal()
    {
        var bar = new NotificationBarService(new RecordingAnnouncer());
        using var notice = new AiProposalNotice(_harness.Store, bar, new InlineSynchronizationContext(), () => Task.CompletedTask, _harness.Failures.Add);
        AiProposalId id = await _harness.SubmitAsync(AiProposalKind.Archive, [1], origin: ProposalHarness.Agent);
        await notice.Current;

        await _harness.Executor.AcceptAsync(id, new AiProposalDecision(NoProposalParameters.Instance), ProposalHarness.Token);
        await notice.Current;
        Assert.Empty(bar.Items);

        await _harness.SubmitAsync(AiProposalKind.Archive, [2], origin: ProposalHarness.Agent);
        await notice.Current;
        Assert.True(bar.Dismiss(AiProposalNotice.NotificationId("mcp-1")));
        await _harness.SubmitAsync(AiProposalKind.Archive, [3], origin: ProposalHarness.Agent);
        await notice.Current;

        Assert.Single(bar.Items);
        Assert.Empty(_harness.Failures);
    }

    [Fact]
    public void The_open_command_opens_the_list_or_explains_why_it_cannot()
    {
        var registry = new CommandRegistry(WorkspaceCommands.Create());
        var launcher = new RecordingLauncher();
        var reasons = new List<string>();
        AiProposalCommands.Bind(registry, launcher, reasons.Add);
        var dispatcher = new CommandDispatcher(registry, new FakeCommandContext());

        dispatcher.Execute(CommandIds.AiProposalsOpen);

        Assert.Equal(1, launcher.Opened);
        Assert.Empty(reasons);

        var unavailable = new CommandRegistry(WorkspaceCommands.Create());
        AiProposalCommands.Bind(unavailable, null, reasons.Add);
        new CommandDispatcher(unavailable, new FakeCommandContext()).Execute(CommandIds.AiProposalsOpen);
        Assert.Equal([AiProposalStrings.Get("Unavailable")], reasons);
    }

    private AiProposalListViewModel List() =>
        new(new AiProposalListServices(_harness.Store, _harness.CardServices, _harness.Identities, _ui));

    private sealed class RecordingLauncher : IAiProposalsLauncher
    {
        public int Opened { get; private set; }

        public void Open(AiProposalId? proposal = null) => Opened++;
    }
}
