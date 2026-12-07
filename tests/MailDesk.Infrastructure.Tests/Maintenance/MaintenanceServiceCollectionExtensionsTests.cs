using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Maintenance;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Ai.Access;
using MailDesk.Infrastructure.Ai.Triage;
using MailDesk.Infrastructure.Maintenance;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Tests.Conversion;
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

    [Fact]
    public async Task The_settings_cleanup_resolves_the_cleaners_of_smart_triage_and_mailbox_access_and_runs()
    {
        using StorageScratch scratch = new StorageScratch().WithDatabase(StorageSchema.Migrations);
        var settings = new MemorySettingsStore();
        IServiceCollection services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(ProfileLayout.Resolve(scratch.Root))
            .AddSingleton<ISettingsStore>(settings)
            .AddMailboxStorage()
            .AddSmartTriage()
            .AddMailboxAccess()
            .AddMaintenance();
        using ServiceProvider provider = services.BuildServiceProvider();
        provider.GetRequiredService<SmartTriageSettingsService>().Save(new SmartTriageAccountSettings(new AccountId(5), Enabled: true));

        AccountSettingsCleanup cleanup = provider.GetRequiredService<AccountSettingsCleanup>();
        int failed = await cleanup.CleanUpAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, failed);
        Assert.Equal(
            [typeof(SmartTriageSettingsService), typeof(MailboxAccessPolicy)],
            provider.GetServices<IAccountSettingsCleaner>().Select(cleaner => cleaner.GetType()));
        Assert.Empty(provider.GetRequiredService<SmartTriageSettingsService>().EnabledAccounts);
    }
}
