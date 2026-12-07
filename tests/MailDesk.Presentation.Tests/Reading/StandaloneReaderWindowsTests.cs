using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Workspace;
using static MailDesk.Presentation.Tests.Workspace.WorkspaceTesting;

namespace MailDesk.Presentation.Tests.Reading;

public sealed class StandaloneReaderWindowsTests
{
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
        var windows = new StandaloneReaderWindows(workspace, _platform);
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

    private (WorkspaceContext Workspace, StandaloneReaderWindows Windows) Create()
    {
        WorkspaceContext workspace = Loaded(5);
        return (workspace, new StandaloneReaderWindows(workspace, _platform));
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

        public IStandaloneReaderWindow Create(ThreadId thread, MessageId? fullContent)
        {
            var window = new FakeWindow(thread, fullContent);
            Created.Add(window);
            return window;
        }

    }

    private sealed class FakeWindow(ThreadId thread, MessageId? fullContent) : IStandaloneReaderWindow
    {
        public event EventHandler? Closed;

        public ThreadId Thread { get; } = thread;

        public MessageId? CreatedWithFullContent { get; } = fullContent;

        public int Shown { get; private set; }

        public int BroughtToFront { get; private set; }

        public List<MessageId> FullContent { get; } = [];

        public bool IsClosed { get; private set; }

        public void Show() => Shown++;

        public void BringToFront() => BroughtToFront++;

        public void ShowFullContent(MessageId message) => FullContent.Add(message);

        public void Close()
        {
            IsClosed = true;
            Closed?.Invoke(this, EventArgs.Empty);
        }
    }
}
