using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Shell;
using MailDesk.Presentation.Tests.Shell;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.Reading;

public sealed class StandaloneReaderWindowsTests
{
    private static readonly ScreenArea Primary = new(0, 0, 1920, 1040);
    private static readonly ScreenArea Right = new(1920, 0, 1920, 1040);

    private readonly InMemorySettingsStore _settings = new();
    private readonly FakePlatform _platform = new();

    [Fact]
    public void Opening_a_thread_that_already_has_a_window_brings_that_window_to_the_front_instead_of_opening_another()
    {
        (WorkspaceContext workspace, StandaloneReaderWindows windows) = Create();

        windows.Open(T(2));
        windows.Open(T(2));

        FakeWindow window = Assert.Single(_platform.Created);
        Assert.Equal(T(2), window.Thread);
        Assert.Equal(1, window.Shown);
        Assert.Equal(1, window.BroughtToFront);
        Assert.Equal([T(2)], windows.OpenThreads);
    }

    [Fact]
    public void Each_thread_gets_its_own_window_and_a_closed_window_is_forgotten()
    {
        (_, StandaloneReaderWindows windows) = Create();

        windows.Open(T(1));
        windows.Open(T(2));
        _platform.Created[0].Close();
        windows.Open(T(1));

        Assert.Equal([T(1), T(2), T(1)], _platform.Created.Select(window => window.Thread));
        Assert.Equal(0, _platform.Created[2].BroughtToFront);
        Assert.Equal(2, windows.OpenThreads.Count);
    }

    [Fact]
    public void Showing_the_full_content_opens_the_thread_with_that_message_untruncated_or_tells_the_existing_window()
    {
        (_, StandaloneReaderWindows windows) = Create();

        windows.Open(T(1), new MessageId(11));
        windows.Open(T(1), new MessageId(12));

        FakeWindow window = Assert.Single(_platform.Created);
        Assert.Equal(new MessageId(11), window.CreatedWithFullContent);
        Assert.Equal([new MessageId(12)], window.FullContent);
        Assert.Equal(1, window.BroughtToFront);
    }

    [Fact]
    public void The_command_is_not_available_without_a_selection_or_with_several_selected_threads()
    {
        WorkspaceContext workspace = Loaded(5);
        workspace.Focus.NotifyFocused(FocusRegion.List, null);
        var windows = new StandaloneReaderWindows(workspace, _settings, _platform);
        var registry = new CommandRegistry(WorkspaceCommands.Create());
        (ThreadListViewModel list, ReadingViewModel reading) = ReadingTesting.Create(workspace);
        using (list)
        using (reading)
        {
            var bindings = new ReadingCommandBindings(reading, _ => { }) { OpenInNewWindow = thread => windows.Open(thread) };
            bindings.Bind(registry);
            var commands = new CommandDispatcher(registry, new WorkspaceTargets(workspace));

            Assert.False(commands.Execute(CommandIds.ReadingOpenInNewWindow).IsAvailable);

            workspace.Click(T(2));
            workspace.Toggle(T(4));
            Assert.False(commands.Execute(CommandIds.ReadingOpenInNewWindow).IsAvailable);
            Assert.Empty(_platform.Created);

            workspace.Click(T(3));
            Assert.True(commands.Execute(CommandIds.ReadingOpenInNewWindow).IsAvailable);
            Assert.Equal(T(3), Assert.Single(_platform.Created).Thread);
        }
    }

    [Fact]
    public void Closing_returns_keyboard_focus_to_the_thread_in_the_list_when_the_main_window_is_visible()
    {
        (WorkspaceContext workspace, StandaloneReaderWindows windows) = Create();
        workspace.Click(T(4));
        List<FocusTarget> focus = workspace.FollowFocus();
        windows.Open(T(2));

        _platform.Created[0].Close();

        // 討論串不在選取中：只選取它（不開啟），清單的焦點列才是它
        Assert.Equal([T(2)], workspace.SelectedThreads);
        Assert.Equal(T(2), workspace.Lead);
        Assert.Equal(new FocusTarget(FocusRegion.List, null), Assert.Single(focus));
    }

    [Fact]
    public void Closing_does_not_move_focus_when_the_main_window_is_not_visible()
    {
        (WorkspaceContext workspace, StandaloneReaderWindows windows) = Create();
        workspace.Click(T(4));
        List<FocusTarget> focus = workspace.FollowFocus();
        windows.Open(T(2));
        _platform.IsMainWindowVisible = false;

        _platform.Created[0].Close();

        Assert.Empty(focus);
        Assert.Equal([T(4)], workspace.SelectedThreads);
    }

    [Fact]
    public void Closing_does_not_move_focus_when_the_thread_is_no_longer_in_the_list()
    {
        (WorkspaceContext workspace, StandaloneReaderWindows windows) = Create();
        workspace.Click(T(4));
        List<FocusTarget> focus = workspace.FollowFocus();
        windows.Open(T(2));
        workspace.Remove(RemovalReason.OtherSource, 2);

        _platform.Created[0].Close();

        Assert.Empty(focus);
        Assert.Equal([T(4)], workspace.SelectedThreads);
    }

    [Fact]
    public void Closing_all_windows_when_the_main_window_closes_moves_no_focus_and_opens_nothing_afterwards()
    {
        (WorkspaceContext workspace, StandaloneReaderWindows windows) = Create();
        List<FocusTarget> focus = workspace.FollowFocus();
        windows.Open(T(1));
        windows.Open(T(2));

        windows.CloseAll();
        windows.Open(T(3));

        Assert.All(_platform.Created, window => Assert.True(window.IsClosed));
        Assert.Equal(2, _platform.Created.Count);
        Assert.Empty(windows.OpenThreads);
        Assert.Empty(focus);
    }

