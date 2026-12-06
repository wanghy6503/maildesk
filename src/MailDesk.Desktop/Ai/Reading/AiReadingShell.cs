using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Custom;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Settings;
using MailDesk.Desktop.Snooze;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Ai.Reading;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Startup;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Ai.Reading;

/// <summary>
/// 主視窗的閱讀助手：側邊面板、閱讀區的精簡卡片與翻譯的提示，來源是主視窗的閱讀區。
/// 面板放在閱讀區的網頁區之外（閱讀窗格的右側），焦點的移動與返回由外殼處理。
/// </summary>
/// <remarks>只能在介面執行緒上使用。整個程序一個，隨外殼一起處置。</remarks>
internal sealed partial class AiReadingShell : IDisposable
{
    private readonly ReadingAiSource _source;

    public AiReadingShell(AiReadingServices services, ReadingViewModel reading, ILogger<AiReadingShell> logger)
    {
        _source = new ReadingAiSource(reading, exception => WorkFailed(logger, exception));
        Panel = new AiReadingAssistantViewModel(services, _source);
        Card = new AiReadingCardViewModel(services, _source, Panel);
    }

    /// <summary>側邊面板。</summary>
    public AiReadingAssistantViewModel Panel { get; }

    /// <summary>閱讀區頂端的精簡卡片（含翻譯的提示）。</summary>
    public AiReadingCardViewModel Card { get; }

    public void Dispose()
    {
        Card.Dispose();
        Panel.Dispose();
        _source.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Work in the AI reading assistant failed unexpectedly")]
    internal static partial void WorkFailed(ILogger logger, Exception exception);
}

/// <summary>把閱讀助手的介面註冊進相依注入容器。</summary>
internal static class AiReadingInterfaceServiceCollectionExtensions
{
    /// <summary>
    /// 一律把 <c>ai.assistant.toggle</c> 登錄為需要 AI 的命令（AI 尚未設定或以範例資料啟動時以「尚未設定 AI」說明不可用）；
    /// 不是範例資料時另外註冊 <see cref="AiReadingShell"/>（面板、精簡卡片與翻譯的提示）。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有（不是範例資料時）：<see cref="IAiReadingAssistant"/>（基礎設施的 <c>AddAiReadingActions</c>）、<see cref="IAiSettingsService"/>、
    /// <see cref="IAiAvailability"/>（<c>AddAiInterface</c>）、<see cref="IThreadReader"/>、<see cref="IIdentityDirectory"/>、<see cref="ITextClipboard"/>、
    /// 主視窗的 <see cref="ReadingViewModel"/>、<see cref="SnoozeShell"/>、<see cref="ToastService"/>、<see cref="ISettingsStore"/>、
    /// <see cref="TimeProvider"/>、介面執行緒的同步內容與日誌；草稿服務與撰寫的入口有註冊時提供「放進回覆草稿」，
    /// <see cref="IAiCustomActionService"/>（基礎設施的 <c>AddAiCustomActions</c>）有註冊時動作清單列出適用的自訂動作。
    /// </remarks>
    public static IServiceCollection AddAiReadingInterface(this IServiceCollection services, StartupOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        services.AddAiCommandRequirement(CommandIds.AiAssistantToggle);
        if (options.SampleData)
        {
            return services;
        }

        services.AddSingleton(provider =>
        {
            ILogger<AiReadingShell> logger = provider.GetRequiredService<ILogger<AiReadingShell>>();
            ISettingsStore settings = provider.GetRequiredService<ISettingsStore>();
            TimeProvider time = provider.GetRequiredService<TimeProvider>();
            ITextClipboard clipboard = provider.GetRequiredService<ITextClipboard>();
            var handoff = new ReadingAssistantHandoff(
                provider.GetService<IDraftService>(),
                provider.GetService<IComposeLauncher>(),
                () => (settings.Read(ComposePreferences.SectionName, ComposePreferences.Default) ?? ComposePreferences.Default).Format,
                clipboard,
                provider.GetRequiredService<ToastService>(),
                provider.GetRequiredService<SnoozeShell>().Commands?.Picker,
                time);
            var readingServices = new AiReadingServices(
                provider.GetRequiredService<IAiReadingAssistant>(),
                provider.GetRequiredService<IAiAvailability>(),
                provider.GetRequiredService<IAiSettingsService>(),
                provider.GetRequiredService<IThreadReader>(),
                provider.GetRequiredService<IIdentityDirectory>(),
                clipboard,
                time,
                provider.GetRequiredService<SynchronizationContext>())
            {
                Handoff = handoff,
                CustomActions = provider.GetService<IAiCustomActionService>(),
                ReportFailure = exception => AiReadingShell.WorkFailed(logger, exception),
            };
            return new AiReadingShell(readingServices, provider.GetRequiredService<ReadingViewModel>(), logger);
        });
        return services;
    }
}
