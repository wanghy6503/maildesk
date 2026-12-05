using System.Diagnostics;
using System.Runtime.Versioning;
using MailDesk.Core.Accounts;
using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Accounts;
using MailDesk.Infrastructure.Downloads;
using MailDesk.Infrastructure.Folders;
using MailDesk.Infrastructure.OAuth;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Secrets;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Maintenance;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Tests.Sync;

/// <summary>
/// 桌面程式的完整組合：郵件儲存、以 DPAPI 保存的機密、OAuth、同步、內容的下載、帳號的用例與資料夾管理依桌面程式的順序註冊之後，
/// 可以一起解析，主機可以啟動與停止。主機服務依維護、同步、預抓、機密清理的順序啟動，停止時反過來，所以預抓先於同步停止。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class MailServicesCompositionTests : IDisposable
{
    /// <summary>桌面程式關閉主視窗之後整個結束流程的預算遠小於這個值；停止主機不能佔掉大部分。</summary>
    private static readonly TimeSpan StopBudget = TimeSpan.FromSeconds(3);

    private readonly StorageScratch _scratch = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public async Task The_desktop_registrations_resolve_together_and_the_host_starts_and_stops_without_accounts()
    {
        using (IHost host = BuildDesktopHost())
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
            Assert.IsType<FolderManagement>(services.GetRequiredService<IFolderManagement>());

            await host.StartAsync(Token);
            Assert.Empty(services.GetRequiredService<IMailSyncService>().Statuses);
            await host.StopAsync(Token);
        }

        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public async Task The_host_stops_promptly_when_an_account_has_no_connection_settings()
    {
        using (IHost host = BuildDesktopHost())
        {
            IServiceProvider services = host.Services;
            services.GetRequiredService<MigrationRunner>().Migrate();
            MailStore store = services.GetRequiredService<MailStore>();
            AccountId account = await services.GetRequiredService<IStorageWriter>().ExecuteAsync(
                WritePriority.Interactive,
                ChangeOrigin.LocalAction,
                transaction => store.AddAccount(transaction, new NewAccount("me@example.test", "Me", AccountProvider.Imap)),
                Token);

            await host.StartAsync(Token);
            IMailSyncService sync = services.GetRequiredService<IMailSyncService>();
            await WaitUntilAsync(() => sync.StatusOf(account)?.State == AccountSyncState.NeedsSetup);

            var stopwatch = Stopwatch.StartNew();
            await host.StopAsync(Token);
            stopwatch.Stop();
            Assert.True(stopwatch.Elapsed < StopBudget, $"Stopping the host took {stopwatch.Elapsed.TotalSeconds:0.0}s.");
        }

        SqliteConnection.ClearAllPools();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(deadline.Elapsed < TimeSpan.FromSeconds(10), "The condition did not become true within 10 seconds.");
            await Task.Delay(20, Token);
        }
    }

    private IHost BuildDesktopHost()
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
        builder.Services.AddFolderManagement();
        return builder.Build();
    }
}
