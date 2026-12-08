using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Accounts;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Ai.Ask;
using MailDesk.Presentation.Ai.Proposals;
using MailDesk.Presentation.Ai.Reading;
using MailDesk.Presentation.Ai.Triage;
using MailDesk.Presentation.Attention;
using MailDesk.Presentation.Calendar;
using MailDesk.Presentation.CommandPalette;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Contacts;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Operations;
using MailDesk.Presentation.Printing;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Rules;
using MailDesk.Presentation.Search;
using MailDesk.Presentation.Settings;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Shell;
using MailDesk.Presentation.ShortcutHelp;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Tests.Accounts;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Compose;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Operations;
using MailDesk.Presentation.Tests.Reading;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Shell;

/// <summary>
/// 外殼在啟動時綁定的命令必須覆蓋登錄表中每一個不是郵件操作的命令。
/// 這裡用的是外殼真正呼叫的同一組綁定，漏掉一個就會失敗。
/// </summary>
public sealed class ShellCommandBindingTests : IDisposable
{
    private sealed class StubEscapeContext : IEscapeContext
    {
        public bool HasOpenPopup => false;

        public bool HasModalOverlay => false;

        public SearchBoxState SearchBox => SearchBoxState.NotFocused;

        public bool FocusedControlHasTransientState => false;

        public int SelectionCount => 0;

        public bool IsSearchResult => false;

        public bool IsReadingViewInListPosition => false;

        public void CloseTopmostPopup()
        {
        }

        public void CancelModalOverlay()
        {
        }

        public void ClearSearchText()
        {
        }

        public void ReturnFocusToContentRegion()
        {
        }

        public void CancelTransientState()
        {
        }

        public void CollapseSelection()
        {
        }

        public void LeaveSearch()
        {
        }

        public void ReturnToList()
        {
        }
    }

    private readonly InMemorySettingsStore _settings = new();
    private readonly CommandRegistry _registry = new(WorkspaceCommands.Create());
    private readonly WorkspaceContext _workspace = new(new MailboxView(MailboxViewKind.UnifiedInbox));
    private readonly ShellViewModel _shell;
    private readonly AppearanceController _appearance;
    private readonly ThreadListViewModel _list;
    private readonly ReadingViewModel _reading;
    private readonly MailCommandBindings _mail;

    public ShellCommandBindingTests()
    {
        _shell = new ShellViewModel(_workspace, _settings, ShellTestValues.Limits, ShellTestValues.Breakpoints);
        _appearance = new AppearanceController(_settings);

        var store = new InMemoryShortcutSettingsStore(null);
        var shortcuts = new ShortcutService(_registry, store);
        var dispatcher = new CommandDispatcher(_registry, new FakeCommandContext());

        _shell.BindCommands(_registry);
        _appearance.BindCommands(_registry);
        WorkspaceCommandBindings.Bind(_registry, _workspace, _shell);
        EscapeHandling.Bind(_registry, new StubEscapeContext());
        new CommandPaletteViewModel(dispatcher, shortcuts, new RecordingPresenter()).BindCommand();
        new ShortcutHelpViewModel(_registry, shortcuts, new RecordingPresenter()).BindCommand();
        new AccountWizardViewModel(new FakeAccountUseCases(), new FakeOAuthClientRegistry(), new FakeWizardPlatform(), TimeProvider.System, new RecordingPresenter()).BindCommand(_registry);
        new AccountCommands(
            new SyncStatusViewModel(null, new StatusBarService(), new SynchronizationContext()),
            new FakeAccountUseCases(),
            new ToastService(TimeProvider.System, new RecordingAnnouncer())).Bind(_registry);
        (_list, _reading) = ReadingTesting.Create(_workspace);
        new ReadingCommandBindings(_reading, _ => { }).Bind(_registry);
        ReadingPrinting.Bind(_registry, _reading, printing: null, _ => { }, _ => { });

        _mail = new MailCommandBindings(
            new MailOperationService(
                new FakeMailOperations(),
                new FakeUndoHistory(),
                new FakeOperationFacts(),
                _workspace,
                new ToastService(TimeProvider.System, new RecordingAnnouncer()),
                new ConfirmationService(new RecordingConfirmationPresenter()),
                _ => { }),
            _list,
            _ => { });
        _mail.Bind(_registry);
        ContactsCommands.Bind(_registry, null, _ => { });
        CalendarCommands.Bind(_registry, null, _ => { });
        RulesCommands.Bind(_registry, null, () => null, _ => { });
        AiCommands.Bind(_registry, null, _ => { });
        SettingsCenterCommands.Bind(_registry, null);
        AiProposalCommands.Bind(_registry, null, _ => { });
        AskMailboxCommands.Bind(_registry, null, _ => { });
        AiReadingAssistantCommands.Bind(_registry, null, _ => { });
        SmartTriageCommands.Bind(_registry, null, _ => { });
        new AttentionCenterViewModel(new AttentionService(), TimeProvider.System).BindCommand(_registry);

        var launcher = new ComposeLauncher(null, _workspace, new InMemorySettingsStore(), new FakeComposeHost());
        new ComposeCommands(launcher, _workspace, null, null, null, null, null, _ => { }).Bind(_registry);

        var bar = new SearchBarViewModel(_workspace, new FakeDirectory(), _list, new SearchSuggestionEngine(null, null, TimeProvider.System), null, new InlineSynchronizationContext(), _ => { });
        new SavedSearchesViewModel(
            _workspace,
            bar,
            null,
            new ConfirmationService(new RecordingConfirmationPresenter()),
            new ToastService(TimeProvider.System, new RecordingAnnouncer()),
            new RecordingPresenter(),
            new InlineSynchronizationContext(),
            _ => { }).BindCommand(_registry);
        new SearchDescribeViewModel(
            new RecordingPresenter(),
            _workspace,
            bar,
            null,
            new AiAvailability(null, null, new InlineSynchronizationContext(), []),
            TimeProvider.System,
            _ => { }).BindCommand(_registry);
    }

