using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using MailDesk.Core.Calendar;
using MailDesk.Core.Contacts;
using MailDesk.Core.Scheduling;
using MailDesk.Core.Settings;
using MailDesk.Core.Sync;
using MailDesk.DesignSystem.Theming;
using MailDesk.Desktop.Attention;
using MailDesk.Desktop.Diagnostics;
using MailDesk.Desktop.Installation;
using MailDesk.Desktop.Integration;
using MailDesk.Desktop.Shell;
using MailDesk.Desktop.Startup;
using MailDesk.Desktop.Tray;
using MailDesk.Desktop.Updates;
using MailDesk.Infrastructure.Logging;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Settings;
using MailDesk.Infrastructure.SingleInstance;
using MailDesk.Infrastructure.Storage;
using MailDesk.Presentation.Calendar.Reminders;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Launch;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Maintenance;
using MailDesk.Presentation.Notifications;
using MailDesk.Presentation.Settings;
using MailDesk.Presentation.Startup;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using Serilog;

namespace MailDesk.Desktop;

internal static class Program
{
    private static readonly TimeSpan HandOverTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ListenerShutdownTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan StorageShutdownTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// 啟動順序是刻意安排的：先確認參數合法、再確認這個設定檔沒有其他執行個體，
    /// 之後才建立目錄、開啟日誌與載入介面。任何一步不成立都在碰到使用者資料之前結束。
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        // 安裝、更新與解除安裝都以掛鉤的參數啟動這個執行檔：這一步必須在所有其他事情之前，
        // 它處理完就直接結束程序，不會走到下面的啟動流程
        Installation.VelopackStartup.Run(args);

        // 掛鉤的參數不是 MailDesk 的啟動參數；上面那一步正常會結束程序，但萬一沒有，
        // 這些參數也不該讓應用程式以「無法辨識的參數」拒絕啟動
        args = VelopackArguments.Strip(args);

        // 在任何文字解碼與郵件用戶端建立之前：登錄字碼頁（郵件常用 Big5、GB18030 等舊式編碼，.NET 預設不內建），
        // 並放寬 MimeKit 的單一標頭長度上限（超過預設值的長 References 會整段靜默消失，歸入討論串因此失效）
        MimeStartup.Configure();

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

        // 移除系統註冊只改這位使用者的登錄：不取得單一執行個體、不建立設定檔目錄與日誌，也不顯示任何視窗
        if (options.Unregister)
        {
            return SystemRegistrations.Unregister(profile) ? ExitCodes.Success : ExitCodes.UnhandledError;
        }

        // MCP 的標準輸入輸出模式在單一執行個體的檢查之前分流：它只是轉送給執行中的執行個體，
        // 不取得鎖、不建立目錄與日誌、不開啟郵件資料庫，也不顯示任何視窗
        if (options.McpStdio)
        {
            return McpStdioMode.Run(profile);
        }

        // 缺少的元件與危險的安裝組合在這裡就擋下來：還沒有建立任何視窗、任何目錄，也還沒有碰到使用者的資料。
        // 解除安裝與 MCP 的模式在上面已經分流，不受這些檢查影響
        StartupCheckFailure failure = StartupChecks.Run(
            InstallationLayout.ForCurrentProcess(),
            profile.Root,
            () => StartupChecks.IsBrowserRuntimeInstalled(new WebView2RuntimeProbe()),
            StartupChecks.IsDatabaseEngineAvailable);
        if (failure != StartupCheckFailure.None)
        {
            return RejectStartupCheck(failure, profile.Root, unattended);
        }

        // 工作列、跳躍清單與通知歸屬的應用程式識別，必須在建立任何視窗之前設定
        AppIdentity identity = AppIdentity.ForCurrentProcess(profile);
        identity.ApplyToCurrentProcess();

        // 應用程式自己重新啟動：等舊的程序結束之後才取得單一執行個體，否則參數會被轉送回正在結束的舊程序
        if (options.RestartAfterProcessId is { } previous && !ApplicationRestart.WaitForPreviousProcess(previous))
        {
            return ExitCodes.RunningInstanceDidNotRespond;
        }

