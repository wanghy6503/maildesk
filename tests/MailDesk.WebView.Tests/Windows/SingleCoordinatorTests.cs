using System.Reflection;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Mcp;
using MailDesk.Core.Content;
using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Core.Rules;
using MailDesk.Core.Scheduling;
using MailDesk.Core.Settings;
using MailDesk.Core.Sync;
using MailDesk.Desktop.Integration;
using MailDesk.Desktop.Windows;
using MailDesk.Infrastructure.Ai.Gateway;
using MailDesk.Infrastructure.Diagnostics;
using MailDesk.Infrastructure.Mcp;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Rules;
using MailDesk.Infrastructure.Scheduling;
using MailDesk.Infrastructure.Sending.Transport;
using MailDesk.Infrastructure.Sync;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Notifications;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Startup;
using MailDesk.Presentation.Tray;
using MailDesk.Presentation.Workspace;
using MailDesk.WebView.Tests.ReaderHosting;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MailDesk.WebView.Tests.Windows;

/// <summary>
/// 視窗的數量不改變協調者的數量：同步、寄送、本機排程、規則、AI 閘道、MCP 伺服器、新郵件通知、系統匣與診斷的背景檢查
/// 都是應用程式層級的單一個體，視窗（獨立閱讀、獨立撰寫、預覽與各管理視窗）只取用它們、只持有自己的檢視模型。
/// 以桌面程式真正的組合根（與啟動流程相同的註冊）檢查；不建立任何視窗、不啟動主機，也不需要瀏覽器。
/// </summary>
public sealed class SingleCoordinatorTests : IDisposable
{
    private readonly string _profileDirectory = Path.Combine(Path.GetTempPath(), "MailDesk.Tests", Guid.NewGuid().ToString("N"));

    /// <summary>應用程式層級的協調者（服務的型別）；每一個在容器中只能有一個註冊，而且是單一實例。</summary>
    private static readonly Type[] Coordinators =
    [
        typeof(MailSyncSupervisor),
        typeof(IMailSyncService),
        typeof(SendingWorker),
        typeof(ScheduleService),
        typeof(ILocalScheduler),
        typeof(RuleEngine),
        typeof(IRuleRunner),
        typeof(AiGateway),
        typeof(IAiGateway),
        typeof(McpServerControl),
        typeof(IMcpServerControl),
        typeof(NewMailNotifier),
        typeof(TrayViewModel),
        DesktopType("MailDesk.Desktop.Tray.TrayShell"),
        typeof(SecondaryWindows),
        typeof(StandaloneReaderWindows),
    ];

    /// <summary>同時也是主機背景服務的協調者：背景服務的清單中必須就是同一個個體，不能另外建立第二個。</summary>
    private static readonly Type[] HostedCoordinators =
    [
        typeof(MailSyncSupervisor),
        typeof(SendingWorker),
        typeof(ScheduleService),
        typeof(RuleEngine),
        typeof(McpServerControl),
    ];

