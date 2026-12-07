using MailDesk.Core.Diagnostics;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Diagnostics;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog.Core;

namespace MailDesk.Infrastructure.Tests.Diagnostics;

public sealed class DiagnosticsServiceCollectionExtensionsTests
{
    [Fact]
    public void Health_checks_export_and_verbose_logging_are_registered_once_on_top_of_the_mailbox_storage()
    {
        // 帳號與同步的服務在建立時開啟郵件資料庫，所以先準備好已移轉的設定檔（應用程式在移轉之後才啟動主機）
        using var profile = new DiagnosticsProfile();
        var level = new LoggingLevelSwitch();
        IServiceCollection services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(profile.Profile)
            .AddSingleton<ISettingsStore>(new MemorySettings())
            .AddSingleton(TimeProvider.System)
            .AddSingleton(level)
            .AddMailboxStorage()
            .AddDiagnostics()
            .AddDiagnostics();

        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IHealthCheckService));
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IDiagnosticsExportService));
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IVerboseLogging));
        Assert.Same(provider.GetRequiredService<IHealthCheckService>(), provider.GetRequiredService<IHealthCheckResults>());
        Assert.IsType<DiagnosticsExportService>(provider.GetRequiredService<IDiagnosticsExportService>());
        Assert.IsType<VerboseLoggingService>(provider.GetRequiredService<IVerboseLogging>());

        IHostedService[] hosted = [.. provider.GetServices<IHostedService>()];
        Assert.Single(hosted, service => service is HealthCheckStartupRun);
        Assert.Same(provider.GetRequiredService<IVerboseLogging>(), Assert.Single(hosted, service => service is VerboseLoggingService));
    }
}