        using SingleInstanceGuard instance = SingleInstanceGuard.Acquire(profile.Root);
        if (!instance.IsPrimary)
        {
            // 這個行程是使用者剛啟動的，擁有切換前景視窗的權利；把權利讓出去，既有的執行個體才能把視窗帶到前面。
            // 交出去的是這個程序解析過的動作（檔案已轉為絕對路徑），既有的執行個體以同一個解析器再解析一次
            NativeMethods.AllowSetForegroundWindow(NativeMethods.AnyProcess);
            bool delivered = instance.NotifyPrimaryAsync(StartupArguments.ForHandOver(options), HandOverTimeout).GetAwaiter().GetResult();
            return delivered ? ExitCodes.Success : ExitCodes.RunningInstanceDidNotRespond;
        }

        profile.EnsureCreated();

        // 日誌的層級由開關決定：詳細記錄開啟期間改為偵錯，開關登錄在容器中給詳細記錄的服務切換
        Serilog.Core.LoggingLevelSwitch logLevel = new();
        using Serilog.Core.Logger fileLogger = FileLogging.Create(profile, logLevel);
        try
        {
            Backup.RestoreStagingStartup.Apply(profile, options, fileLogger);
            return Run(options, profile, identity, instance, fileLogger, logLevel, systemUiCulture);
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

    private static int Run(StartupOptions options, ProfileLayout profile, AppIdentity identity, SingleInstanceGuard instance, Serilog.ILogger fileLogger, Serilog.Core.LoggingLevelSwitch logLevel, CultureInfo systemUiCulture)
    {
        // 不使用預設的設定來源：安裝目錄裡的設定檔、環境變數與命令列都不應該悄悄改變應用程式的行為
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk" });
        builder.Services.AddSerilog(fileLogger);
        builder.Services.AddSingleton(logLevel);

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
        builder.Services.AddWindowsIntegration(identity);
        builder.Services.AddTrayAndStartup();
        builder.Services.AddUpdates();

        using IHost host = builder.Build();
        Microsoft.Extensions.Logging.ILogger logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("MailDesk.Startup");

        // 介面文化必須在建立任何介面物件之前決定；執行期間不再切換，語言偏好的變更在下次啟動時生效
        ISettingsStore settings = host.Services.GetRequiredService<ISettingsStore>();
        if (!options.PseudoLocalization)
        {
            LanguagePreferences language = LanguagePreferences.Read(settings);
            UseInterfaceCulture(InterfaceCulture.Resolve(language.Language, systemUiCulture));
        }

        AppearancePreferences appearance = settings.Read(AppearancePreferences.SectionName, new AppearancePreferences());

        // 主視窗出現之前把郵件資料庫移轉到最新版本；範例資料不開啟資料庫。
        // 失敗時資料庫沒有被修改，也不以空的資料庫繼續啟動，否則使用者會以為郵件不見了
        if (!options.SampleData && !TryMigrateMailDatabase(host.Services, logger, profile, options.Unattended))
        {
            return ExitCodes.UnhandledError;
        }

        App application = new();
        application.InitializeComponent();
        UnhandledExceptionPolicy.Attach(application, logger, profile.LogsDirectory, options.Unattended);

        // 關閉主視窗預設是縮到系統匣，所以訊息迴圈不能隨最後一個視窗結束：結束一律經過共同的結束流程
        application.ShutdownMode = ShutdownMode.OnExplicitShutdown;

        host.Start();

        // 已註冊為郵件程式、而且註冊開啟這個設定檔時，執行檔搬到新的位置後把註冊的命令列跟著更新；沒有註冊時不寫入任何東西
        host.Services.GetRequiredService<DefaultMailProgram>().RefreshExecutablePath();

        // 開機啟動的項目比照：只更新已存在而且屬於這個設定檔的項目
        host.Services.GetRequiredService<StartupOnLoginRegistration>().RefreshExecutablePath();

        AppThemeMode theme = appearance.ResolveThemeMode(options.Theme);
        ThemeService themeService = host.Services.GetRequiredService<ThemeService>();
        themeService.Apply(Appearance.ToSettings(appearance, options.Theme));
        MainWindow window = host.Services.GetRequiredService<MainWindow>();
        window.Title = LaunchStrings.MainWindowTitle(window.Title, identity.ProfileFolderName);
        themeService.Attach(window);

        // 主視窗隱藏在系統匣時仍然是應用程式的主視窗：結束流程與其他視窗的收尾都以它為準
        application.MainWindow = window;

        // 外殼在訊息迴圈開始之前就開始載入，這時介面執行緒還沒有同步內容。資料庫的讀取在執行緒集區上完成，
        // 沒有同步內容時載入之後的接續動作會留在集區執行緒上改動介面的集合，所以先裝上介面執行緒的同步內容
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(window.Dispatcher));
        ShellContext shell = host.Services.GetRequiredService<ShellContext>();
        window.Attach(shell);

        // 系統匣圖示、工作列徽章與跳躍清單；主視窗顯示之前接上，關閉主視窗的行為由它決定
        TrayShell tray = host.Services.GetRequiredService<TrayShell>();
        tray.Start(window);

        // 新郵件通知：訂閱從這裡開始，所以只有這之後到達的郵件會通知。
        // 結束時釋放，連同移除 MailDesk 在通知中心的所有通知（以範例資料啟動時沒有通知）
        using NewMailNotifier? notifier = host.Services.GetService<NewMailNotifier>();
        notifier?.Start();

        // 行事曆提醒：Windows 的呈現在建立時擷取介面執行緒，所以在同步內容裝上之後才取得並開始排程；
        // 結束時釋放，只移除行事曆提醒的通知（以範例資料啟動時沒有提醒，以無人值守啟動時排程不開始）
        using CalendarReminderNotifier? reminders = host.Services.GetService<CalendarReminderNotifier>();
        reminders?.Start();

        // 需要處理中心的來源（帳號、健康檢查、還原後的暫停、規則、智慧整理、全文索引、設定檔）：訂閱與第一次讀取要在介面執行緒的同步內容裝上之後；
        // 訊息迴圈結束時停止，主機停止時的最後寫入不再更新中心（例外結束時由 using 釋放）
        using AttentionShell? attention = host.Services.GetService<AttentionShell>();
        attention?.Start();

        // 帳號節點的「移除帳號」：它的短暫通知與確認是整個應用程式共用的單一實例，在建立時擷取同步內容，
        // 所以要在介面執行緒的同步內容裝上之後才建立與綁定（以範例資料啟動時沒有這個命令）
        host.Services.GetService<AccountRemovalCommands>()?.Bind(host.Services.GetRequiredService<CommandRegistry>());

        // 第一次啟動與之後轉送來的參數都經過同一個啟動路由；外殼載入完成之前收到的要求排隊
        LaunchRouter router = host.Services.GetRequiredService<LaunchRouting>().Attach(options);
        using CancellationTokenSource stopListening = new();
        Task listening = instance.ListenAsync(
            arguments => window.Dispatcher.InvokeAsync(() =>
            {
                StartupLog.ActivatedByAnotherLaunch(logger, arguments.Count);
                router.SubmitForwarded(arguments);
            }).Task,
            stopListening.Token);

        // 系統從睡眠恢復時，既有的連線多半已經失效：讓郵件、通訊錄與行事曆的同步重設退避並重新連線。範例資料沒有同步。
        // 在介面執行緒上訂閱，通知由它的訊息迴圈送達
        // 本機排程只為最早的到期時間設一個計時器，睡眠與系統時間的改變不會反映在計時器上：
        // 恢復與時間改變時重新評估，睡眠跨過的排程因此被判為已錯過，不會在醒來後默默補做
        PowerModeChangedEventHandler? resumed = null;
        EventHandler? timeChanged = null;
        IMailSyncService? sync = host.Services.GetService<IMailSyncService>();
        IContactSync? contacts = host.Services.GetService<IContactSync>();
        ICalendarSync? calendars = host.Services.GetService<ICalendarSync>();
        ILocalScheduler? scheduler = host.Services.GetService<ILocalScheduler>();
        ICalendarReminders? calendarReminders = reminders is null ? null : host.Services.GetService<ICalendarReminders>();
        if (sync is not null || contacts is not null || calendars is not null || scheduler is not null || calendarReminders is not null)
        {
            resumed = (_, e) =>
            {
                if (e.Mode == PowerModes.Resume)
                {
                    sync?.SystemResumed();
                    contacts?.SystemResumed();
                    calendars?.ConnectivityRestored();
                    scheduler?.Reevaluate();
                    calendarReminders?.Reevaluate();
                }
            };
            SystemEvents.PowerModeChanged += resumed;
        }

        if (scheduler is not null || calendarReminders is not null)
        {
            // 時區改變也引發這個事件；.NET 快取本機時區，要先清除，提醒的觸發時間才以新的時區計算
            timeChanged = (_, _) =>
            {
                TimeZoneInfo.ClearCachedData();
                scheduler?.Reevaluate();
                calendarReminders?.Reevaluate();
            };
            SystemEvents.TimeChanged += timeChanged;
        }

        string version = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
        StartupLog.Started(logger, version, profile.Root, theme, CultureInfo.CurrentUICulture.Name);

        // 以背景啟動時主視窗不顯示，但視窗的控制代碼要建立，外殼才照常載入；系統匣圖示關閉時照常顯示主視窗
        if (options.Background && tray.IsIconVisible)
        {
            new WindowInteropHelper(window).EnsureHandle();
        }
        else
        {
            window.Show();
        }

        int exitCode = application.Run();

        // 訊息迴圈一結束就停止新郵件通知並移除通知中心裡的通知：主機停止時同步的最後寫入不該再觸發通知，
        // 按下留在通知中心的通知也不該在結束途中執行動作（例外結束時由上面的 using 釋放）
        notifier?.Dispose();
        reminders?.Dispose();
        attention?.Dispose();
        if (resumed is not null)
        {
            SystemEvents.PowerModeChanged -= resumed;
        }

        if (timeChanged is not null)
        {
            SystemEvents.TimeChanged -= timeChanged;
        }

        // 視窗關閉後訊息迴圈已經停止，等待中的喚起通知不會再被處理；限時等待，不讓結束流程卡住
        stopListening.Cancel();
        try
        {
            listening.Wait(ListenerShutdownTimeout);
        }
        catch (AggregateException)
        {
        }

        // 介面執行緒裝著介面的同步內容，而訊息迴圈已經停止：在這裡等待主機服務的停止，它們的接續動作會被排回
        // 這條不再處理訊息的執行緒而永遠等不到。所以在執行緒集區上停止主機
        Task.Run(() => host.StopAsync()).GetAwaiter().GetResult();
        ReleaseStorage(host.Services, logger);
        StartupLog.Exiting(logger, exitCode);
        return exitCode;
    }

