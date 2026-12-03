using System.Windows.Threading;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Settings;
using MailDesk.DesignSystem.Web;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.SampleData;
using MailDesk.Infrastructure.Storage;
using MailDesk.Presentation.CommandPalette;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Shell;
using MailDesk.Presentation.ShortcutHelp;
using MailDesk.Presentation.Startup;
using MailDesk.Presentation.Workspace;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.Desktop.Shell;

/// <summary>把外殼需要的服務註冊進相依注入容器。</summary>
internal static class ShellServiceCollectionExtensions
{
    public static IServiceCollection AddShell(this IServiceCollection services, StartupOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);

        // 讀取介面：指定範例資料時使用內建的範例，不開啟郵件資料庫；否則由郵件資料庫供應
        if (options.SampleData)
        {
            services.AddSampleMailbox();
        }
        else
        {
            services.AddMailboxStorage();
        }

        // ViewModel 的通知都要回到介面執行緒；註冊的是建立容器的這個執行緒的同步內容
        services.AddSingleton<SynchronizationContext>(_ => new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        services.AddSingleton(provider => new WebRegionEnvironmentOptions(provider.GetRequiredService<ProfileLayout>().WebViewDirectory));

        // 命令系統
        services.AddSingleton(_ => new CommandRegistry(WorkspaceCommands.Create()));
        services.AddSingleton<IShortcutSettingsStore, SettingsShortcutStore>();
        services.AddSingleton<ShortcutService>();
        services.AddSingleton<ICommandContext, ShellCommandContext>();
        services.AddSingleton<CommandDispatcher>();
        services.AddSingleton<ShortcutResolver>();

        // 工作區與各窗格
        services.AddSingleton(_ => new WorkspaceContext(new MailboxView(MailboxViewKind.UnifiedInbox)));
        services.AddSingleton(provider => new ShellViewModel(
            provider.GetRequiredService<WorkspaceContext>(),
            provider.GetRequiredService<ISettingsStore>(),
            LayoutTokens.PaneLimits(),
            LayoutTokens.Breakpoints()));
        services.AddSingleton(provider => new AppearanceController(provider.GetRequiredService<ISettingsStore>(), options.Theme));
        services.AddSingleton<FolderTreeViewModel>();
        services.AddSingleton(provider => new ThreadListViewModel(
            provider.GetRequiredService<WorkspaceContext>(),
            provider.GetRequiredService<IThreadListSource>(),
            provider.GetRequiredService<IMailboxDirectory>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<SynchronizationContext>()));
        services.AddSingleton<ReadingViewModel>();

        // 回饋：顯示的部分都由主視窗實作
        services.AddSingleton<IAnnouncer>(provider => provider.GetRequiredService<MainWindow>());
        services.AddSingleton<IOverlayPresenter>(provider => provider.GetRequiredService<MainWindow>());
        services.AddSingleton<IConfirmationPresenter>(provider => provider.GetRequiredService<MainWindow>());
        services.AddSingleton<ToastService>();
        services.AddSingleton<NotificationBarService>();
        services.AddSingleton<StatusBarService>();
        services.AddSingleton<AttentionService>();
        services.AddSingleton<ConfirmationService>();

        services.AddSingleton<CommandPaletteViewModel>();
        services.AddSingleton<ShortcutHelpViewModel>();
        services.AddSingleton<ShellContext>();
        return services;
    }
}
