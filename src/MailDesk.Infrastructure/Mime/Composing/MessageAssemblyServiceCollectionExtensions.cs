using MailDesk.Infrastructure.Storage.Content;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MailDesk.Infrastructure.Mime.Composing;

/// <summary>把 MIME 組裝註冊進相依注入容器。</summary>
public static class MessageAssemblyServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IMessageAssembler"/>（<see cref="MessageAssembler"/>，分界使用密碼學等級的亂數）。
    /// 容器中必須另有內容檔案區（<see cref="ContentStore"/>）。
    /// </summary>
    public static IServiceCollection AddMessageAssembly(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IMessageAssembler>(provider => new MessageAssembler(provider.GetRequiredService<ContentStore>()));
        return services;
    }
}
