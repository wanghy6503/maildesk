using MailDesk.Infrastructure.Dav;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MailDesk.Infrastructure.Contacts.CardDav;

/// <summary>CardDAV 用戶端的相依注入註冊。</summary>
public static class CardDavServiceCollectionExtensions
{
    /// <summary>註冊 DAV 核心（<see cref="DavServiceCollectionExtensions.AddDav"/>）與 <see cref="CardDavService"/>（單一實例）。已註冊過時不覆寫。</summary>
    public static IServiceCollection AddCardDav(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddDav();
        services.TryAddSingleton(provider => new CardDavService(provider.GetRequiredService<DavConnector>()));
        return services;
    }
}
