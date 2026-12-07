using MailDesk.Core.Accounts;
using MailDesk.Desktop.Shell;
using MailDesk.Presentation.Accounts;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Launch;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Startup;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Startup;

/// <summary>
/// 把啟動路由接到主視窗：主視窗的操作、日誌、外殼第一次載入完成的時間點，以及帳號的有無。
/// </summary>
internal sealed class LaunchRouting : ILaunchShell, ILaunchDiagnostics
{
    private readonly MainWindow _window;
    private readonly ShellContext _context;
    private readonly IServiceProvider _services;
    private readonly ILogger _logger;

    /// <summary>由容器建立：系統匣也以它（<see cref="ILaunchShell"/>）顯示主視窗。</summary>
    public LaunchRouting(MainWindow window, ShellContext context, IServiceProvider services, ILogger<LaunchRouting> logger)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(logger);
        _window = window;
        _context = context;
        _services = services;
        _logger = logger;
    }

    /// <summary>
    /// 送出第一次啟動的要求。外殼已經接上主視窗（<see cref="ShellContext.Start"/> 已呼叫）之後、訊息迴圈開始之前在介面執行緒上呼叫一次。
    /// </summary>
    public LaunchRouter Attach(StartupOptions options)
    {
        var router = new LaunchRouter(this, _services, _context.Notifications, _context.Toasts, this);
        FolderTreeViewModel folders = _context.Folders;

        // 新信需要寄件身分：只有本機封存時仍然等第一個有伺服器的帳號
        folders.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FolderTreeViewModel.HasMailAccounts))
            {
                router.AccountsChanged(folders.HasMailAccounts);
            }
        };

        _ = MarkLoadedAsync(router, _context);
        router.SubmitInitial(options);
        return router;
    }

    public void BringMainWindowToFront() => WindowActivation.BringToFront(_window);

    public void OpenAccountWizard()
    {
        // 精靈每次開啟都重新開始；已經開著時保留使用者輸入到一半的內容
        if (_services.GetService<IAccountUseCases>() is not null && _services.GetRequiredService<AccountWizardViewModel>().IsOpen)
        {
            return;
        }

        _context.Execute(CommandIds.AddAccount);
    }

    public void ForwardedArgumentsRejected(IReadOnlyList<StartupArgumentError> errors) =>
        StartupLog.ForwardedArgumentsRejected(_logger, string.Join(", ", errors));

    public void PendingNewMessageDropped(int limit) => StartupLog.PendingNewMessageDropped(_logger, limit);

    public void RequestFailed(Exception exception) => StartupLog.LaunchRequestFailed(_logger, exception);

    /// <summary>
    /// 外殼第一次載入帳號與資料夾之後（成功或失敗；失敗已由外殼說明）通知路由，之前排隊的要求開始處理。
    /// </summary>
    private static async Task MarkLoadedAsync(LaunchRouter router, ShellContext context)
    {
        await Task.WhenAny(context.InitialLoad).ConfigureAwait(true);
        router.ShellLoaded(context.Folders.HasMailAccounts);
    }
}
