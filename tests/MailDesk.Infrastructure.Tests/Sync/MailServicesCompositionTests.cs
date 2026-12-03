using System.Runtime.Versioning;
using MailDesk.Core.Accounts;
using MailDesk.Core.Content;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Accounts;
using MailDesk.Infrastructure.Downloads;
using MailDesk.Infrastructure.OAuth;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Secrets;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Maintenance;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Tests.Sync;

/// <summary>
/// 桌面程式的完整組合：郵件儲存、以 DPAPI 保存的機密、OAuth、同步、內容的下載與帳號的用例依桌面程式的順序註冊之後，
/// 可以一起解析，主機可以啟動與停止。主機服務依維護、同步、預抓、機密清理的順序啟動，停止時反過來，所以預抓先於同步停止。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class MailServicesCompositionTests : IDisposable
{
    private readonly StorageScratch _scratch = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public async Task The_desktop_registrations_resolve_together_and_the_host_starts_and_stops_without_accounts()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(ProfileLayout.Resolve(_scratch.Root));
        builder.Services.AddMailboxStorage();
        builder.Services.AddSingleton<ISecretStore>(provider => new DpapiSecretStore(
            provider.GetRequiredService<ProfileLayout>(),
            provider.GetRequiredService<ILogger<DpapiSecretStore>>()));
        builder.Services.AddOAuth();
        builder.Services.AddMailSync();
        builder.Services.AddContentDownloads();
        builder.Services.AddAccountUseCases();

        using (IHost host = builder.Build())
        {
            IServiceProvider services = host.Services;
            services.GetRequiredService<MigrationRunner>().Migrate();

            Assert.Collection(
                services.GetServices<IHostedService>(),
                service => Assert.IsType<StorageMaintenance>(service),
                service => Assert.IsType<MailSyncSupervisor>(service),
                service => Assert.IsType<ContentPrefetcher>(service),
                service => Assert.IsType<SecretCleanupService>(service));
            Assert.Same(services.GetRequiredService<MailSyncSupervisor>(), services.GetRequiredService<IMailSyncService>());
            Assert.Same(services.GetRequiredService<IAccountSettingsStore>(), services.GetRequiredService<MailSyncDependencies>().Settings);
            Assert.IsType<MessageContentDownloader>(services.GetRequiredService<IMessageContentService>());
            Assert.IsType<AccountUseCases>(services.GetRequiredService<IAccountUseCases>());

            await host.StartAsync(Token);
            Assert.Empty(services.GetRequiredService<IMailSyncService>().Statuses);
            await host.StopAsync(Token);
        }

        SqliteConnection.ClearAllPools();
    }
}
