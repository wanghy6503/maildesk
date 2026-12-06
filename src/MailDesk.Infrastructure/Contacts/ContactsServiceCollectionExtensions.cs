using MailDesk.Core.Contacts;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MailDesk.Infrastructure.Contacts;

/// <summary>本機聯絡人的相依注入註冊。</summary>
public static class ContactsServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IContactBook"/> 與 <see cref="IRecipientContactSource"/>（同一個單一實例）。收件者的自動完成
    /// （<c>AddRecipientSuggestions</c>）在容器中有 <see cref="IRecipientContactSource"/> 時合併手動聯絡人並排除隱藏的位址，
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
        services.TryAddSingleton<IRecipientContactSource>(provider => provider.GetRequiredService<StorageContactBook>());
        return services;
    }
}
