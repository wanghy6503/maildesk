using System.Windows;
using System.Windows.Threading;
using MailDesk.Core.Ai;
using MailDesk.DesignSystem.Feedback;
using MailDesk.DesignSystem.Theming;
using MailDesk.Desktop.Windows;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Startup;
using MailDesk.Presentation.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Ai;

/// <summary>AI 管理視窗的一個分頁：ViewModel 的型別、檢視的型別與建立 ViewModel 的方式。</summary>
/// <param name="Page">分頁 ViewModel 的型別（實作 <see cref="IAiSettingsPage"/>）。</param>
/// <param name="View">檢視的型別（資料內容就是分頁的 ViewModel）。</param>
/// <param name="Create">每次開啟視窗時建立分頁。</param>
internal sealed record AiSettingsPageRegistration(Type Page, Type View, Func<IServiceProvider, AiSettingsPageContext, IAiSettingsPage> Create);

/// <summary>
/// <see cref="IAiSettingsLauncher"/> 的桌面實作：同時最多一個 AI 管理視窗，已開啟時啟用它並切到要求的分頁。
/// 分頁來自登錄的 <see cref="AiSettingsPageRegistration"/>，每次開啟視窗時建立、關閉時釋放。
/// </summary>
/// <remarks>只能在介面執行緒上使用。</remarks>
internal sealed partial class AiSettingsShell : IAiSettingsLauncher, IDisposable
{
    private readonly IServiceProvider _services;
    private readonly IReadOnlyList<AiSettingsPageRegistration> _pages;
    private readonly ILogger<AiSettingsShell> _logger;
    private AiSettingsWindow? _window;
    private AiSettingsViewModel? _settings;

    public AiSettingsShell(IServiceProvider services, IEnumerable<AiSettingsPageRegistration> pages, ILogger<AiSettingsShell> logger)
    {
        _services = services;
        _pages = [.. pages];
        _logger = logger;
    }

    public void Open(string? page = null)
    {
        if (_window is not null && _settings is not null)
        {
            Startup.WindowActivation.BringToFront(_window);
            _settings.ShowPage(page);
            return;
        }

        _settings = new AiSettingsViewModel(_pages.Select(registration => (AiSettingsPageFactory)(context => registration.Create(_services, context))));
        _window = new AiSettingsWindow(_settings, _pages.Select(registration => (registration.Page, registration.View)), Watch);
        _services.GetRequiredService<ThemeService>().Attach(_window);

        // 擁有者一律是主視窗：AI 設定屬於整個程式，不隨其他視窗（例如撰寫視窗）關閉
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
            _settings = null;
        };
        _services.GetRequiredService<SecondaryWindows>().Attach(_window, WindowKinds.AiSettings);
        _window.Show();
        Watch(_settings.LoadAsync(page));
    }

    /// <summary>應用程式結束時釋放呈現模型；視窗隨應用程式一起關閉。</summary>
    public void Dispose()
    {
        _settings?.Dispose();
        _settings = null;
        _window = null;
    }

    private void Watch(Task work) => _ = ObserveAsync(work);

    private async Task ObserveAsync(Task work)
    {
        try
        {
            await work.ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // 視窗已經關閉
        }
#pragma warning disable CA1031 // 背景工作的失敗不得讓應用程式結束；記錄後由使用者重試
        catch (Exception exception)
#pragma warning restore CA1031
        {
            AiLog.WorkFailed(_logger, exception);
        }
    }
}

/// <summary>
/// <see cref="IAiConsentPresenter"/> 的桌面實作：在作用中的視窗（觸發 AI 的主視窗、撰寫視窗或閱讀視窗；沒有作用中的視窗時是主視窗）
/// 的對話框容器顯示同意的對話框，預設按鈕是「取消」。那個視窗已經有對話框開啟時，等它關閉之後才顯示。
/// </summary>
internal sealed class AiConsentPresenter : IAiConsentPresenter
{
    public async Task ShowAsync(AiConsentDialogViewModel dialog, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        DialogHost host = FindHost() ?? throw new InvalidOperationException("No window can show the AI consent dialog.");
        while (host.IsOpen)
        {
            await WhenClosedAsync(host, cancellationToken);
        }

        // 外傳是無法收回的決定：安全的選項（取消）是預設按鈕，Enter 不會直接允許
        var content = new ConfirmationContent(dialog.Title, dialog.Message, dialog.AllowText, dialog.CancelText)
        {
            DefaultButton = DialogButton.Cancel,
        };
        Task<DialogOutcome> showing = host.ShowAsync(content);
        DialogOutcome outcome;
        using (cancellationToken.Register(() => host.Dispatcher.BeginInvoke(() =>
        {
            // 只取消自己的對話框：取消的通知可能在這個對話框關閉之後才送到
            if (ReferenceEquals(host.Dialog, content))
            {
                host.Cancel();
            }
        })))
        {
            outcome = await showing;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (outcome.Button == DialogButton.Primary)
        {
            dialog.Allow();
        }
        else
        {
            dialog.Cancel();
        }
    }

    private static DialogHost? FindHost()
    {
        if (Application.Current is not { } application)
        {
            return null;
        }

        Window? active = application.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive && window.IsLoaded);
        return HostOf(active) ?? HostOf(application.MainWindow);
    }

    // 每個視窗的根內容就是它的對話框容器
    private static DialogHost? HostOf(Window? window) => window?.Content as DialogHost;

    private static async Task WhenClosedAsync(DialogHost host, CancellationToken cancellationToken)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(object? sender, EventArgs e)
        {
            if (!host.IsOpen)
            {
                closed.TrySetResult();
            }
        }