    /// <summary>
    /// 套用郵件資料庫尚未套用的移轉。資料庫的版本比這個應用程式支援的新、移轉前的備份失敗、移轉失敗，
    /// 或檔案不是資料庫時，記錄並在有人操作時告知使用者，回傳 <see langword="false"/>；這些情形下資料庫都沒有被修改。
    /// </summary>
    private static bool TryMigrateMailDatabase(IServiceProvider services, Microsoft.Extensions.Logging.ILogger logger, ProfileLayout profile, bool unattended)
    {
        try
        {
            services.GetRequiredService<MigrationRunner>().Migrate();
            return true;
        }
        catch (Exception exception) when (exception is StorageMigrationException or SqliteException)
        {
            StartupLog.MailDatabaseUnavailable(logger, exception);
            if (!unattended)
            {
                bool newer = exception is StorageMigrationException { Failure: StorageMigrationFailure.NewerVersion };
                StartupDialogs.ShowMailDatabaseUnavailable(newer, profile.LogsDirectory);
            }

            return false;
        }
    }

    /// <summary>
    /// 釋放寫入者：它先把已排入的寫入做完才關閉連線。在背景執行緒上釋放並限時等待，大量排入的寫入不會讓結束流程卡在介面執行緒上；
    /// 逾時就不再等待，沒有完成的交易在下次開啟資料庫時由資料庫自行回復，已提交的不受影響。範例資料沒有寫入者。
    /// </summary>
    private static void ReleaseStorage(IServiceProvider services, Microsoft.Extensions.Logging.ILogger logger)
    {
        if (services.GetService<StorageWriter>() is not { } writer)
        {
            return;
        }

        if (!Task.Run(writer.Dispose).Wait(StorageShutdownTimeout))
        {
            StartupLog.StorageReleaseTimedOut(logger, StorageShutdownTimeout.TotalSeconds);
        }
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

    /// <summary>
    /// 前置檢查發現缺少的元件或危險的安裝組合：寫到標準錯誤，並在有人操作時說明該怎麼處理。
    /// 這時還沒有建立任何目錄或日誌，所以自動化流程只看得到標準錯誤與結束代碼。
    /// </summary>
    private static int RejectStartupCheck(StartupCheckFailure failure, string profileRoot, bool unattended)
    {
        Console.Error.WriteLine(StartupText.StartupCheckLogLine(failure.ToString()));
        if (!unattended)
        {
            StartupDialogs.ShowStartupCheckFailed(failure, profileRoot);
        }

        return ExitCodes.UnhandledError;
    }


    /// <summary>主執行緒與之後建立的執行緒都使用同一個介面文化。</summary>
    private static void UseInterfaceCulture(CultureInfo culture)
    {
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }
}