    public void Dispose()
    {
        _mail.Dispose();
        _reading.Dispose();
        _list.Dispose();
    }

    [Fact]
    public void Every_command_that_is_not_a_mail_operation_has_an_executor()
    {
        IReadOnlyList<CommandDefinition> incomplete = _registry.FindIncompleteCommands();

        Assert.True(
            incomplete.Count == 0,
            "These commands would do nothing when invoked: " + string.Join(", ", incomplete.Select(definition => definition.Id)));
    }

    [Fact]
    public void The_reading_pane_commands_move_the_pane_and_the_folder_pane_command_toggles_it()
    {
        Execute(CommandIds.ReadingPaneBottom);
        Assert.Equal(ReadingPanePosition.Bottom, _shell.ReadingPanePosition);

        Execute(CommandIds.ReadingPaneOff);
        Assert.Equal(ReadingPanePosition.Off, _shell.ReadingPanePosition);

        Execute(CommandIds.ReadingPaneRight);
        Assert.Equal(ReadingPanePosition.Right, _shell.ReadingPanePosition);
        Assert.Equal(ReadingPanePosition.Right, _workspace.ReadingPanePosition);

        Execute(CommandIds.ToggleFolderPane);
        Assert.False(_shell.IsFolderPaneExpanded);
    }

    [Fact]
    public void The_appearance_commands_change_the_saved_preferences()
    {
        Execute(CommandIds.ThemeDark);
        Execute(CommandIds.DensityCompact);
        Execute(CommandIds.FontScaleIncrease);

        AppearancePreferences saved = _settings.Read(AppearancePreferences.SectionName, new AppearancePreferences());
        Assert.Equal(ThemePreference.Dark, saved.Theme);
        Assert.Equal(Density.Compact, saved.Density);
        Assert.Equal(TextSize.Large, saved.TextSize);
        Assert.Equal(LayoutAdaptation.TextScale(TextSize.Large), _appearance.TextScale);
    }

    [Fact]
    public void The_focus_commands_ask_the_shell_to_move_to_each_region()
    {
        List<FocusRegion> requested = [];
        _workspace.Focus.FocusRequested += (_, target) => requested.Add(target.Region);

        Execute(CommandIds.FocusList);
        Execute(CommandIds.FocusNavigation);
        Execute(CommandIds.FocusReading);
        Execute(CommandIds.FocusSearch);
        Execute(CommandIds.FocusNextRegion);

        Assert.Equal([FocusRegion.List, FocusRegion.Navigation, FocusRegion.Reading, FocusRegion.TitleSearch], requested[..4]);
        Assert.Equal(5, requested.Count);
    }

    [Fact]
    public void The_navigation_commands_change_the_current_view()
    {
        Execute(CommandIds.GoToStarred);

        Assert.Equal(MailboxViewKind.Starred, _workspace.CurrentView.Kind);
    }

    [Fact]
    public void The_list_filter_commands_change_the_filter_of_the_current_view()
    {
        Execute(CommandIds.ListFilterUnread);

        Assert.Equal(ThreadFilter.Unread, _workspace.CurrentView.Filter);
    }

    private void Execute(string commandId) =>
        new CommandDispatcher(_registry, new FakeCommandContext()).Execute(commandId);
}
