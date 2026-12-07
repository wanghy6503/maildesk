using System.Globalization;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Reading;
using MailDesk.Core.Restore;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Ai.Inputs;
using MailDesk.Infrastructure.Ai.Reading;
using MailDesk.Infrastructure.Restore;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Triage;

/// <summary>把智慧整理與每日簡報註冊進相依注入容器。</summary>
public static class SmartTriageServiceCollectionExtensions
{
    /// <summary>
    /// 註冊智慧整理：資料表的讀寫（<see cref="SmartTriageStore"/>，同時是 <see cref="ISmartTriageResults"/>）、逐帳號的設定
    /// （<see cref="SmartTriageSettingsService"/>，同時是 <see cref="ISmartTriageSettings"/>）、記錄新到達郵件的交易參與者
    /// （<see cref="SmartTriageArrivalRecorder"/>）、背景的處理（<see cref="SmartTriageWorker"/>，主機服務），以及每日簡報（<see cref="IDailyBriefing"/>）。
    /// 輸入的建構與閱讀助手共用（<see cref="AiReadingServiceCollectionExtensions.AddAiReadingActions"/>，已註冊過時不重複）。
    /// </summary>
    /// <remarks>
    /// 必須在 <c>AddMailboxStorage</c> 之後呼叫：交易參與者依登錄的順序呼叫，判斷新郵件時讀取的是郵件儲存在提交前重算的草稿與孤兒狀態。
    /// 容器中另外要有 AI 閘道（<c>AddAiGateway</c>）、閱讀的文字服務、設定檔（<see cref="ISettingsStore"/>）與日誌。
    /// 以範例資料執行時沒有郵件資料庫與閘道，不要呼叫。重點以介面語言撰寫（介面文化是中文時為台灣繁體中文，否則為英文）。
    /// </remarks>
    /// <exception cref="InvalidOperationException">容器中還沒有郵件儲存。</exception>
    public static IServiceCollection AddSmartTriage(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!services.Any(d => d.ServiceType == typeof(MailStore)) || !services.Any(d => d.ServiceType == typeof(ITransactionParticipant)))
        {
            throw new InvalidOperationException("AddSmartTriage must be called after AddMailboxStorage, so that its transaction participant runs after the mail store.");
        }

        if (services.Any(d => d.ServiceType == typeof(SmartTriageStore)))
        {
            return services;
        }

        services.AddAiReadingActions();

        // 還原後的暫停：暫停中背景的處理不送出任何請求
        services.AddRestoreHold();
        services.AddSingleton(provider => new SmartTriageStore(
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ISmartTriageResults>(provider => provider.GetRequiredService<SmartTriageStore>());
        services.AddSingleton(provider => new SmartTriageSettingsService(provider.GetRequiredService<ISettingsStore>()));
        services.AddSingleton<ISmartTriageSettings>(provider => provider.GetRequiredService<SmartTriageSettingsService>());
        services.AddSingleton(provider => new SmartTriageArrivalRecorder(
            provider.GetRequiredService<SmartTriageSettingsService>(),
            provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ITransactionParticipant>(provider => provider.GetRequiredService<SmartTriageArrivalRecorder>());
        services.AddSingleton(provider => new SmartTriageWorker(
            provider.GetRequiredService<IAiGateway>(),
            provider.GetRequiredService<SmartTriageSettingsService>(),
            provider.GetRequiredService<SmartTriageStore>(),
            provider.GetRequiredService<SmartTriageArrivalRecorder>(),
            provider.GetRequiredService<IChangeSetFeed>(),
            provider.GetRequiredService<IMessageBodySource>(),
            provider.GetRequiredService<AiReadingInputBuilder>(),
            InterfaceLanguage,
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<SmartTriageWorker>>(),
            provider.GetRequiredService<IRestoreHold>()));
        services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<SmartTriageWorker>());
        services.AddSingleton<IDailyBriefing>(provider => new DailyBriefingService(
            provider.GetRequiredService<IAiGateway>(),
            provider.GetRequiredService<SmartTriageStore>(),
            provider.GetRequiredService<ILogger<DailyBriefingService>>()));
        return services;
    }

    /// <summary>介面語言：背景執行緒的介面文化是應用程式啟動時設定的預設文化。</summary>
    private static AiOutputLanguage InterfaceLanguage() =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? AiOutputLanguage.TraditionalChinese : AiOutputLanguage.English;
}
