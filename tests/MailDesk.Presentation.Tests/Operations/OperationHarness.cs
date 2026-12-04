using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Operations;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Shell;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Operations;

/// <summary>
/// 一組接好的操作介面：假的操作入口、復原堆疊與事實，加上真正的短暫通知、確認對話框與命令綁定。
/// </summary>
internal sealed class OperationHarness : IDisposable
{
    public OperationHarness(MailboxView? view = null, FakeOperationFacts? facts = null)
    {
        Workspace = new WorkspaceContext(view ?? Ops.Unified);
        Directory.Value = Ops.DirectoryOf(Ops.Work, Ops.Personal);
        List = new ThreadListViewModel(Workspace, Source, Directory, Mail.NoSync(), Time, new InlineSynchronizationContext());
        Tree = new FolderTreeViewModel(Directory, Workspace, Mail.NoSync(), Settings, new InlineSynchronizationContext());
        Toasts = FeedbackTest.Create(() => new ToastService(Time, Announcer));
        Confirmations = new ConfirmationService(Confirmation);
        Facts = facts ?? new FakeOperationFacts().With(Ops.FolderAccount(), 1, 2, 3, 4, 5);
        Service = new MailOperationService(Operations, Undo, Facts, Workspace, Toasts, Confirmations, Failures.Add);
        Bindings = new MailCommandBindings(Service, List, Failures.Add);
        Bindings.Bind(Registry);
        MovePicker = new MovePickerViewModel(Overlays, Facts, Workspace, Announcer, Service, Failures.Add);
        LabelPicker = new LabelPickerViewModel(Overlays, Facts, Labels, Announcer, Service, Failures.Add);
        Availability = new MailCommandAvailability(Facts, Workspace, Undo, new InlineSynchronizationContext());
        Context = new DirectCommandContext(Availability);
        Commands = new CommandDispatcher(Registry, Context);
        QuickActions = new QuickActionsViewModel(Settings, Commands, Bindings);
        Drops = new MailDropTargets(Facts, Workspace, Bindings);
    }

    public WorkspaceContext Workspace { get; }

    public FakeDirectory Directory { get; } = new();

    public InMemorySettingsStore Settings { get; } = new();

    public FolderTreeViewModel Tree { get; }

    public FakeThreadSource Source { get; } = new();

    public ThreadListViewModel List { get; }

    public FakeTime Time { get; } = new();

    public RecordingAnnouncer Announcer { get; } = new();

    public ToastService Toasts { get; }

    public RecordingConfirmationPresenter Confirmation { get; } = new();

    public ConfirmationService Confirmations { get; }

    public FakeOperationFacts Facts { get; }

    public FakeMailOperations Operations { get; } = new();

    public FakeUndoHistory Undo { get; } = new();

    public MailOperationService Service { get; }

    public MailCommandBindings Bindings { get; }

    public CommandRegistry Registry { get; } = new(WorkspaceCommands.Create());

    public RecordingPresenter Overlays { get; } = new();

    public FakeThreadLabels Labels { get; } = new();

    public MovePickerViewModel MovePicker { get; }

    public LabelPickerViewModel LabelPicker { get; }

    public MailCommandAvailability Availability { get; }

    public DirectCommandContext Context { get; }

    public CommandDispatcher Commands { get; }

    public QuickActionsViewModel QuickActions { get; }

    public MailDropTargets Drops { get; }

    public List<Exception> Failures { get; } = [];

    /// <summary>目前短暫通知的訊息；沒有通知時為 <see langword="null"/>。</summary>
    public string? Message => Toasts.CurrentToast?.Message;

    /// <summary>目前短暫通知上的動作文字；沒有動作時為 <see langword="null"/>。</summary>
    public string? ActionLabel => Toasts.CurrentToast?.Action?.Label;

    /// <summary>讓清單載入這些討論串，之後 <c>FindThread</c> 才讀得到它們的狀態。</summary>
    public async Task LoadAsync(params ThreadSummary[] threads)
    {
        Source.Data = _ => threads;
        await List.ActivateAsync(TestContext.Current.CancellationToken);
        await Tree.ActivateAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>資料夾窗格中一個帳號的節點。</summary>
    public AccountNodeViewModel Account(AccountId account) => Tree.Accounts.Single(node => node.Id == account);

    /// <summary>資料夾窗格中的一個資料夾或標籤節點。</summary>
    public FolderNodeViewModel Node(AccountId account, FolderId folder) =>
        Flatten(Account(account).Folders).Single(node => node.Id == folder);

    /// <summary>資料夾窗格中一個跨帳號的檢視。</summary>
    public CrossAccountItemViewModel CrossAccount(MailboxViewKind kind) =>
        Tree.CrossAccountItems.Single(item => item.Kind == kind);

    private static IEnumerable<FolderNodeViewModel> Flatten(IEnumerable<FolderNodeViewModel> nodes) =>
        nodes.SelectMany(node => Flatten(node.Children).Prepend(node));

    public void Dispose()
    {
        Availability.Dispose();
        Bindings.Dispose();
        Tree.Dispose();
        List.Dispose();
    }
}
