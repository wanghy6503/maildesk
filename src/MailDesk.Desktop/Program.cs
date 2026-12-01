using System.IO;
using System.Reflection;
using MailDesk.Desktop.Startup;
using MailDesk.Infrastructure.Logging;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.SingleInstance;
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
        StartupOptionsParseResult parsed = StartupOptionsParser.Parse(args);
        if (!parsed.IsValid)
        {
            foreach (string error in parsed.Errors)
            {
                Console.Error.WriteLine(error);
            }

            return ExitCodes.InvalidArguments;
        }

        ProfileLayout profile;
        try
        {
            profile = ProfileLayout.Resolve(parsed.Options.ProfileDirectory);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            Console.Error.WriteLine($"The profile directory is not a valid path: {exception.Message}");
            return ExitCodes.InvalidArguments;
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
        return Run(parsed.Options, profile, instance, fileLogger);
    }

    private static int Run(StartupOptions options, ProfileLayout profile, SingleInstanceGuard instance, Serilog.ILogger fileLogger)
    {
        // 不使用預設的設定來源：安裝目錄裡的設定檔、環境變數與命令列都不應該悄悄改變應用程式的行為
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk" });
        builder.Services.AddSerilog(fileLogger);

        // 主機預設會記錄「按 Ctrl+C 結束」這類只對主控台程式有意義的訊息
        builder.Services.Configure<ConsoleLifetimeOptions>(lifetime => lifetime.SuppressStatusMessages = true);
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(profile);
        builder.Services.AddSingleton<MainWindow>();

        using IHost host = builder.Build();
        Microsoft.Extensions.Logging.ILogger logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("MailDesk.Startup");

        App application = new();
        application.InitializeComponent();
        UnhandledExceptionPolicy.Attach(application, logger);

        host.Start();

        AppThemeMode theme = options.Theme ?? AppThemeMode.System;
        MainWindow window = host.Services.GetRequiredService<MainWindow>();
        Appearance.Apply(window, theme);

        using CancellationTokenSource stopListening = new();
        Task listening = instance.ListenAsync(
            arguments => window.Dispatcher.InvokeAsync(() =>
            {
                StartupLog.ActivatedByAnotherLaunch(logger, arguments.Count);
                WindowActivation.BringToFront(window);
            }).Task,
            stopListening.Token);

        string version = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
        StartupLog.Started(logger, version, profile.Root, theme);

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
}
