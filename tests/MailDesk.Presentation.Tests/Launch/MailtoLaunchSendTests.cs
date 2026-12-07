using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Compose.Editor;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Launch;
using MailDesk.Presentation.Startup;
using MailDesk.Presentation.Tests.Compose;
using MailDesk.Presentation.Tests.Compose.Editor;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Shell;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Compose.ComposeTest;

namespace MailDesk.Presentation.Tests.Launch;

/// <summary>
/// <c>mailto:</c> 啟動的新信沒有修改就寄出：草稿的文件由程式寫入（還沒有 HTML 與純文字），寄送讀到的必須是編輯器序列化的內文。
/// 以真實的撰寫啟動器、撰寫檢視與寄送命令，搭配記憶體中的草稿服務與假的編輯器驗證。
/// </summary>
public sealed class MailtoLaunchSendTests : IDisposable
{
    private const string SerializedHtml = "<div dir=\"auto\"><div>Hi</div></div>";
    private const string SerializedText = "Hi";

    private readonly ComposeHarness _harness = new(WorkAccount);
    private readonly FakeComposeHost _host = new();
    private readonly WorkspaceContext _workspace = new(new MailboxView(MailboxViewKind.UnifiedInbox));
    private readonly ComposeLauncher _launcher;
    private readonly CommandDispatcher _dispatcher;
    private readonly SendRecorder _send;
    private readonly LaunchRouter _router;

    public MailtoLaunchSendTests()
    {
        // 草稿服務依 mailto: 建立新信：文件已寫入，HTML 與純文字還沒有（由編輯器保存時才產生）
        _harness.Drafts.CreateResult = request =>
        {
            DraftEditState created = State(1, identity: WorkAccount.Id, addresses: To([.. request.Mailto!.To.Select(address => address.Address)]), subject: request.Mailto.Subject ?? string.Empty);
            _harness.Drafts.Add(created with { BodyHtml = null, BodyText = null });
            return new DraftCreateResult(DraftCreateStatus.Created, new DraftId(1));
        };

        _launcher = new ComposeLauncher(_harness.Services, _workspace, new InMemorySettingsStore(), _host);
        _send = new SendRecorder(_harness.Drafts);
        var commands = new ComposeCommands(_launcher, _workspace, threads: null, _harness.Identities, _send, files: null, _harness.Toasts, _harness.Failures.Add);
        var registry = new CommandRegistry(WorkspaceCommands.Create());
        commands.Bind(registry);
        _dispatcher = new CommandDispatcher(registry, new SendContext(commands));

        var services = new SingleService(_launcher);
        _router = new LaunchRouter(new NoShell(), services, new NotificationBarService(new RecordingAnnouncer()), _harness.Toasts, new NoDiagnostics());
        _router.ShellLoaded(hasAccounts: true);
    }

    public void Dispose() => _launcher.Dispose();

    [Fact]
    public async Task Sending_a_mailto_message_without_changes_sends_the_body_serialized_by_the_editor()
    {
        _router.SubmitForwarded(["mailto:a@example.com?subject=Hello&body=Hi"]);
        await _router.Processing;
        ComposeViewModel compose = Assert.Single(_host.WindowsShown);
        await AttachEditorAsync(compose);

        // 使用者沒有任何修改，立即寄出（不等自動儲存的時間）
        Assert.True(_dispatcher.Execute(CommandIds.ComposeSend).IsAvailable);
        await EventuallyAsync(() => _send.Sent.Count == 1);

        DraftEditState sent = _send.Sent[0];
        Assert.Equal(SerializedHtml, sent.BodyHtml);
        Assert.Equal(SerializedText, sent.BodyText);
        Assert.True(sent.IsPristine);
        Assert.Empty(_harness.Failures);
    }

    [Fact]
    public async Task Without_saving_when_loaded_the_same_send_would_carry_no_serialized_body()
    {
        Assert.True(await _launcher.NewMessageAsync(null, StartupOptionsParser.Parse(["mailto:a@example.com?subject=Hello&body=Hi"]).Options.Mailto, TestContext.Current.CancellationToken));
        ComposeViewModel compose = Assert.Single(_host.WindowsShown);
        await AttachEditorAsync(compose);

        Assert.True(_dispatcher.Execute(CommandIds.ComposeSend).IsAvailable);
        await EventuallyAsync(() => _send.Sent.Count == 1);

        Assert.Null(_send.Sent[0].BodyHtml);
    }

    private static async Task AttachEditorAsync(ComposeViewModel compose)
    {
        var editor = new FakeComposeEditor
        {
            ContentResult = new ComposeEditorContentResult(
                ComposeEditorStatus.Applied,
                new ComposeEditorContent(0, """{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"Hi"}]}]}""", SerializedHtml, SerializedText, SerializedText, 0)),
        };
        compose.AttachEditor(editor);
        editor.RaiseReady();
        await EventuallyAsync(() => editor.Documents.Count > 0);
    }

    /// <summary>記錄寄送時草稿服務中保存的內容：真實的寄送從這份保存的草稿組裝郵件。</summary>
    private sealed class SendRecorder(FakeDraftService drafts) : IComposeSendHandler
    {
        public List<DraftEditState> Sent { get; } = [];

        public Task<bool> SendAsync(ComposeViewModel compose, ComposeSendAction action, CancellationToken cancellationToken)
        {
            Sent.Add(drafts.States[compose.Draft]);
            return Task.FromResult(false);
        }
    }

    private sealed class SendContext(ComposeCommands commands) : ICommandContext
    {
        public MailAccountState AccountState => MailAccountState.Operable;

        public CommandTarget? GetTarget(CommandTargetKind kind) => null;

        public string? FindUnavailableReason(string commandId, CommandTarget? target) => commands.FindUnavailableReason(commandId, target);
    }

    private sealed class SingleService(IComposeLauncher launcher) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(IComposeLauncher) ? launcher : null;
    }

    private sealed class NoShell : ILaunchShell
    {
        public void BringMainWindowToFront() => throw new InvalidOperationException("A new message must not touch the main window.");

        public void OpenAccountWizard() => throw new InvalidOperationException("There is an account.");
    }

    private sealed class NoDiagnostics : ILaunchDiagnostics
    {
        public void ForwardedArgumentsRejected(IReadOnlyList<StartupArgumentError> errors) => throw new InvalidOperationException("The arguments are valid.");

        public void PendingNewMessageDropped(int limit) => throw new InvalidOperationException("Nothing is queued.");

        public void RequestFailed(Exception exception) => throw new InvalidOperationException("The request failed.", exception);
    }
}