        host.IsOpenChanged += OnChanged;
        try
        {
            await closed.Task.WaitAsync(cancellationToken);
        }
        finally
        {
            host.IsOpenChanged -= OnChanged;
        }
    }
}

/// <summary>把 AI 的設定介面、外傳同意的對話框與共用的可用性規則註冊進相依注入容器。</summary>
internal static class AiInterfaceServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IAiAvailability"/>（一律註冊；以範例資料啟動時狀態是不支援、命令以「尚未設定 AI」說明）。
    /// 不是範例資料時另外註冊 AI 管理視窗（<see cref="IAiSettingsLauncher"/> 與三個內建分頁）與外傳同意的對話框
    /// （<see cref="IAiConsentPrompt"/>，取代閘道預設的一律拒絕；必須在 <c>AddAiGateway()</c> 之後呼叫）。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有（不是範例資料時）<see cref="IAiSettingsService"/>、<see cref="IAiModelCatalog"/>、<see cref="IAiGateway"/>，
    /// 以及 <see cref="TimeProvider"/>、介面執行緒的 <see cref="SynchronizationContext"/>、主題服務、視窗的位置記憶（<c>AddSecondaryWindows</c>）與日誌。
    /// </remarks>
    public static IServiceCollection AddAiInterface(this IServiceCollection services, StartupOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        if (!options.SampleData)
        {
            services.AddSingleton(provider =>
            {
                ILogger<AiSettingsShell> logger = provider.GetRequiredService<ILogger<AiSettingsShell>>();
                return new AiSettingsServices(
                    provider.GetRequiredService<IAiSettingsService>(),
                    provider.GetRequiredService<IAiModelCatalog>(),
                    provider.GetRequiredService<IAiGateway>(),
                    provider.GetRequiredService<TimeProvider>(),
                    provider.GetRequiredService<SynchronizationContext>())
                {
                    ReportFailure = exception => AiLog.WorkFailed(logger, exception),
                };
            });
            services.AddAiSettingsPage<AiProvidersPageViewModel, AiProvidersPageView>(
                (provider, context) => new AiProvidersPageViewModel(provider.GetRequiredService<AiSettingsServices>(), context));
            services.AddAiSettingsPage<AiFeaturesPageViewModel, AiFeaturesPageView>(
                (provider, context) => new AiFeaturesPageViewModel(provider.GetRequiredService<AiSettingsServices>(), context));
            services.AddAiSettingsPage<AiDataSharingPageViewModel, AiDataSharingPageView>(
                (provider, context) => new AiDataSharingPageViewModel(provider.GetRequiredService<AiSettingsServices>(), context));
            services.AddSingleton(provider => new AiSettingsShell(
                provider,
                provider.GetServices<AiSettingsPageRegistration>(),
                provider.GetRequiredService<ILogger<AiSettingsShell>>()));
            services.AddSingleton<IAiSettingsLauncher>(provider => provider.GetRequiredService<AiSettingsShell>());

            // 閘道可能在主機啟動時、在任何執行緒上被建立：介面執行緒取自應用程式物件，不取決於第一次解析的執行緒
            services.AddSingleton<IAiConsentPresenter, AiConsentPresenter>();
            services.AddSingleton<IAiConsentPrompt>(provider => new AiConsentPrompt(
                provider.GetRequiredService<IAiConsentPresenter>(),
                new DispatcherSynchronizationContext(Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher)));
        }

        services.AddSingleton<IAiAvailability>(provider =>
        {
            ILogger<AiSettingsShell> logger = provider.GetRequiredService<ILogger<AiSettingsShell>>();
            return new AiAvailability(
                provider.GetService<IAiSettingsService>(),
                provider.GetService<IAiSettingsLauncher>(),
                provider.GetRequiredService<SynchronizationContext>(),
                provider.GetServices<AiCommandRequirement>(),
                exception => AiLog.WorkFailed(logger, exception));
        });
        return services;
    }

    /// <summary>
    /// 在 AI 管理視窗加入一個分頁：<typeparamref name="TPage"/> 是分頁的 ViewModel（Presentation），<typeparamref name="TView"/> 是它的檢視。
    /// 分頁依 <see cref="AiSettingsPageIds.OrderOf"/> 排列；每次開啟視窗時以 <paramref name="create"/> 建立，視窗關閉時釋放。
    /// </summary>
    public static IServiceCollection AddAiSettingsPage<TPage, TView>(this IServiceCollection services, Func<IServiceProvider, AiSettingsPageContext, TPage> create)
        where TPage : class, IAiSettingsPage
        where TView : FrameworkElement, new()
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(create);
        services.AddSingleton(new AiSettingsPageRegistration(typeof(TPage), typeof(TView), (provider, context) => create(provider, context)));
        return services;
    }

    /// <summary>
    /// 登錄需要「AI 已設定」才可用的命令：AI 尚未設定時它們在命令列、選單與命令面板顯示停用與「尚未設定 AI」，
    /// 以快捷鍵觸發時的短暫通知附上「設定 AI」。
    /// </summary>
    public static IServiceCollection AddAiCommandRequirement(this IServiceCollection services, params string[] commandIds)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(commandIds);
        foreach (string commandId in commandIds)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(commandId);
            services.AddSingleton(new AiCommandRequirement(commandId));
        }

        return services;
    }
}

/// <summary>AI 設定介面的日誌；不記錄金鑰、網址、名稱與任何內容。</summary>
internal static partial class AiLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Work in the AI settings failed unexpectedly")]
    public static partial void WorkFailed(ILogger logger, Exception exception);
}
