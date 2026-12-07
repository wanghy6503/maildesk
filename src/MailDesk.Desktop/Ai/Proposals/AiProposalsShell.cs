using System.Windows;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Operations;
using MailDesk.Core.Settings;
using MailDesk.Core.Snooze;
using MailDesk.DesignSystem.Theming;
using MailDesk.Desktop.Windows;
using MailDesk.Presentation.Ai.Proposals;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Operations;
using MailDesk.Presentation.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Ai.Proposals;

/// <summary>
/// <see cref="IAiProposalsLauncher"/> 的桌面實作：同時最多一個提案清單視窗，已開啟時啟用它並選取要求的提案。
/// 建立時開始「在本次對話內記住」的自動採用與外部代理提案的通知。
/// </summary>
/// <remarks>只能在介面執行緒上使用。</remarks>
internal sealed partial class AiProposalsShell : IAiProposalsLauncher, IDisposable
{
    private readonly AiProposalListServices _services;
    private readonly ThemeService _theme;
    private readonly SecondaryWindows _windows;
    private readonly ILogger<AiProposalsShell> _logger;
    private readonly AiProposalAutoApply _autoApply;
    private readonly AiProposalNotice _notice;
    private AiProposalsWindow? _window;
    private AiProposalListViewModel? _list;

    public AiProposalsShell(AiProposalListServices services, AiProposalExecutor executor, NotificationBarService notifications, ThemeService theme, SecondaryWindows windows, ILogger<AiProposalsShell> logger)
    {
        _services = services;
        _theme = theme;
        _windows = windows;
        _logger = logger;
        _autoApply = new AiProposalAutoApply(services.Store, executor, services.Ui, exception => WorkFailed(logger, exception));
        _notice = new AiProposalNotice(
            services.Store,
            notifications,
            services.Ui,
            () =>
            {
                Open();
                return Task.CompletedTask;
            },
            exception => WorkFailed(logger, exception));
    }

    /// <summary>外殼啟動之後呼叫一次：上次執行留下、仍待確認的外部代理提案以通知列說明。</summary>
    public void Start() => Watch(_notice.RefreshAsync());

