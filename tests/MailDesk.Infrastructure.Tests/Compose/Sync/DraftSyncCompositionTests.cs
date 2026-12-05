using MailDesk.Core.Accounts;
using MailDesk.Core.Content;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Compose;
using MailDesk.Infrastructure.Compose.Sync;
using MailDesk.Infrastructure.Downloads;
using MailDesk.Infrastructure.Mime.Composing;
using MailDesk.Infrastructure.OAuth;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Sync.Outbound;
using MailDesk.Infrastructure.Tests.OAuth;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MailDesk.Infrastructure.Tests.Compose.Sync;

/// <summary>
/// 以註冊方法組合草稿同步：它是同步執行者唯一的寄出類工作來源，重複註冊也只有一個；
/// 草稿同步使用的下載服務經由同步的監督者執行，而監督者建立執行者時取得草稿同步，兩者仍可以各自取得而不形成循環的相依。
/// </summary>
public sealed class DraftSyncCompositionTests : IDisposable
{
    private readonly StorageScratch _scratch = new();

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public void The_registered_draft_sync_is_the_outbound_work_of_every_sync_actor_without_a_dependency_cycle()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
        builder.Services.AddSingleton(ProfileLayout.Resolve(_scratch.Root));
        builder.Services.AddSingleton<ISecretStore>(new InMemorySecretStore());
        builder.Services.AddMailboxStorage();
        builder.Services.AddOAuth();
        builder.Services.AddMailSync();
        builder.Services.AddContentDownloads();
        builder.Services.AddCompose();
        builder.Services.AddMessageAssembly();
        builder.Services.AddSending();
        builder.Services.AddDraftSync();
        builder.Services.AddDraftSync();
        using IHost host = builder.Build();
        IServiceProvider services = host.Services;
        services.GetRequiredService<MigrationRunner>().Migrate();

        DraftSyncWorkSource source = services.GetRequiredService<DraftSyncWorkSource>();
        Assert.Same(source, Assert.Single(services.GetServices<IOutboundWorkSource>()));
        Assert.Same(source, Assert.Single(services.GetRequiredService<MailSyncDependencies>().Outbound));
        Assert.Equal(OutboundWorkOrder.DraftSync, source.Order);
        Assert.IsType<MessageContentDownloader>(services.GetRequiredService<IMessageContentService>());
        Assert.Same(services.GetRequiredService<MailSyncSupervisor>(), services.GetRequiredService<IMailSyncService>());
        SqliteConnection.ClearAllPools();
    }
}
