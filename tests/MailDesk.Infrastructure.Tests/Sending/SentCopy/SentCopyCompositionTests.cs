using MailDesk.Core.Accounts;
using MailDesk.Core.Operations;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Compose;
using MailDesk.Infrastructure.Compose.Sync;
using MailDesk.Infrastructure.Downloads;
using MailDesk.Infrastructure.Mime.Composing;
using MailDesk.Infrastructure.OAuth;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Sending.SentCopy;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Sync.Outbound;
using MailDesk.Infrastructure.Tests.OAuth;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MailDesk.Infrastructure.Tests.Sending.SentCopy;

/// <summary>
/// 以註冊方法組合寄件副本：它是排在草稿同步之後的寄出類工作，重複註冊也只有一個；待寄匣的核對與重試副本可以取得，
/// 郵件操作的入口在容器中只有一個實例（送出後的處理與介面共用同一個策略與日誌）。
/// </summary>
public sealed class SentCopyCompositionTests : IDisposable
{
    private readonly StorageScratch _scratch = new();

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public void The_registered_sent_copy_runs_after_draft_sync_in_every_sync_actor()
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
        builder.Services.AddSentCopy();
        builder.Services.AddSentCopy();
        using IHost host = builder.Build();
        IServiceProvider services = host.Services;
        services.GetRequiredService<MigrationRunner>().Migrate();

        SentCopyWorkSource source = services.GetRequiredService<SentCopyWorkSource>();
        IReadOnlyList<IOutboundWorkSource> outbound = services.GetRequiredService<MailSyncDependencies>().Outbound;
        Assert.Equal([typeof(DraftSyncWorkSource), typeof(SentCopyWorkSource)], outbound.OrderBy(work => work.Order).Select(work => work.GetType()));
        Assert.Same(source, outbound.Single(work => work is SentCopyWorkSource));
        Assert.Equal(OutboundWorkOrder.SentCopy, source.Order);
        Assert.IsType<SentCopyCommands>(services.GetRequiredService<ISentCopyCommands>());
        Assert.Same(services.GetRequiredService<MailOperations>(), services.GetRequiredService<IMailOperations>());
        SqliteConnection.ClearAllPools();
    }
}
