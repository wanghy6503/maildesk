using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.OAuth;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Maintenance;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.OAuth;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MailDesk.Infrastructure.Tests.Sync;

/// <summary>
/// 以註冊方法與主機組合同步：主機啟動時監督者為啟用的帳號啟動同步執行者、停用的帳號回報已停用，主機停止時停止它們。
/// 帳號還沒有連線設定，所以執行者不連線就進入需要設定。
/// </summary>
public sealed class MailSyncCompositionTests : IDisposable
{
    private readonly StorageScratch _scratch = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public async Task The_registered_supervisor_starts_with_the_host_and_reports_each_account()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
        builder.Services.AddSingleton(ProfileLayout.Resolve(_scratch.Root));
        builder.Services.AddSingleton<ISecretStore>(new InMemorySecretStore());
        builder.Services.AddMailboxStorage();
        builder.Services.AddOAuth();
        builder.Services.AddMailSync();
        using IHost host = builder.Build();
        IServiceProvider services = host.Services;
        services.GetRequiredService<MigrationRunner>().Migrate();

        MailStore store = services.GetRequiredService<MailStore>();
        (AccountId enabled, AccountId disabled) = await services.GetRequiredService<IStorageWriter>().ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                AccountId first = store.AddAccount(t, new NewAccount("first@example.com", "First", AccountProvider.Imap));
                AccountId second = store.AddAccount(t, new NewAccount("second@example.com", "Second", AccountProvider.Imap));
                t.Connection.Execute("UPDATE account SET enabled = 0 WHERE id = @Id", new { Id = second.Value }, t.Transaction);
                return (first, second);
            },
            Token);

        IMailSyncService sync = services.GetRequiredService<IMailSyncService>();
        Assert.Same(services.GetRequiredService<MailSyncSupervisor>(), sync);
        Assert.Contains(services.GetServices<IHostedService>(), service => ReferenceEquals(service, sync));
        Assert.Contains(services.GetServices<IHostedService>(), service => service is StorageMaintenance);

        await host.StartAsync(Token);
        DateTime deadline = DateTime.UtcNow + StorageScratch.Timeout;
        while (sync.StatusOf(enabled)?.State != AccountSyncState.NeedsSetup)
        {
            Assert.True(DateTime.UtcNow < deadline, $"The account did not need setting up; last status {sync.StatusOf(enabled)}.");
            await Task.Delay(20, Token);
        }

        Assert.Equal(AccountSyncState.Disabled, sync.StatusOf(disabled)?.State);
        await host.StopAsync(Token);
        SqliteConnection.ClearAllPools();
    }
}