    public void Open(AiProposalId? proposal = null)
    {
        if (_window is not null && _list is not null)
        {
            Startup.WindowActivation.BringToFront(_window);
            Watch(_list.ShowAsync(proposal));
            return;
        }

        _list = new AiProposalListViewModel(_services);
        _window = new AiProposalsWindow(_list);
        _theme.Attach(_window);

        // 擁有者一律是主視窗：提案屬於整個程式，不隨其他視窗關閉
        Window? owner = Application.Current?.MainWindow;
        if (owner is { IsLoaded: true })
        {
            _window.Owner = owner;
            _window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            _window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        _window.Closed += (_, _) =>
        {
            _window = null;
            _list = null;
        };
        _windows.Attach(_window, WindowKinds.AiProposals);
        _window.Show();
        Watch(_list.LoadAsync(proposal));
    }

    /// <summary>應用程式結束時停止訂閱；視窗隨應用程式一起關閉。</summary>
    public void Dispose()
    {
        _autoApply.Dispose();
        _notice.Dispose();
        _list?.Dispose();
        _list = null;
        _window = null;
    }

    private void Watch(Task work) => _ = ObserveAsync(work);

    private async Task ObserveAsync(Task work)
    {
        try
        {
            await work.ConfigureAwait(true);
        }
#pragma warning disable CA1031 // 背景工作的失敗不得讓應用程式結束；記錄後由使用者重試
        catch (Exception exception)
        {
            WorkFailed(_logger, exception);
        }
#pragma warning restore CA1031
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Work on AI proposals failed unexpectedly")]
    internal static partial void WorkFailed(ILogger logger, Exception exception);
}

/// <summary>把 AI 提案的確認介面註冊進相依注入容器。</summary>
internal static class AiProposalsInterfaceServiceCollectionExtensions
{
    /// <summary>
    /// 註冊提案的執行者（<see cref="AiProposalExecutor"/>，提案唯一能產生副作用的路徑）、「在本次對話內記住」（<see cref="AiProposalMemory"/>）
    /// 與提案清單（<see cref="IAiProposalsLauncher"/>，同一個 <see cref="AiProposalsShell"/>），都是單一實例。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 容器中必須另有：<see cref="IAiProposalStore"/>（基礎設施的 <c>AddAiProposals</c>）、<see cref="IMailboxAccessPolicy"/>（<c>AddMailboxAccess</c>）、
    /// <see cref="IMailOperations"/> 與 <see cref="IUndoHistory"/>、<see cref="ISnoozeService"/>、<see cref="IDraftService"/>、<see cref="IComposeLauncher"/>、
    /// <see cref="IIdentityDirectory"/>、郵件操作的事實（<c>AddMailOperationsInterface</c>）、短暫通知、通知列、<see cref="ISettingsStore"/>、
    /// <see cref="TimeProvider"/>、主題服務、視窗的位置記憶（<c>AddSecondaryWindows</c>）與介面執行緒的同步內容。以範例資料啟動時不要呼叫（沒有提案）。
    /// </para>
    /// <para>
    /// 外殼啟動時取用 <see cref="IAiProposalsLauncher"/> 綁定命令（<c>AiProposalCommands.Bind</c>），自動採用與通知即開始；
    /// 再呼叫 <see cref="AiProposalsShell.Start"/> 讓上次留下的外部代理提案顯示通知。
    /// </para>
    /// </remarks>
    public static IServiceCollection AddAiProposalsInterface(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<AiProposalMemory>();
        services.AddSingleton(provider =>
        {
            ILogger<AiProposalsShell> logger = provider.GetRequiredService<ILogger<AiProposalsShell>>();
            ISettingsStore settings = provider.GetRequiredService<ISettingsStore>();
            return new AiProposalExecutor(new AiProposalExecutionServices(
                provider.GetRequiredService<IAiProposalStore>(),
                provider.GetRequiredService<IMailboxAccessPolicy>(),
                provider.GetRequiredService<IMailOperations>(),
                provider.GetRequiredService<IUndoHistory>(),
                provider.GetRequiredService<ISnoozeService>(),
                provider.GetRequiredService<IDraftService>(),
                provider.GetRequiredService<IComposeLauncher>(),
                provider.GetRequiredService<IIdentityDirectory>(),
                provider.GetRequiredService<WorkspaceOperationFacts>(),
                provider.GetRequiredService<AiProposalMemory>(),
                provider.GetRequiredService<ToastService>(),
                provider.GetRequiredService<TimeProvider>(),
                () => (settings.Read(ComposePreferences.SectionName, ComposePreferences.Default) ?? ComposePreferences.Default).Format,
                exception => AiProposalsShell.WorkFailed(logger, exception)));
        });
        services.AddSingleton(provider =>
        {
            ILogger<AiProposalsShell> logger = provider.GetRequiredService<ILogger<AiProposalsShell>>();
            var card = new AiProposalCardServices(
                provider.GetRequiredService<AiProposalExecutor>(),
                provider.GetRequiredService<WorkspaceOperationFacts>(),
                provider.GetRequiredService<TimeProvider>(),
                exception => AiProposalsShell.WorkFailed(logger, exception));
            return new AiProposalsShell(
                new AiProposalListServices(
                    provider.GetRequiredService<IAiProposalStore>(),
                    card,
                    provider.GetRequiredService<IIdentityDirectory>(),
                    provider.GetRequiredService<SynchronizationContext>()),
                provider.GetRequiredService<AiProposalExecutor>(),
                provider.GetRequiredService<NotificationBarService>(),
                provider.GetRequiredService<ThemeService>(),
                provider.GetRequiredService<SecondaryWindows>(),
                logger);
        });
        services.AddSingleton<IAiProposalsLauncher>(provider => provider.GetRequiredService<AiProposalsShell>());
        return services;
    }
}