    [Fact]
    public void Without_a_saved_placement_the_operating_system_places_the_window()
    {
        (_, StandaloneReaderWindows windows) = Create();

        windows.Open(T(1));

        Assert.Null(_platform.Created[0].ShownAt);
    }

    [Fact]
    public void The_placement_of_the_last_closed_window_is_saved_in_its_own_section_and_used_for_the_next_one()
    {
        (_, StandaloneReaderWindows windows) = Create();
        windows.Open(T(1));
        _platform.Created[0].Placement = Bounds(300, 200, 900, 700);

        _platform.Created[0].Close();
        windows.Open(T(2));

        Assert.Equal(Bounds(300, 200, 900, 700), _settings.Read<WindowPlacement?>(StandaloneReaderWindows.PlacementSectionName, null));
        Assert.Null(_settings.Read<WindowPlacement?>(WindowPlacement.SectionName, null));
        Assert.Equal(Bounds(300, 200, 900, 700), _platform.Created[1].ShownAt);
    }

    [Fact]
    public void Windows_opened_while_others_are_open_are_offset_so_they_do_not_cover_each_other_exactly()
    {
        _settings.Write(StandaloneReaderWindows.PlacementSectionName, Bounds(300, 200, 900, 700));
        (_, StandaloneReaderWindows windows) = Create();

        windows.Open(T(1));
        windows.Open(T(2));
        windows.Open(T(3));

        Assert.Equal(
            [Bounds(300, 200, 900, 700), Bounds(324, 224, 900, 700), Bounds(348, 248, 900, 700)],
            _platform.Created.Select(window => window.ShownAt));
    }

    [Fact]
    public void A_placement_on_a_screen_that_is_gone_is_moved_to_the_primary_screen_and_kept_within_it()
    {
        // 上次關在右側的第二台螢幕，現在只剩主要螢幕
        _settings.Write(StandaloneReaderWindows.PlacementSectionName, Bounds(2200, 100, 2400, 700) with { IsMaximized = true });
        _platform.WorkAreas = [Primary];
        (_, StandaloneReaderWindows windows) = Create();

        windows.Open(T(1));

        WindowPlacement shown = _platform.Created[0].ShownAt!;
        Assert.Equal(1920, shown.Width);
        Assert.Equal(700, shown.Height);
        Assert.Equal(0, shown.Left);
        Assert.Equal(170, shown.Top);
        Assert.True(shown.IsMaximized);
    }

    [Fact]
    public void A_placement_still_reachable_on_the_second_screen_stays_there()
    {
        _settings.Write(StandaloneReaderWindows.PlacementSectionName, Bounds(2200, 100, 900, 700));
        _platform.WorkAreas = [Primary, Right];
        (_, StandaloneReaderWindows windows) = Create();

        windows.Open(T(1));

        Assert.Equal(Bounds(2200, 100, 900, 700), _platform.Created[0].ShownAt);
    }

    private static WindowPlacement Bounds(double left, double top, double width, double height) =>
        new() { Left = left, Top = top, Width = width, Height = height };

    private (WorkspaceContext Workspace, StandaloneReaderWindows Windows) Create()
    {
        WorkspaceContext workspace = Loaded(5);
        return (workspace, new StandaloneReaderWindows(workspace, _settings, _platform));
    }

    /// <summary>與外殼相同的對應：單一討論串的作用對象是工作脈絡的 <see cref="WorkspaceContext.TargetThread"/>。</summary>
    private sealed class WorkspaceTargets(WorkspaceContext workspace) : ICommandContext
    {
        public MailAccountState AccountState => MailAccountState.Operable;

        public CommandTarget? GetTarget(CommandTargetKind kind) =>
            kind == CommandTargetKind.SingleConversation && workspace.TargetThread is { } thread
                ? new CommandTarget(kind, [thread])
                : null;
    }

    private sealed class FakePlatform : IStandaloneReaderPlatform
    {
        public List<FakeWindow> Created { get; } = [];

        public bool IsMainWindowVisible { get; set; } = true;

        public IReadOnlyList<ScreenArea> WorkAreas { get; set; } = [Primary];

        public IStandaloneReaderWindow Create(ThreadId thread, MessageId? fullContent)
        {
            var window = new FakeWindow(thread, fullContent);
            Created.Add(window);
            return window;
        }

        public StandaloneReaderScreen Screen() => new(WorkAreas, Primary, 480, 360, 48);
    }

    private sealed class FakeWindow(ThreadId thread, MessageId? fullContent) : IStandaloneReaderWindow
    {
        public event EventHandler? Closed;

        public ThreadId Thread { get; } = thread;

        public MessageId? CreatedWithFullContent { get; } = fullContent;

        public WindowPlacement? Placement { get; set; }

        public int Shown { get; private set; }

        public WindowPlacement? ShownAt { get; private set; }

        public int BroughtToFront { get; private set; }

        public List<MessageId> FullContent { get; } = [];

        public bool IsClosed { get; private set; }

        public void Show(WindowPlacement? placement)
        {
            Shown++;
            ShownAt = placement;
        }

        public void BringToFront() => BroughtToFront++;

        public void ShowFullContent(MessageId message) => FullContent.Add(message);

        public void Close()
        {
            IsClosed = true;
            Closed?.Invoke(this, EventArgs.Empty);
        }
    }
}
