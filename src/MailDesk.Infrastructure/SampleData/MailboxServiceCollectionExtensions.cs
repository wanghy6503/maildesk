using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Reading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MailDesk.Infrastructure.SampleData;

/// <summary>把讀取介面的實作註冊進相依注入容器。</summary>
public static class MailboxServiceCollectionExtensions
{
    /// <summary>
    /// 以內建的範例資料作為讀取介面，取代已註冊的實作。所有讀取介面共用同一份資料，
    /// 時間以容器中的 <see cref="TimeProvider"/> 為準，沒有註冊時使用系統時間。
    /// </summary>
    /// <remarks>
    /// 範例資料模式沒有郵件資料庫，所以內容管線需要的 <see cref="IMessagePartContent"/> 也由範例資料提供；
    /// 少了它，解析 <see cref="IMessageRenderer"/> 會失敗。
    /// </remarks>
    public static IServiceCollection AddSampleMailbox(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<SampleMailbox>();
        services.Replace(ServiceDescriptor.Singleton<IMailboxDirectory>(provider => provider.GetRequiredService<SampleMailbox>()));
        services.Replace(ServiceDescriptor.Singleton<IThreadListSource>(provider => provider.GetRequiredService<SampleMailbox>()));
        services.Replace(ServiceDescriptor.Singleton<IThreadReader>(provider => provider.GetRequiredService<SampleMailbox>()));
        services.Replace(ServiceDescriptor.Singleton<IMessageBodySource>(provider => provider.GetRequiredService<SampleMailbox>()));
        services.Replace(ServiceDescriptor.Singleton<IThreadContentWatcher>(provider => provider.GetRequiredService<SampleMailbox>()));
        services.Replace(ServiceDescriptor.Singleton<IMessagePartContent>(provider => provider.GetRequiredService<SampleMailbox>()));
        return services;
    }
}
