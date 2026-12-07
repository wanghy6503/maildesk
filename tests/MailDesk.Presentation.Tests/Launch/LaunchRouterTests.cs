using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Launch;
using MailDesk.Presentation.Reading.Files;
using MailDesk.Presentation.Startup;
using MailDesk.Presentation.Tests.Feedback;

namespace MailDesk.Presentation.Tests.Launch;

/// <summary>
/// 啟動路由：外殼載入前排隊、尚無帳號時排隊（上限）與第一個帳號新增後開啟、有動作與沒有動作時主視窗的處理，以及不合法的轉送參數。
/// </summary>
public sealed class LaunchRouterTests
{

    private readonly FakeLaunchShell _shell = new();
    private readonly RecordingLaunchDiagnostics _diagnostics = new();
    private readonly RecordingNewMessages _compose = new();
    private readonly RecordingFileViewer _files = new();
    private readonly FakeServices _services = new();
    private readonly NotificationBarService _notifications = new(new RecordingAnnouncer());
    private readonly ToastService _toasts = FeedbackTest.Create(() => new ToastService(new FakeTime(), new RecordingAnnouncer()));
    private readonly LaunchRouter _router;

    public LaunchRouterTests()
    {
        _compose.Log = _shell.Log;
        _files.Log = _shell.Log;
        _services.Add<IComposeLauncher>(_compose);
        _services.Add<IMessageFileViewer>(_files);
        _router = new LaunchRouter(_shell, _services, _notifications, _toasts, _diagnostics);
    }

    [Fact]
    public async Task Requests_received_before_the_shell_has_loaded_are_handled_in_order_afterwards()
    {
        _router.SubmitInitial(Options("--compose"));
        _router.SubmitForwarded([@"C:\mail\message.eml"]);
        _router.SubmitForwarded(["mailto:a@example.com?subject=Hello&body=Hi"]);
        _router.SubmitForwarded([]);

        Assert.Empty(_compose.Calls);
        Assert.Empty(_files.Opened);
        Assert.Empty(_shell.Calls);

        _router.ShellLoaded(hasAccounts: true);
        await _router.Processing;

        Assert.Equal(["compose", "file", "compose", "front"], _shell.Log);
        Assert.Null(_compose.Calls[0].Mailto);
        Assert.Null(_compose.Calls[0].Options);
        AssertHello(_compose.Calls[1].Mailto);
        Assert.Equal(new ComposeOpenOptions { SaveWhenLoaded = true }, _compose.Calls[1].Options);
        Assert.All(_compose.Calls, call => Assert.Null(call.ViewAccount));
        Assert.Equal([@"C:\mail\message.eml"], _files.Opened);
    }

    [Fact]
    public async Task A_request_with_an_action_opens_its_window_and_leaves_the_main_window_alone()
    {
        _router.ShellLoaded(hasAccounts: true);

        _router.SubmitForwarded(["--compose"]);
        _router.SubmitForwarded([@"C:\mail\message.eml"]);
        await _router.Processing;

        Assert.Equal(2, _shell.Log.Count(entry => entry is "compose" or "file"));
        Assert.Empty(_shell.Calls);
    }

    [Fact]
    public async Task A_request_without_an_action_brings_the_main_window_to_the_front()
    {
        _router.ShellLoaded(hasAccounts: true);

        _router.SubmitForwarded([]);
        _router.SubmitForwarded(["--background", "--theme=dark"]);
        await _router.Processing;

        Assert.Equal(["front", "front"], _shell.Calls);
        Assert.Empty(_compose.Calls);
    }

    [Fact]
    public async Task The_first_launch_without_an_action_does_not_touch_the_main_window()
    {
        _router.SubmitInitial(Options("--background"));
        _router.ShellLoaded(hasAccounts: true);
        await _router.Processing;

        Assert.Empty(_shell.Calls);
    }

