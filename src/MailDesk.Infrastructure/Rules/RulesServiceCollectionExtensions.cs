using MailDesk.Core.Restore;
using MailDesk.Core.Rules;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Restore;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Rules;

/// <summary>把來信規則註冊進相依注入容器。</summary>
public static class RulesServiceCollectionExtensions
{
    /// <summary>
    /// 註冊規則的儲存（<see cref="RuleStore"/>，同時是 <see cref="IMailRules"/>）、記錄新到達郵件的交易參與者
    /// （<see cref="RuleArrivalRecorder"/>），以及規則的執行（<see cref="RuleEngine"/>，同時是 <see cref="IRuleRunner"/>，
    /// 登錄為主機服務，主機啟動後評估新到達的郵件）。
    /// </summary>
    /// <remarks>
    /// 必須在 <c>AddMailboxStorage</c> 之後呼叫：交易參與者依登錄的順序呼叫，記錄新到達郵件時讀取的是郵件儲存在提交前
    /// 重算的草稿旗標與孤兒狀態；主機依登錄的順序啟動，規則的執行也因此在儲存的背景維護之後啟動。
    /// 還原後的暫停一併登錄：暫停中規則不執行。
    /// </remarks>
    /// <exception cref="InvalidOperationException">容器中還沒有郵件儲存。</exception>
    public static IServiceCollection AddRules(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!services.Any(d => d.ServiceType == typeof(MailStore)) || !services.Any(d => d.ServiceType == typeof(ITransactionParticipant)))
        {
            throw new InvalidOperationException("AddRules must be called after AddMailboxStorage, so that its transaction participant runs after the mail store.");
        }

        services.AddRestoreHold();
        services.TryAddSingleton(provider => new RuleArrivalRecorder(provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ITransactionParticipant>(provider => provider.GetRequiredService<RuleArrivalRecorder>());
        services.TryAddSingleton(provider => new RuleStore(
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IMailRules>(provider => provider.GetRequiredService<RuleStore>());
        services.TryAddSingleton(provider => new RuleEngine(
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IChangeSetFeed>(),
            provider.GetRequiredService<RuleStore>(),
            provider.GetRequiredService<MailOperations>(),
            provider.GetRequiredService<RuleArrivalRecorder>(),
            provider.GetRequiredService<ContentStore>(),
            provider.GetRequiredService<BodyTextDecoder>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<RuleEngine>>(),
            restoreHold: provider.GetRequiredService<IRestoreHold>()));
        services.TryAddSingleton<IRuleRunner>(provider => provider.GetRequiredService<RuleEngine>());
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<RuleEngine>());
        return services;
    }
}
