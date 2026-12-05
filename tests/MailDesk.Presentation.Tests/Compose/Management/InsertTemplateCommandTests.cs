using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Tests.Shell;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Compose.ComposeTest;

namespace MailDesk.Presentation.Tests.Compose.Management;

/// <summary><c>compose.insertTemplate</c>：有範本的來源時可用，執行時要求撰寫檢視顯示範本的選單。</summary>
public sealed class InsertTemplateCommandTests : IDisposable
{
    private readonly ComposeHarness _harness = new(WorkAccount);
    private readonly ComposeLauncher _launcher;
    private readonly CommandDispatcher _dispatcher;

    public InsertTemplateCommandTests()
    {
        var workspace = new WorkspaceContext(new MailboxView(MailboxViewKind.UnifiedInbox));
        _launcher = new ComposeLauncher(_harness.Services with { Templates = new FakeTemplateLibrary() }, workspace, new InMemorySettingsStore(), new FakeComposeHost());
        var commands = new ComposeCommands(_launcher, workspace, threads: null, _harness.Identities, send: null, files: null, _harness.Toasts, _harness.Failures.Add);
        var registry = new CommandRegistry(WorkspaceCommands.Create());
        commands.Bind(registry);
        _dispatcher = new CommandDispatcher(registry, new ComposeContext(commands));
    }

    public void Dispose() => _launcher.Dispose();

    private sealed class ComposeContext(ComposeCommands commands) : ICommandContext
    {
        public MailAccountState AccountState => MailAccountState.Operable;

        public CommandTarget? GetTarget(CommandTargetKind kind) => null;

        public string? FindUnavailableReason(string commandId, CommandTarget? target) => commands.FindUnavailableReason(commandId, target);
    }

    [Fact]
    public async Task The_command_is_available_with_templates_and_asks_the_active_compose_for_the_menu()
    {
        _harness.Drafts.Add(State(1, identity: WorkAccount.Id));
        Assert.True(await _launcher.OpenDraftAsync(new Core.Compose.DraftId(1), TestContext.Current.CancellationToken));
        ComposeViewModel compose = _launcher.Active!;
        int requested = 0;
        compose.TemplateMenuRequested += (_, _) => requested++;

        Assert.True(_dispatcher.GetAvailability(CommandIds.ComposeInsertTemplate).IsAvailable);
        _dispatcher.Execute(CommandIds.ComposeInsertTemplate);

        Assert.Equal(1, requested);
    }
}