    [Theory]
    [InlineData("--bogus")]
    [InlineData("--compose", "mailto:a@example.com")]
    [InlineData("notes.txt")]
    public async Task Invalid_forwarded_arguments_only_show_the_main_window_and_log_the_kind_of_error(params string[] arguments)
    {
        _router.ShellLoaded(hasAccounts: true);

        _router.SubmitForwarded(arguments);
        await _router.Processing;

        Assert.Equal(["front"], _shell.Calls);
        Assert.Empty(_compose.Calls);
        IReadOnlyList<StartupArgumentError> logged = Assert.Single(_diagnostics.Rejected);
        Assert.NotEmpty(logged);
    }

    [Fact]
    public async Task Without_an_account_new_messages_wait_and_the_account_wizard_opens_with_an_explanation()
    {
        _router.ShellLoaded(hasAccounts: false);

        _router.SubmitForwarded(["mailto:a@example.com?subject=Hello&body=Hi"]);
        _router.SubmitForwarded(["--compose"]);
        await _router.Processing;

        Assert.Empty(_compose.Calls);
        Assert.Equal(2, _router.PendingNewMessages);
        Assert.Equal(["front", "wizard", "front", "wizard"], _shell.Calls);
        Notification notification = Assert.Single(_notifications.Items);
        Assert.Equal(LaunchRouter.PendingNewMessagesNotificationId, notification.Id);
        Assert.Contains("2", notification.Message, StringComparison.Ordinal);
        Assert.Single(notification.Actions);
    }

    [Fact]
    public async Task The_waiting_new_messages_open_in_order_after_the_first_account_is_added()
    {
        _router.ShellLoaded(hasAccounts: false);
        _router.SubmitForwarded(["mailto:a@example.com?subject=Hello&body=Hi"]);
        _router.SubmitForwarded(["--compose"]);
        await _router.Processing;

        _router.AccountsChanged(hasAccounts: true);
        await _router.Processing;

        Assert.Equal(2, _compose.Calls.Count);
        AssertHello(_compose.Calls[0].Mailto);
        Assert.Null(_compose.Calls[1].Mailto);
        Assert.Equal(0, _router.PendingNewMessages);
        Assert.Empty(_notifications.Items);

        _router.AccountsChanged(hasAccounts: true);
        await _router.Processing;
        Assert.Equal(2, _compose.Calls.Count);
    }

    [Fact]
    public async Task At_most_ten_new_messages_wait_for_an_account_and_the_rest_are_dropped_and_logged()
    {
        _router.ShellLoaded(hasAccounts: false);

        for (int index = 0; index < LaunchRouter.MaxPendingNewMessages + 3; index++)
        {
            _router.SubmitForwarded(["--compose"]);
        }

        await _router.Processing;

        Assert.Equal(LaunchRouter.MaxPendingNewMessages, _router.PendingNewMessages);
        Assert.Equal(3, _diagnostics.Dropped);
        Assert.Contains("10", Assert.Single(_notifications.Items).Message, StringComparison.Ordinal);

        _router.AccountsChanged(hasAccounts: true);
        await _router.Processing;
        Assert.Equal(LaunchRouter.MaxPendingNewMessages, _compose.Calls.Count);
    }

    [Fact]
    public async Task New_messages_queued_before_the_shell_loads_wait_for_an_account_when_there_is_none()
    {
        _router.SubmitInitial(Options("--compose"));
        _router.AccountsChanged(hasAccounts: true);

        _router.ShellLoaded(hasAccounts: false);
        await _router.Processing;

        Assert.Empty(_compose.Calls);
        Assert.Equal(1, _router.PendingNewMessages);
    }

    [Fact]
    public async Task Opening_a_file_without_a_file_viewer_explains_that_the_file_cannot_be_opened()
    {
        var services = new FakeServices();
        var router = new LaunchRouter(_shell, services, _notifications, _toasts, _diagnostics);
        router.ShellLoaded(hasAccounts: true);

        router.SubmitForwarded([@"C:\mail\message.eml"]);
        await router.Processing;

        Assert.NotNull(_toasts.CurrentToast);
        Assert.Empty(_shell.Calls);
    }