    public void Dispose()
    {
        // 連線集區在連線關閉後仍握著資料庫檔案；閱讀區在背景的載入也可能在測試結束後才放開連線，
        // 所以每次清掉集區後再刪除，短暫重試；約 5 秒後仍被佔用就讓測試失敗（那是真正沒有釋放的連線）
        for (int attempt = 0; Directory.Exists(_profileDirectory); attempt++)
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(_profileDirectory, recursive: true);
            }
            catch (IOException) when (attempt < 20)
            {
                Thread.Sleep(250);
            }
        }
    }

    [Fact]
    public void Every_coordinator_is_registered_once_as_a_single_instance_for_the_whole_application()
    {
        ServiceCollection services = Composition();

        foreach (Type coordinator in Coordinators)
        {
            ServiceDescriptor descriptor = Assert.Single(services, candidate => candidate.ServiceType == coordinator);
            Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);
        }

        // 背景服務同樣是單一實例：沒有任何以每次取用都建立新個體的方式註冊的背景服務
        Assert.All(
            services.Where(candidate => candidate.ServiceType == typeof(IHostedService)),
            descriptor => Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime));
    }

    [Fact]
    public void Coordinators_are_never_registered_with_a_lifetime_that_would_create_one_per_window()
    {
        ServiceCollection services = Composition();

        // 視窗以應用程式的容器取得服務：只要有任何暫時或範圍的註冊，開啟視窗就可能建立第二個
        Assert.DoesNotContain(services, descriptor => descriptor.Lifetime != ServiceLifetime.Singleton
            && (Coordinators.Contains(descriptor.ServiceType) || descriptor.ServiceType == typeof(IHostedService)));
    }

    [Fact]
    public async Task Each_background_coordinator_runs_as_the_same_instance_that_the_windows_use()
    {
        ServiceCollection services = Composition();
        await using ServiceProvider provider = services.BuildServiceProvider();
        provider.GetRequiredService<MailDesk.Infrastructure.Storage.MigrationRunner>().Migrate();

        List<IHostedService> hosted = [.. provider.GetServices<IHostedService>()];
        foreach (Type coordinator in HostedCoordinators)
        {
            // 背景服務的清單中恰好一個，而且就是視窗取用的那一個；之後再取用仍是同一個
            object instance = provider.GetRequiredService(coordinator);
            Assert.Same(instance, Assert.Single(hosted, service => service.GetType() == coordinator));
            Assert.Same(instance, provider.GetRequiredService(coordinator));
        }

        // 診斷的背景健康檢查只有一個
        Assert.Single(hosted, service => service is HealthCheckStartupRun);
        Assert.Equal(hosted, provider.GetServices<IHostedService>());

        Assert.Same(provider.GetRequiredService<MailSyncSupervisor>(), provider.GetRequiredService<IMailSyncService>());
        Assert.Same(provider.GetRequiredService<ScheduleService>(), provider.GetRequiredService<ILocalScheduler>());
        Assert.Same(provider.GetRequiredService<RuleEngine>(), provider.GetRequiredService<IRuleRunner>());
        Assert.Same(provider.GetRequiredService<McpServerControl>(), provider.GetRequiredService<IMcpServerControl>());
        Assert.Same(provider.GetRequiredService<AiGateway>(), provider.GetRequiredService<IAiGateway>());
    }

    [Fact]
    public async Task Opening_several_reading_windows_leaves_exactly_one_of_every_coordinator()
    {
        ServiceCollection services = Composition();

        // 閱讀視窗的建立改為不顯示視窗的替身，但每個視窗的閱讀區與真正的視窗一樣以應用程式的容器建立
        var platform = new ViewModelOnlyReaderPlatform();
        services.AddSingleton<IStandaloneReaderPlatform>(provider => platform.Attach(provider));
        await using ServiceProvider provider = services.BuildServiceProvider();
        provider.GetRequiredService<MailDesk.Infrastructure.Storage.MigrationRunner>().Migrate();
        List<IHostedService> hostedBefore = [.. provider.GetServices<IHostedService>()];
        List<object> coordinatorsBefore = [.. RuntimeCoordinators.Select(provider.GetRequiredService)];

        StandaloneReaderWindows readers = provider.GetRequiredService<StandaloneReaderWindows>();
        readers.Open(new ThreadId(1));
        readers.Open(new ThreadId(2));
        readers.Open(new ThreadId(3));

        try
        {
            Assert.Equal(3, platform.Opened.Count);
            Assert.Equal(3, readers.OpenThreads.Count);
            Assert.Equal(hostedBefore, provider.GetServices<IHostedService>());
            Assert.Equal(coordinatorsBefore, RuntimeCoordinators.Select(provider.GetRequiredService));
        }
        finally
        {
            readers.CloseAll();
            foreach (ReadingViewModel reading in platform.Opened)
            {
                reading.Dispose();
            }
        }
    }

    /// <summary>取用時不需要真實的視窗或系統狀態（通知、登錄）的協調者。</summary>
    private static readonly Type[] RuntimeCoordinators =
    [
        typeof(IMailSyncService),
        typeof(SendingWorker),
        typeof(ILocalScheduler),
        typeof(IRuleRunner),
        typeof(IAiGateway),
        typeof(IMcpServerControl),
        typeof(SecondaryWindows),
    ];

    private static Type DesktopType(string name) =>
        typeof(SecondaryWindows).Assembly.GetType(name, throwOnError: true)!;


    /// <summary>與啟動流程相同的註冊（不是範例資料）；主視窗與依附應用程式物件的主題服務不在其中，測試不取用它們。</summary>
    private ServiceCollection Composition()
    {
        Directory.CreateDirectory(_profileDirectory);
        var options = new StartupOptions { ProfileDirectory = _profileDirectory, Unattended = true };
        ProfileLayout profile = ProfileLayout.Resolve(_profileDirectory);
        profile.EnsureCreated();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new Serilog.Core.LoggingLevelSwitch());
        services.AddSingleton(options);
        services.AddSingleton(profile);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ISettingsStore>(new InMemorySettingsStore());
        Invoke("MailDesk.Desktop.Shell.ShellServiceCollectionExtensions", "AddShell", services, options);
        Invoke("MailDesk.Desktop.Integration.IntegrationServiceCollectionExtensions", "AddWindowsIntegration", services, AppIdentity.ForCurrentProcess(profile));
        Invoke("MailDesk.Desktop.Tray.TrayServiceCollectionExtensions", "AddTrayAndStartup", services);

        // 回饋的呈現由主視窗實作；測試不建立主視窗，改用不顯示任何東西的替身
        var silent = new SilentPresenter();
        services.AddSingleton<IAnnouncer>(silent);
        services.AddSingleton<IOverlayPresenter>(silent);
        services.AddSingleton<IConfirmationPresenter>(new RecordingConfirmationPresenter());
        return services;
    }

    /// <summary>
    /// 獨立閱讀視窗的平台替身：每個視窗以應用程式的容器建立自己的閱讀區（與桌面的平台相同的服務），但不建立 WPF 視窗。
    /// </summary>
    private sealed class ViewModelOnlyReaderPlatform : IStandaloneReaderPlatform
    {
        private IServiceProvider? _services;

        public List<ReadingViewModel> Opened { get; } = [];

        public bool IsMainWindowVisible => false;

        public ViewModelOnlyReaderPlatform Attach(IServiceProvider services)
        {
            _services = services;
            return this;
        }

        public IStandaloneReaderWindow Create(ThreadId thread, MessageId? fullContent)
        {
            IServiceProvider services = _services!;
            var reading = new ReadingViewModel(
                services.GetRequiredService<WorkspaceContext>(),
                services.GetRequiredService<ThreadListViewModel>(),
                services.GetRequiredService<IThreadReader>(),
                services.GetRequiredService<IMailboxDirectory>(),
                services.GetRequiredService<IMessageBodySource>(),
                services.GetRequiredService<IMessageRenderer>(),
                services.GetRequiredService<IThreadContentWatcher>(),
                services.GetRequiredService<IRemoteContentAllowList>(),
                new ConfirmationService(new RecordingConfirmationPresenter()),
                services.GetRequiredService<IAttachmentFiles>(),
                services.GetRequiredService<TimeProvider>(),
                services.GetRequiredService<SynchronizationContext>(),
                services.GetService<IMessageContentService>(),
                thread,
                services.GetService<IDisplayConversion>(),
                services.GetService<IMessageTextSource>(),
                services.GetService<ITextClipboard>());
            Opened.Add(reading);
            return new HiddenWindow(thread);
        }
    }

    private sealed class HiddenWindow(ThreadId thread) : IStandaloneReaderWindow
    {
        public event EventHandler? Closed;

        public ThreadId Thread { get; } = thread;

        public void Show()
        {
        }

        public void BringToFront()
        {
        }

        public void ShowFullContent(MessageId message)
        {
        }

        public void Close() => Closed?.Invoke(this, EventArgs.Empty);
    }

    private sealed class SilentPresenter : IAnnouncer, IOverlayPresenter
    {
        public void Announce(string text)
        {
        }

        public void Show(OverlayViewModel overlay)
        {
        }
    }

    private static void Invoke(string type, string method, params object[] arguments)
    {
        MethodInfo add = DesktopType(type).GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException($"{type}.{method} was not found.");
        add.Invoke(null, arguments);
    }
}
