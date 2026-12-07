using MailDesk.Core.Diagnostics;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Diagnostics;
using MailDesk.Infrastructure.Logging;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Core;

namespace MailDesk.Integration.Tests.Diagnostics;

/// <summary>
/// 詳細記錄與桌面程式相同的組合：檔案日誌以層級開關建立、交給主機的日誌（Microsoft.Extensions.Logging），
/// 元件以一般的 <c>ILogger</c> 寫出的偵錯訊息只在開啟期間進入日誌檔，重新建立主機後在時限內仍然有效。
/// </summary>
public sealed partial class VerboseLoggingHostTests : IDisposable
{
    private readonly ProfileLayout _profile = ProfileLayout.Resolve(Path.Combine(Path.GetTempPath(), "maildesk-tests", "verbose-host-" + Guid.NewGuid().ToString("N")));

    public VerboseLoggingHostTests() => _profile.EnsureCreated();

    public void Dispose() => Directory.Delete(_profile.Root, recursive: true);

    [Fact]
    public async Task Debug_messages_of_components_reach_the_log_file_only_while_verbose_logging_is_on_and_survive_a_restart()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var level = new LoggingLevelSwitch();
        using (Logger fileLogger = FileLogging.Create(_profile, level))
        {
            using (IHost first = Build(fileLogger, level))
            {
                await first.StartAsync(cancellationToken);
                Microsoft.Extensions.Logging.ILogger logger = first.Services.GetRequiredService<ILoggerFactory>().CreateLogger("MailDesk.Test");
                Marker(logger, "before enabling");
                first.Services.GetRequiredService<IVerboseLogging>().Enable();
                WithAddress(logger, "verbose.private@example.com");
                await first.StopAsync(cancellationToken);
            }

            // 新的程序：層級開關從資訊開始，主機啟動時套用保存的結束時間
            level.MinimumLevel = Serilog.Events.LogEventLevel.Information;
            using (IHost second = Build(fileLogger, level))
            {
                await second.StartAsync(cancellationToken);
                Microsoft.Extensions.Logging.ILogger logger = second.Services.GetRequiredService<ILoggerFactory>().CreateLogger("MailDesk.Test");
                Marker(logger, "after the restart");
                second.Services.GetRequiredService<IVerboseLogging>().Disable();
                Marker(logger, "after disabling");
                await second.StopAsync(cancellationToken);
            }
        }

        string content = File.ReadAllText(Assert.Single(Directory.GetFiles(_profile.LogsDirectory)));
        Assert.DoesNotContain("Debug before enabling", content, StringComparison.Ordinal);
        Assert.Contains("[DBG] MailDesk.Test Debug while verbose for ***@example.com", content, StringComparison.Ordinal);
        Assert.DoesNotContain("verbose.private", content, StringComparison.Ordinal);
        Assert.Contains("Debug after the restart", content, StringComparison.Ordinal);
        Assert.DoesNotContain("Debug after disabling", content, StringComparison.Ordinal);
    }

    private IHost Build(Logger fileLogger, LoggingLevelSwitch level)
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk" });
        builder.Services.AddSerilog(fileLogger);
        builder.Services.AddSingleton(level);
        builder.Services.AddSingleton(_profile);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<ISettingsStore>(services => JsonSettingsStore.Open(
            _profile.SettingsFile,
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILogger<JsonSettingsStore>>()));
        builder.Services.AddDiagnostics();
        return builder.Build();
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Debug {Moment}")]
    private static partial void Marker(Microsoft.Extensions.Logging.ILogger logger, string moment);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Debug while verbose for {Address}")]
    private static partial void WithAddress(Microsoft.Extensions.Logging.ILogger logger, string address);
}
