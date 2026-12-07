using MailDesk.Core.Mailbox;
using MailDesk.Core.Maintenance;
using MailDesk.Core.Operations;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Maintenance;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Maintenance;

/// <summary>
/// 移除帳號的確認畫面列出的項目與數量、確認或取消的結果，以及帳號節點的「移除帳號」命令。
/// </summary>
public sealed class AccountRemovalFlowTests : IDisposable
{
    private static readonly AccountId Work = new(1);

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly FakeAccountRemoval _removal = new();
    private readonly RecordingConfirmationPresenter _dialogs = new();
    private readonly ConfirmationService _confirmations;
    private readonly List<Exception> _failures = [];

    public AccountRemovalFlowTests() => _confirmations = new ConfirmationService(_dialogs);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _culture.Dispose();

    [Fact]
    public void The_confirmation_lists_every_affected_item_with_its_count()
    {
        AccountRemovalImpact impact = FakeAccountRemoval.Server(Work) with
        {
            Drafts = 2,
            Outbox = 3,
            ScheduledOutbox = 1,
            LocalSchedules = 4,
            Rules = 5,
            SmartTriageEnabled = true,
            AssistantAccess = true,
            McpAccess = true,
        };

        ConfirmationRequest request = AccountRemovalConfirmation.Create(impact);

        Assert.Equal(
            ["編輯中的草稿：2 封", "待寄：3 封（其中排程中 1 封）", "本機排程（延後寄送、稍後處理、未回覆提醒）：4 個", "規則：5 條", "AI 智慧整理的設定", "AI 助手的信箱存取授權", "MCP 伺服器的信箱存取授權"],
            AccountRemovalConfirmation.Items(impact));
        Assert.Equal("移除帳號「青嶼科技」？", request.Title);
        Assert.Equal("移除帳號", request.PrimaryText);
        Assert.True(request.IsDestructive);
        Assert.Contains("• 規則：5 條", request.Message, StringComparison.Ordinal);
        Assert.Contains("伺服器上的郵件不受影響", request.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_outbox_without_scheduled_items_and_an_account_with_nothing_affected_are_described_plainly()
    {
        AccountRemovalImpact outboxOnly = FakeAccountRemoval.Server(Work) with { Outbox = 2 };
        AccountRemovalImpact nothing = FakeAccountRemoval.Server(Work);

        Assert.Equal(["待寄：2 封"], AccountRemovalConfirmation.Items(outboxOnly));
        Assert.Empty(AccountRemovalConfirmation.Items(nothing));
        Assert.Contains("沒有草稿、待寄、本機排程、規則或 AI 設定會受影響。", AccountRemovalConfirmation.Create(nothing).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_local_archive_confirmation_says_its_messages_are_deleted_permanently_and_how_many()
    {
        AccountRemovalImpact archive = FakeAccountRemoval.Server(Work, "本機封存") with { Address = string.Empty, IsLocalArchive = true, LocalArchiveMessages = 1234 };

        ConfirmationRequest request = AccountRemovalConfirmation.Create(archive);

        Assert.Equal(["本機封存的郵件：1,234 封（永久刪除）"], AccountRemovalConfirmation.Items(archive));
        Assert.Contains("永久刪除，無法復原", request.Message, StringComparison.Ordinal);
        Assert.Contains("1,234", request.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Confirming_removes_the_account_and_cancelling_changes_nothing()
    {
        _removal.Impacts[Work] = FakeAccountRemoval.Server(Work) with { Drafts = 1 };
        var flow = new AccountRemovalFlow(_removal, _failures.Add);

        Task<(AccountRemovalOutcome Outcome, string DisplayName)> cancelled = flow.RunAsync(Work, _confirmations, Token);
        (ConfirmationDialog dialog, TaskCompletionSource<ConfirmationResult> answer) = Assert.Single(_dialogs.Shown);
        Assert.Equal(ConfirmationChoice.Cancel, dialog.DefaultChoice);
        Assert.Contains("編輯中的草稿：1 封", dialog.Message, StringComparison.Ordinal);
        answer.SetResult(ConfirmationResult.Cancelled);
        Assert.Equal((AccountRemovalOutcome.Cancelled, "青嶼科技"), await cancelled);
        Assert.Empty(_removal.Removed);

        Task<(AccountRemovalOutcome Outcome, string DisplayName)> confirmed = flow.RunAsync(Work, _confirmations, Token);
        _dialogs.Shown[1].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        Assert.Equal((AccountRemovalOutcome.Removed, "青嶼科技"), await confirmed);
        Assert.Equal([Work], _removal.Removed);
        Assert.Equal("已移除帳號「青嶼科技」。", AccountRemovalFlow.ResultText(AccountRemovalOutcome.Removed, "青嶼科技"));
        Assert.Null(AccountRemovalFlow.ResultText(AccountRemovalOutcome.Cancelled, "青嶼科技"));
    }

    [Fact]
    public async Task A_missing_account_a_window_without_dialogs_and_a_failed_removal_are_reported_without_throwing()
    {
        var flow = new AccountRemovalFlow(_removal, _failures.Add);
        Assert.Equal(AccountRemovalOutcome.NotFound, (await flow.RunAsync(Work, _confirmations, Token)).Outcome);
        Assert.Empty(_dialogs.Shown);

        _removal.Impacts[Work] = FakeAccountRemoval.Server(Work);
        Assert.Equal(AccountRemovalOutcome.Cancelled, (await flow.RunAsync(Work, confirmations: null, Token)).Outcome);
        Assert.Empty(_removal.Removed);

        _removal.RemoveFailure = new InvalidOperationException("The database is locked.");
        Task<(AccountRemovalOutcome Outcome, string DisplayName)> failing = flow.RunAsync(Work, _confirmations, Token);
        _dialogs.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        Assert.Equal(AccountRemovalOutcome.Failed, (await failing).Outcome);
        Assert.Same(_removal.RemoveFailure, Assert.Single(_failures));
    }

    [Fact]
    public async Task The_command_removes_the_account_node_it_acts_on_and_explains_any_other_target()
    {
        ToastService toasts = FeedbackTest.Create(() => new ToastService(new FakeTime(), new RecordingAnnouncer()));
        _removal.Impacts[Work] = FakeAccountRemoval.Server(Work);
        var commands = new AccountRemovalCommands(new AccountRemovalFlow(_removal, _failures.Add), _confirmations, toasts);
        var registry = new CommandRegistry(WorkspaceCommands.Create());
        commands.Bind(registry);
        var context = new FolderContext { Target = FolderTarget.ForCollection(Work, new FolderId(5)) };
        var dispatcher = new CommandDispatcher(registry, context);

        Assert.True(dispatcher.Execute(CommandIds.FolderRemoveAccount).IsAvailable);
        await commands.CurrentWork;
        Assert.Equal("請在資料夾窗格中選擇要移除的帳號。", toasts.CurrentToast?.Message);
        Assert.Empty(_dialogs.Shown);

        context.Target = FolderTarget.ForAccount(Work);
        dispatcher.Execute(CommandIds.FolderRemoveAccount);
        _dialogs.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await commands.CurrentWork;

        Assert.Equal([Work], _removal.Removed);
        Assert.Equal("已移除帳號「青嶼科技」。", toasts.CurrentToast?.Message);
    }

    /// <summary>作用對象是資料夾窗格的一個項目、有可以操作的帳號的工作脈絡。</summary>
    private sealed class FolderContext : ICommandContext
    {
        public FolderTarget? Target { get; set; }

        public MailAccountState AccountState => MailAccountState.Operable;

        public CommandTarget? GetTarget(CommandTargetKind kind) =>
            kind == CommandTargetKind.Folder && Target is { } target ? new CommandTarget(CommandTargetKind.Folder, [target]) : null;
    }
}
