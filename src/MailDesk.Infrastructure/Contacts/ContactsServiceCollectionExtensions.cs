using MailDesk.Core.Accounts;
using MailDesk.Core.Contacts;
using MailDesk.Core.Restore;
using MailDesk.Infrastructure.Contacts.CardDav;
using MailDesk.Infrastructure.Contacts.Sync;
using MailDesk.Infrastructure.Dav;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Sync;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Contacts;

/// <summary>聯絡人與通訊錄同步的相依注入註冊。</summary>
public static class ContactsServiceCollectionExtensions
{
    /// <summary>
    /// 註冊聯絡人：<see cref="IContactBook"/>（「這台電腦」與往來擷取，沿用只有一本通訊錄時的介面）、<see cref="IAddressBookContacts"/>（所有通訊錄）、
    /// <see cref="IContactGroupDirectory"/>（收件者欄位的群組）與 <see cref="IRecipientContactSource"/>，都是同一個單一實例。
    /// 收件者的自動完成（<c>AddRecipientSuggestions</c>）在容器中有 <see cref="IRecipientContactSource"/> 時合併所有通訊錄的聯絡人並排除隱藏的位址，
    /// 兩者的註冊順序不拘。需要容器中已有郵件儲存的註冊（讀取與寫入者）；已註冊過時不覆寫。
    /// 以範例資料執行時不要呼叫（沒有郵件資料庫）。
    /// </summary>
    public static IServiceCollection AddContacts(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(provider => new StorageContactBook(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IContactBook>(provider => provider.GetRequiredService<StorageContactBook>());
        services.TryAddSingleton<IAddressBookContacts>(provider => provider.GetRequiredService<StorageContactBook>());
        services.TryAddSingleton<IContactGroupDirectory>(provider => provider.GetRequiredService<StorageContactBook>());
        services.TryAddSingleton<IRecipientContactSource>(provider => provider.GetRequiredService<StorageContactBook>());
        return services;
    }

    /// <summary>
    /// 註冊通訊錄同步：<see cref="AddContacts"/>、CardDAV（<see cref="CardDavServiceCollectionExtensions.AddCardDav"/>）與它的供應者，
    /// 以及 <see cref="ContactSyncCoordinator"/>（<see cref="IContactSync"/> 與主機服務，應用程式啟動時開始同步）。
    /// 其他供應者以 <see cref="IAddressBookProvider"/> 加入容器即可（列舉中的順序就是選擇的順序）。
    /// 需要容器中已有郵件儲存、帳號設定（<see cref="IAccountSettingsStore"/>）、機密（<see cref="ISecretStore"/>）與日誌；
    /// 網路可用性沒有註冊時使用系統的；有 <see cref="IRestoreHold"/> 時遵守還原後的暫停。已註冊過時不覆寫。
    /// </summary>
    public static IServiceCollection AddContactSync(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddContacts();
        services.AddCardDav();
        services.TryAddSingleton<INetworkAvailability>(_ => new SystemNetworkAvailability());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAddressBookProvider, CardDavAddressBookProvider>(provider => new CardDavAddressBookProvider(
            provider.GetRequiredService<DavConnector>(),
            provider.GetRequiredService<ISecretStore>())));
        services.TryAddSingleton(provider => new ContactSyncCoordinator(new ContactSyncDependencies
        {
            Reader = provider.GetRequiredService<IStorageReader>(),
            Writer = provider.GetRequiredService<IStorageWriter>(),
            Changes = provider.GetRequiredService<IChangeSetFeed>(),
            Settings = provider.GetRequiredService<IAccountSettingsStore>(),
            Providers = [.. provider.GetServices<IAddressBookProvider>()],
            Contacts = provider.GetRequiredService<StorageContactBook>(),
            Network = provider.GetRequiredService<INetworkAvailability>(),
            Time = provider.GetRequiredService<TimeProvider>(),
            Loggers = provider.GetRequiredService<ILoggerFactory>(),
            RestoreHold = provider.GetService<IRestoreHold>(),
        }));
        services.TryAddSingleton<IContactSync>(provider => provider.GetRequiredService<ContactSyncCoordinator>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, ContactSyncCoordinator>(provider => provider.GetRequiredService<ContactSyncCoordinator>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAccountCredentialsListener, ContactSyncCoordinator>(provider => provider.GetRequiredService<ContactSyncCoordinator>()));
        return services;
    }
}
