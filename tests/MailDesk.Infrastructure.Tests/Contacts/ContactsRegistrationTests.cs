using MailDesk.Core.Accounts;
using MailDesk.Core.Contacts;
using MailDesk.Infrastructure.Contacts;
using MailDesk.Infrastructure.Contacts.Sync;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Tests.Contacts.Sync;
using MailDesk.Infrastructure.Tests.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MailDesk.Infrastructure.Tests.Contacts;

/// <summary>
/// 服務登錄：聯絡人的各介面是同一個實例，通訊錄同步登錄 CardDAV 的供應者、同步協調（也是主機服務），重複呼叫不會重複登錄。
/// </summary>
public sealed class ContactsRegistrationTests
{
    [Fact]
    public async Task Contact_sync_registers_one_coordinator_as_the_sync_service_and_a_hosted_service()
    {
        using var storage = new TestStorage();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IStorageReader>(storage);
        services.AddSingleton<IStorageWriter>(storage);
        services.AddSingleton<IChangeSetFeed>(storage);
        services.AddSingleton<IAccountSettingsStore>(new FixedAccountSettings());
        services.AddSingleton<ISecretStore, UnusedSecrets>();

        services.AddContactSync();
        services.AddContactSync();
        await using ServiceProvider provider = services.BuildServiceProvider();

        StorageContactBook book = provider.GetRequiredService<StorageContactBook>();
        Assert.Same(book, provider.GetRequiredService<IContactBook>());
        Assert.Same(book, provider.GetRequiredService<IAddressBookContacts>());
        Assert.Same(book, provider.GetRequiredService<IContactGroupDirectory>());
        Assert.Same(book, provider.GetRequiredService<IRecipientContactSource>());
        ContactSyncCoordinator coordinator = provider.GetRequiredService<ContactSyncCoordinator>();
        Assert.Same(coordinator, provider.GetRequiredService<IContactSync>());
        Assert.Same(coordinator, Assert.Single(provider.GetServices<IHostedService>()));
        Assert.IsType<CardDavAddressBookProvider>(Assert.Single(provider.GetServices<IAddressBookProvider>()));
    }

    private sealed class UnusedSecrets : ISecretStore
    {
        public SecretId Create(string value) => throw new NotSupportedException();

        public SecretReadResult Read(SecretId id) => throw new NotSupportedException();

        public void Replace(SecretId id, string value) => throw new NotSupportedException();

        public void Delete(SecretId id) => throw new NotSupportedException();
    }
}
