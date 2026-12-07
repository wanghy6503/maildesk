using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Reading.Files;
using MailDesk.Presentation.Startup;

namespace MailDesk.Presentation.Launch;

/// <summary>
/// 啟動路由：第一次啟動的參數與轉送給既有執行個體的參數都經過同一個解析器，變成 <see cref="LaunchRequest"/>，在這裡依序處理。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>外殼載入完成（<see cref="ShellLoaded"/>）之前收到的要求排隊，載入完成後依收到的順序處理，不遺失。</item>
/// <item>沒有動作的要求把主視窗帶到前面；有動作的要求開啟對應的視窗，主視窗維持原狀。</item>
/// <item>尚無帳號時，新信排隊（最多 <see cref="MaxPendingNewMessages"/> 封，超過的捨棄並記錄），主視窗開啟帳號新增精靈並以通知列說明；
/// 第一個帳號新增完成後依序開啟。佇列只在記憶體中，應用程式結束時捨棄。</item>
/// <item>轉送的參數不合法時只記錄錯誤的種類，並把主視窗帶到前面，不顯示錯誤視窗。</item>
/// </list>
/// 只能在介面執行緒上使用。撰寫與檔案檢視的服務在處理要求時才向 <see cref="IServiceProvider"/> 取得：
/// 以範例資料啟動時沒有撰寫的服務，檔案檢視則可能尚未提供。
/// </remarks>
public sealed class LaunchRouter
{
    /// <summary>尚無帳號時，同一個執行期間最多等待的新信數。</summary>
    public const int MaxPendingNewMessages = 10;

    /// <summary>「新增帳號之後會開啟 N 封新信」的通知識別碼。</summary>
    public const string PendingNewMessagesNotificationId = "launch.pendingNewMessages";

    private readonly ILaunchShell _shell;
    private readonly IServiceProvider _services;
    private readonly NotificationBarService _notifications;
    private readonly ToastService _toasts;
    private readonly ILaunchDiagnostics _diagnostics;
    private readonly StringTable _text = LaunchStrings.Table;
    private readonly Queue<LaunchRequest> _beforeLoad = [];
    private readonly Queue<LaunchRequest> _ready = [];
    private readonly List<NewMessageRequest> _waitingForAccount = [];
    private bool _loaded;
    private bool _hasAccounts;
    private bool _processing;

    /// <param name="shell">主視窗的操作。</param>
    /// <param name="services">處理要求時取得 <see cref="IComposeLauncher"/> 與 <see cref="IMessageFileViewer"/>；沒有註冊時以通知說明。</param>
    /// <param name="notifications">尚無帳號時的說明。</param>
    /// <param name="toasts">無法開啟檔案時的說明。</param>
    /// <param name="diagnostics">記錄不合法的轉送參數、被捨棄的新信與非預期的失敗。</param>
    public LaunchRouter(ILaunchShell shell, IServiceProvider services, NotificationBarService notifications, ToastService toasts, ILaunchDiagnostics diagnostics)
    {
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(notifications);
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(diagnostics);
        _shell = shell;
        _services = services;
        _notifications = notifications;
        _toasts = toasts;
        _diagnostics = diagnostics;
    }

    /// <summary>外殼是否已載入完成。</summary>
    public bool IsShellLoaded => _loaded;

    /// <summary>等待第一個帳號的新信數。</summary>
    public int PendingNewMessages => _waitingForAccount.Count;

    /// <summary>目前的處理；佇列中的要求都處理完時完成。只用來觀察，失敗已記錄，不會以例外結束。</summary>
    public Task Processing { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// 第一次啟動的選項：有動作時處理；沒有動作時不做任何事，主視窗由啟動流程顯示（以 <c>--background</c> 啟動時不顯示）。
    /// </summary>
    public void SubmitInitial(StartupOptions options)
    {
        LaunchRequest request = LaunchRequest.From(options);
        if (request is not ShowMainWindowRequest)
        {
            Submit(request);
        }
    }

    /// <summary>
    /// 另一次啟動轉送來的參數：以同一個解析器再解析一次。不合法時只記錄錯誤的種類並把主視窗帶到前面。
    /// </summary>
    public void SubmitForwarded(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        StartupOptionsParseResult parsed = StartupOptionsParser.Parse(arguments);
        if (!parsed.IsValid)
        {
            _diagnostics.ForwardedArgumentsRejected(parsed.ErrorKinds);
            Submit(LaunchRequest.ShowMainWindow);
            return;
        }

        Submit(LaunchRequest.From(parsed.Options));
    }

    /// <summary>處理一個要求；外殼尚未載入完成時排隊。</summary>
    public void Submit(LaunchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_loaded)
        {
            _beforeLoad.Enqueue(request);
            return;
        }

        _ready.Enqueue(request);
        Process();
    }

