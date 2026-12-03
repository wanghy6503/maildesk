using MailDesk.Infrastructure.Profiles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Storage;

/// <summary>把儲存核心註冊進相依注入容器。</summary>
public static class StorageServiceCollectionExtensions
{
    /// <summary>
    /// 註冊郵件資料庫的連線工廠、移轉、單一寫入者與讀取端。資料庫位置取自容器中的 <see cref="ProfileLayout"/>；
    /// 交易參與者是容器中所有的 <see cref="ITransactionParticipant"/>，依註冊的順序呼叫。
    /// </summary>
    /// <remarks>
    /// 啟動流程必須先取得 <see cref="MigrationRunner"/> 執行 <see cref="MigrationRunner.Migrate"/>，
    /// 成功之後才取用寫入者與讀取端；寫入者在第一次取用時開啟寫入連線並啟動執行緒。
    /// </remarks>
    public static IServiceCollection AddStorageCore(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(provider => new StorageConnectionFactory(provider.GetRequiredService<ProfileLayout>().DatabaseFile));
        services.TryAddSingleton(provider => new MigrationRunner(
            provider.GetRequiredService<StorageConnectionFactory>(),
            provider.GetRequiredService<ProfileLayout>().BackupsDirectory,
            StorageSchema.Migrations,
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<MigrationRunner>>()));
        services.TryAddSingleton(provider => new StorageWriter(
            provider.GetRequiredService<StorageConnectionFactory>(),
            provider.GetServices<ITransactionParticipant>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<StorageWriter>>()));
        services.TryAddSingleton<IStorageWriter>(provider => provider.GetRequiredService<StorageWriter>());
        services.TryAddSingleton<IChangeSetFeed>(provider => provider.GetRequiredService<StorageWriter>());
        services.TryAddSingleton(provider => new StorageReader(provider.GetRequiredService<StorageConnectionFactory>()));
        services.TryAddSingleton<IStorageReader>(provider => provider.GetRequiredService<StorageReader>());
        return services;
    }
}
