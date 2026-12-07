using MailDesk.Core.Backup;
using MailDesk.Infrastructure.Backup;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.Infrastructure.Tests.Backup;

public sealed class BackupServiceCollectionExtensionsTests
{
    [Fact]
    public void Backup_and_restore_are_registered_once_on_top_of_the_mailbox_storage()
    {
        string root = Path.Combine(Path.GetTempPath(), "maildesk-tests", "backup-di-" + Guid.NewGuid().ToString("N"));
        IServiceCollection services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(ProfileLayout.Resolve(root))
            .AddMailboxStorage()
            .AddBackup()
            .AddBackup();

        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IBackupService));
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IRestoreService));
        Assert.IsType<BackupService>(provider.GetRequiredService<IBackupService>());
        Assert.IsType<RestoreService>(provider.GetRequiredService<IRestoreService>());
        Assert.Same(provider.GetRequiredService<IBackupService>(), provider.GetRequiredService<IBackupService>());
        Assert.False(Directory.Exists(root));
    }
}