    /// <summary>外殼第一次載入帳號與資料夾之後呼叫一次（成功或失敗）：依序處理之前排隊的要求。</summary>
    /// <param name="hasAccounts">是否已有任何帳號。</param>
    public void ShellLoaded(bool hasAccounts)
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        _hasAccounts = hasAccounts;
        while (_beforeLoad.TryDequeue(out LaunchRequest? request))
        {
            _ready.Enqueue(request);
        }

        Process();
    }

    /// <summary>帳號的有無改變時呼叫：第一個帳號新增完成後，依序開啟等待中的新信。</summary>
    public void AccountsChanged(bool hasAccounts)
    {
        _hasAccounts = hasAccounts;
        if (!_loaded || !hasAccounts || _waitingForAccount.Count == 0)
        {
            return;
        }

        foreach (NewMessageRequest request in _waitingForAccount)
        {
            _ready.Enqueue(request);
        }

        _waitingForAccount.Clear();
        _notifications.Remove(PendingNewMessagesNotificationId);
        Process();
    }

    private void Process()
    {
        if (!_processing)
        {
            Processing = ProcessAsync();
        }
    }

    private async Task ProcessAsync()
    {
        _processing = true;
        try
        {
            while (_ready.TryDequeue(out LaunchRequest? request))
            {
                try
                {
                    await HandleAsync(request).ConfigureAwait(true);
                }
#pragma warning disable CA1031 // 一個要求的失敗不得讓之後的要求或應用程式中斷；記錄後繼續
                catch (Exception exception)
#pragma warning restore CA1031
                {
                    _diagnostics.RequestFailed(exception);
                }
            }
        }
        finally
        {
            _processing = false;
        }
    }

    private Task HandleAsync(LaunchRequest request) => request switch
    {
        NewMessageRequest message when !_hasAccounts => WaitForAccount(message),
        NewMessageRequest message => OpenNewMessageAsync(message),
        OpenMessageFileRequest file => OpenFileAsync(file),
        _ => BringToFront(),
    };

    private Task BringToFront()
    {
        _shell.BringMainWindowToFront();
        return Task.CompletedTask;
    }

    private async Task OpenNewMessageAsync(NewMessageRequest request)
    {
        if (_services.GetService(typeof(IComposeLauncher)) is not IComposeLauncher compose)
        {
            return;
        }

        // 沒有指定帳號：新信使用預設的寄件身分。mailto: 的內容由程式寫入草稿，要在編輯器載入後保存一次，
        // 使用者沒有修改就寄出時，寄出的才是編輯器序列化的內文
        if (request.Mailto is { } mailto)
        {
            await compose.NewMessageAsync(null, mailto, new ComposeOpenOptions { SaveWhenLoaded = true }).ConfigureAwait(true);
        }
        else
        {
            await compose.NewMessageAsync(null).ConfigureAwait(true);
        }
    }

    private async Task OpenFileAsync(OpenMessageFileRequest request)
    {
        if (_services.GetService(typeof(IMessageFileViewer)) is not IMessageFileViewer viewer)
        {
            _toasts.Show(new Toast(_text["MessageFileUnavailable"]));
            return;
        }

        await viewer.OpenAsync(request.Path).ConfigureAwait(true);
    }

    private Task WaitForAccount(NewMessageRequest request)
    {
        if (_waitingForAccount.Count >= MaxPendingNewMessages)
        {
            _diagnostics.PendingNewMessageDropped(MaxPendingNewMessages);
        }
        else
        {
            _waitingForAccount.Add(request);
            _notifications.Publish(new Notification(
                PendingNewMessagesNotificationId,
                NotificationSeverity.Info,
                _text["PendingNewMessagesTitle"],
                _text.Format("PendingNewMessagesMessage", _waitingForAccount.Count))
            {
                Actions =
                [
                    new FeedbackAction(
                        _text["AddAccount"],
                        () =>
                        {
                            _shell.OpenAccountWizard();
                            return Task.CompletedTask;
                        },
                        _diagnostics.RequestFailed),
                ],
                ShowAgainAfterDismissed = true,
            });
        }

        // 精靈在主視窗中：要讓使用者看到它，主視窗必須在前面
        _shell.BringMainWindowToFront();
        _shell.OpenAccountWizard();
        return Task.CompletedTask;
    }
}
