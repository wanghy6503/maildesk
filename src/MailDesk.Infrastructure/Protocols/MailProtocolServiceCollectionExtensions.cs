using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Protocols.Smtp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Protocols;

/// <summary>把 IMAP 與 SMTP 的連線建立註冊進相依注入容器。</summary>
public static class MailProtocolServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="ImapConnector"/> 與 <see cref="SmtpConnector"/>（單一實例）。需要容器中另有 <see cref="IMailCredentialSource"/>；
    /// 沒有註冊 <see cref="MailConnectionOptions"/> 時使用預設值；容器中有 <see cref="ProtocolLog"/> 時所有連線都寫入它（命令列診斷開啟協定紀錄的方式）。
    /// </summary>
    public static IServiceCollection AddMailProtocols(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(new MailConnectionOptions());
        services.TryAddSingleton(provider => new ImapConnector(
            provider.GetRequiredService<IMailCredentialSource>(),
            provider.GetRequiredService<MailConnectionOptions>(),
            provider.GetRequiredService<ILoggerFactory>(),
            provider.GetService<ProtocolLog>()));
        services.TryAddSingleton(provider => new SmtpConnector(
            provider.GetRequiredService<IMailCredentialSource>(),
            provider.GetRequiredService<MailConnectionOptions>(),
            provider.GetRequiredService<ILoggerFactory>(),
            provider.GetService<ProtocolLog>()));
        return services;
    }
}
