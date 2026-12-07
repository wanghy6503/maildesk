using MailDesk.Core.Maintenance;
using MailDesk.Infrastructure.Maintenance;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MailDesk.Infrastructure.Tests.Maintenance;

public sealed class MaintenanceServiceCollectionExtensionsTests
{
    [Fact]
    public void The_maintenance_services_are_registered_on_top_of_the_mailbox_storage_with_the_startup_cleanup_and_two_cleaners()
    {
        using StorageScratch scratch = new StorageScratch().WithDatabase(StorageSchema.Migrations);
        IServiceCollection services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(ProfileLayout.Resolve(scratch.Root))
            .AddMailboxStorage();
        int hostedBefore = services.Count(descriptor => descriptor.ServiceType == typeof(IHostedService));
        services.AddMaintenance();

        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.IsType<StorageMaintenanceService>(provider.GetRequiredService<IStorageMaintenance>());
        Assert.IsType<SearchIndexRebuildService>(provider.GetRequiredService<ISearchIndexRebuild>());
        Assert.Same(provider.GetRequiredService<ISearchIndexRebuild>(), provider.GetRequiredService<ISearchIndexRebuild>());
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IAccountRemoval));
        Assert.Equal(2, services.Count(descriptor => descriptor.ServiceType == typeof(IAccountSettingsCleaner)));
        Assert.Equal(hostedBefore + 1, services.Count(descriptor => descriptor.ServiceType == typeof(IHostedService)));
    }
}
