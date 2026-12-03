using MailDesk.Core.Accounts;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Accounts;
using MailDesk.Infrastructure.OAuth;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.OAuth;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MailDesk.Infrastructure.Tests.Accounts;

/// <summary>以註冊方法與主機組合帳號的用例：與桌面程式相同的註冊順序能解析出用例、登入檢查與機密清理，清理登錄為主機服務。</summary>
public sealed class AccountCompositionTests : IDisposable
{
    private readonly StorageScratch _scratch = new();

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public void The_registered_use_cases_resolve_with_storage_oauth_and_sync()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
        builder.Services.AddSingleton(ProfileLayout.Resolve(_scratch.Root));
        builder.Services.AddSingleton<ISecretStore>(new InMemorySecretStore());
        builder.Services.AddMailboxStorage();
        builder.Services.AddOAuth();
        builder.Services.AddMailSync();
        builder.Services.AddAccountUseCases();
        using IHost host = builder.Build();
        IServiceProvider services = host.Services;
        services.GetRequiredService<MigrationRunner>().Migrate();

        Assert.IsType<AccountUseCases>(services.GetRequiredService<IAccountUseCases>());
        Assert.IsType<MailSignInCheck>(services.GetRequiredService<ISignInCheck>());
        Assert.Same(services.GetRequiredService<IAccountSettingsStore>(), services.GetRequiredService<MailSyncDependencies>().Settings);
        Assert.Same(services.GetRequiredService<MailSyncSupervisor>(), services.GetRequiredService<IMailSyncService>());
        Assert.Collection(
            services.GetServices<ISecretReferenceSource>(),
            source => Assert.IsType<AccountSettingsSecretSource>(source),
            source => Assert.IsType<OAuthClientSecretSource>(source));
        Assert.NotNull(services.GetRequiredService<SecretCleanup>());
        Assert.Single(services.GetServices<IHostedService>().OfType<SecretCleanupService>());
        SqliteConnection.ClearAllPools();
    }
}
