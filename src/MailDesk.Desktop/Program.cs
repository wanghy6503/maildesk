using System.Globalization;
using System.IO;
using System.Reflection;
using MailDesk.Core.Settings;
using MailDesk.DesignSystem.Theming;
using MailDesk.Desktop.Shell;
using MailDesk.Desktop.Startup;
using MailDesk.Infrastructure.Logging;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Settings;
using MailDesk.Infrastructure.SingleInstance;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Settings;
using MailDesk.Presentation.Startup;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;

namespace MailDesk.Desktop;

internal static class Program
{
    private static readonly TimeSpan HandOverTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ListenerShutdownTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// 啟動順序是刻意安排的：先確認參數合法、再確認這個設定檔沒有其他執行個體，
    /// 之後才建立目錄、開啟日誌與載入介面。任何一步不成立都在碰到使用者資料之前結束。
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        // 參數有錯時還不知道要讀哪個設定檔，無從得知語言偏好，這時的訊息依系統的介面語言
        CultureInfo systemUiCulture = CultureInfo.CurrentUICulture;
        UseInterfaceCulture(InterfaceCulture.Resolve(InterfaceLanguage.System, systemUiCulture));
        bool unattended = StartupOptionsParser.IsUnattended(args);

        StartupOptionsParseResult parsed = StartupOptionsParser.Parse(args);
        if (!parsed.IsValid)
        {
            return RejectStartup(parsed.Errors, unattended);
        }

        StartupOptions options = parsed.Options;
        if (options.PseudoLocalization)
        {
            UseInterfaceCulture(PseudoLocalization.Culture);
        }

        ProfileLayout profile;
        try
        {
            profile = ProfileLayout.Resolve(options.ProfileDirectory);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return RejectStartup([StartupText.ProfileDirectoryInvalid(options.ProfileDirectory ?? string.Empty)], unattended);
        }

        using SingleInstanceGuard instance = SingleInstanceGuard.Acquire(profile.Root);
        if (!instance.IsPrimary)
        {
            // 這個行程是使用者剛啟動的，擁有切換前景視窗的權利；把權利讓出去，既有的執行個體才能把視窗帶到前面
            NativeMethods.AllowSetForegroundWindow(NativeMethods.AnyProcess);
            bool delivered = instance.NotifyPrimaryAsync(args, HandOverTimeout).GetAwaiter().GetResult();
            return delivered ? ExitCodes.Success : ExitCodes.RunningInstanceDidNotRespond;
        }

        profile.EnsureCreated();
        using Serilog.Core.Logger fileLogger = FileLogging.Create(profile);
        try
        {
            return Run(options, profile, instance, fileLogger, systemUiCulture);
        }
        catch (Exception exception)
        {
            // 訊息迴圈開始之前的失敗（例如設定檔被其他程式鎖住）沒有任何處理常式接得到。
            // 這時不以預設值繼續：之後的寫入會蓋掉使用者原本讀不到的設定。記錄後告知使用者並結束
            fileLogger.Fatal(exception, "Startup failed before the main window could be shown");
            if (!options.Unattended)
            {
                StartupDialogs.ShowUnhandledError(profile.LogsDirectory);
            }

            return ExitCodes.UnhandledError;
        }
    }

    private static int Run(StartupOptions options, ProfileLayout profile, SingleInstanceGuard instance, Serilog.ILogger fileLogger, CultureInfo systemUiCulture)
    {
        // 不使用預設的設定來源：安裝目錄裡的設定檔、環境變數與命令列都不應該悄悄改變應用程式的行為
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk" });
        builder.Services.AddSerilog(fileLogger);

        // 主機預設會記錄「按 Ctrl+C 結束」這類只對主控台程式有意義的訊息
        builder.Services.Configure<ConsoleLifetimeOptions>(lifetime => lifetime.SuppressStatusMessages = true);
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(profile);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<ISettingsStore>(services => JsonSettingsStore.Open(
            profile.SettingsFile,
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILogger<JsonSettingsStore>>()));
        // 主題服務依附應用程式物件，第一次取用時應用程式必須已經建立並載入資源
        builder.Services.AddSingleton(_ => new ThemeService(System.Windows.Application.Current));
        builder.Services.AddSingleton<MainWindow>();
        builder.Services.AddShell(options);

        using IHost host = builder.Build();
        Microsoft.Extensions.Logging.ILogger logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("MailDesk.Startup");

        // 介面文化必須在建立任何介面物件之前決定；執行期間不再切換，語言偏好的變更在下次啟動時生效
        ISettingsStore settings = host.Services.GetRequiredService<ISettingsStore>();
        if (!options.PseudoLocalization)
        {
            LanguagePreferences language = settings.Read(LanguagePreferences.SectionName, new LanguagePreferences());
            UseInterfaceCulture(InterfaceCulture.Resolve(language.Language, systemUiCulture));
        }

        AppearancePreferences appearance = settings.Read(AppearancePreferences.SectionName, new AppearancePreferences());

        App application = new();
        application.InitializeComponent();
        UnhandledExceptionPolicy.Attach(application, logger, profile.LogsDirectory, options.Unattended);

        host.Start();

        AppThemeMode theme = appearance.ResolveThemeMode(options.Theme);
        ThemeService themeService = host.Services.GetRequiredService<ThemeService>();
        themeService.Apply(Appearance.ToSettings(appearance, options.Theme));
        MainWindow window = host.Services.GetRequiredService<MainWindow>();
        themeService.Attach(window);
        window.Attach(host.Services.GetRequiredService<ShellContext>());

        using CancellationTokenSource stopListening = new();
        Task listening = instance.ListenAsync(
            arguments => window.Dispatcher.InvokeAsync(() =>
            {
                StartupLog.ActivatedByAnotherLaunch(logger, arguments.Count);
                WindowActivation.BringToFront(window);
            }).Task,
            stopListening.Token);

        string version = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
        StartupLog.Started(logger, version, profile.Root, theme, CultureInfo.CurrentUICulture.Name);
        int exitCode = application.Run(window);

        // 視窗關閉後訊息迴圈已經停止，等待中的喚起通知不會再被處理；限時等待，不讓結束流程卡住
        stopListening.Cancel();
        try
        {
            listening.Wait(ListenerShutdownTimeout);
        }
        catch (AggregateException)
        {
        }

        host.StopAsync().GetAwaiter().GetResult();
        StartupLog.Exiting(logger, exitCode);
        return exitCode;
    }

    /// <summary>
    /// 啟動參數或設定檔目錄不合法：寫到標準錯誤，並在有人操作時以訊息視窗列出所有錯誤，
    /// 使用者關閉後才結束。這時還沒有建立任何目錄或日誌。
    /// </summary>
    private static int RejectStartup(IReadOnlyList<string> errors, bool unattended)
    {
        foreach (string error in errors)
        {
            Console.Error.WriteLine(error);
        }

        if (!unattended)
        {
            StartupDialogs.ShowStartupRejected(errors);
        }

        return ExitCodes.InvalidArguments;
    }

    /// <summary>主執行緒與之後建立的執行緒都使用同一個介面文化。</summary>
    private static void UseInterfaceCulture(CultureInfo culture)
    {
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }
}