    [Fact]
    public async Task A_failing_request_is_logged_and_the_next_one_still_runs()
    {
        _compose.Failure = new InvalidOperationException("boom");
        _router.ShellLoaded(hasAccounts: true);

        _router.SubmitForwarded(["--compose"]);
        _router.SubmitForwarded([]);
        await _router.Processing;

        Assert.Single(_diagnostics.Failures);
        Assert.Equal(["front"], _shell.Calls);
    }

    private static void AssertHello(MailtoMessage? message)
    {
        Assert.NotNull(message);
        Assert.Equal("a@example.com", Assert.Single(message.To).Address);
        Assert.Equal("Hello", message.Subject);
        Assert.Equal(["Hi"], message.BodyLines);
    }

    private static StartupOptions Options(params string[] args)
    {
        StartupOptionsParseResult result = StartupOptionsParser.Parse(args);
        Assert.True(result.IsValid);
        return result.Options;
    }

    private sealed class FakeLaunchShell : ILaunchShell
    {
        /// <summary>主視窗的操作：<c>front</c> 與 <c>wizard</c>。</summary>
        public List<string> Calls { get; } = [];

        /// <summary>所有動作依發生的順序，包含撰寫與檔案。</summary>
        public List<string> Log { get; } = [];

        public void BringMainWindowToFront()
        {
            Calls.Add("front");
            Log.Add("front");
        }

        public void OpenAccountWizard()
        {
            Calls.Add("wizard");
            Log.Add("wizard");
        }

    }

    private sealed class RecordingLaunchDiagnostics : ILaunchDiagnostics
    {
        public List<IReadOnlyList<StartupArgumentError>> Rejected { get; } = [];

        public int Dropped { get; private set; }

        public List<Exception> Failures { get; } = [];

        public void ForwardedArgumentsRejected(IReadOnlyList<StartupArgumentError> errors) => Rejected.Add(errors);

        public void PendingNewMessageDropped(int limit) => Dropped++;

        public void RequestFailed(Exception exception) => Failures.Add(exception);
    }

    private sealed class RecordingNewMessages : IComposeLauncher
    {
        public List<(AccountId? ViewAccount, MailtoMessage? Mailto, ComposeOpenOptions? Options)> Calls { get; } = [];

        public List<string>? Log { get; set; }

        public Exception? Failure { get; set; }

        public Task<bool> OpenDraftAsync(DraftId draft, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> StartFromMessageAsync(MessageId source, DraftKind kind, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> NewMessageAsync(AccountId? viewAccount, MailtoMessage? mailto = null, CancellationToken cancellationToken = default) =>
            Record(viewAccount, mailto, null);

        public Task<bool> NewMessageAsync(AccountId? viewAccount, MailtoMessage? mailto, ComposeOpenOptions options, CancellationToken cancellationToken = default) =>
            Record(viewAccount, mailto, options);

        private Task<bool> Record(AccountId? viewAccount, MailtoMessage? mailto, ComposeOpenOptions? options)
        {
            if (Failure is { } failure)
            {
                return Task.FromException<bool>(failure);
            }

            Calls.Add((viewAccount, mailto, options));
            Log?.Add("compose");
            return Task.FromResult(true);
        }
    }

    private sealed class RecordingFileViewer : IMessageFileViewer
    {
        public List<string> Opened { get; } = [];

        public List<string>? Log { get; set; }

        public Task<bool> OpenAsync(string path, CancellationToken cancellationToken = default)
        {
            Opened.Add(path);
            Log?.Add("file");
            return Task.FromResult(true);
        }
    }

    private sealed class FakeServices : IServiceProvider
    {
        private readonly Dictionary<Type, object> _services = [];

        public void Add<T>(T service)
            where T : class => _services[typeof(T)] = service;

        public object? GetService(Type serviceType) => _services.GetValueOrDefault(serviceType);
    }
}
