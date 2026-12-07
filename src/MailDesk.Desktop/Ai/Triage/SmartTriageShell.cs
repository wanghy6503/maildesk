using System.Windows;
using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Mailbox;
using MailDesk.DesignSystem.Theming;
using MailDesk.Desktop.Windows;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Ai.Reading;
using MailDesk.Presentation.Ai.Triage;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Startup;
using MailDesk.Presentation.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Ai.Triage;

/// <summary>
/// 主視窗的智慧整理：清單列的重點與提示、閱讀區頂端的卡片與每日簡報的視窗（同時最多一個）。
/// 清單與卡片只讀本機已有的結果，不執行任何 AI；簡報只在使用者按下時執行。
/// </summary>
/// <remarks>只能在介面執行緒上使用。整個程序一個，隨容器一起處置。</remarks>
internal sealed partial class SmartTriageShell : IDisposable
{
    private readonly DailyBriefingServices _briefing;
    private readonly ThemeService _theme;
    private readonly SecondaryWindows _windows;
    private readonly ReadingAiSource _source;
    private DailyBriefingWindow? _window;

    public SmartTriageShell(
        ISmartTriageResults results,
        DailyBriefingServices briefing,
        ThreadListViewModel list,
        ReadingViewModel reading,
        ThemeService theme,
        SecondaryWindows windows,
        SynchronizationContext ui,
        ILogger<SmartTriageShell> logger)
    {
        _briefing = briefing;
        _theme = theme;
        _windows = windows;
        Action<Exception> report = exception => WorkFailed(logger, exception);
        _source = new ReadingAiSource(reading, report);
        List = new SmartTriageListDecorator(list, results, ui, report);
        Card = new SmartTriageCardViewModel(results, _source, ui, report);
    }

    /// <summary>清單列的重點與提示。</summary>
    public SmartTriageListDecorator List { get; }

    /// <summary>閱讀區頂端的卡片。</summary>
    public SmartTriageCardViewModel Card { get; }

    /// <summary>開啟（或啟用）每日簡報的視窗；不會自動產生，使用者按下「產生簡報」才送出。</summary>
    public void OpenBriefing()
    {
        if (_window is not null)
        {
            Startup.WindowActivation.BringToFront(_window);
            return;
        }

        _window = new DailyBriefingWindow(new DailyBriefingViewModel(_briefing));
        _theme.Attach(_window);

        // 擁有者一律是主視窗：簡報屬於整個程式，不隨其他視窗關閉
        Window? owner = Application.Current?.MainWindow;
        if (owner is { IsLoaded: true })
        {
            _window.Owner = owner;
            _window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            _window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        _window.Closed += (_, _) => _window = null;
        _windows.Attach(_window, WindowKinds.DailyBriefing);
        _window.Show();
    }

    public void Dispose()
    {
        _window?.Close();
        _window = null;
        Card.Dispose();
        List.Dispose();
        _source.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Work in smart triage failed unexpectedly")]
    internal static partial void WorkFailed(ILogger logger, Exception exception);
}

/// <summary>把智慧整理的介面註冊進相依注入容器。</summary>
internal static class SmartTriageInterfaceServiceCollectionExtensions
{
    /// <summary>
    /// 一律把 <c>ai.briefing.open</c> 登錄為需要 AI 的命令（AI 尚未設定或以範例資料啟動時以「尚未設定 AI」說明不可用）；
    /// 不是範例資料時另外註冊 AI 管理視窗的「智慧整理」分頁與 <see cref="SmartTriageShell"/>（清單列的重點、閱讀區的卡片與每日簡報）。
    /// </summary>
    /// <remarks>
    /// 容器中必須另有（不是範例資料時）：基礎設施的 <c>AddSmartTriage</c>（<see cref="ISmartTriageSettings"/>、<see cref="ISmartTriageResults"/>、
    /// <see cref="IDailyBriefing"/>）、<c>AddAiInterface</c>（<see cref="AiSettingsServices"/>、<see cref="IAiAvailability"/>）、<see cref="IMailboxDirectory"/>、
    /// 主視窗的 <see cref="ThreadListViewModel"/> 與 <see cref="ReadingViewModel"/>、<see cref="ITextClipboard"/>、主題服務、視窗的位置記憶（<c>AddSecondaryWindows</c>）、<see cref="TimeProvider"/>、
    /// 介面執行緒的同步內容與日誌。外殼以可選的建構參數取得 <see cref="SmartTriageShell"/>。
    /// </remarks>
    public static IServiceCollection AddSmartTriageInterface(this IServiceCollection services, StartupOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        services.AddAiCommandRequirement(CommandIds.AiBriefingOpen);
        if (options.SampleData)
        {
            return services;
        }

        services.AddAiSettingsPage<SmartTriagePageViewModel, SmartTriagePageView>(
            (provider, context) => new SmartTriagePageViewModel(
                provider.GetRequiredService<AiSettingsServices>(),
                context,
                provider.GetRequiredService<ISmartTriageSettings>(),
                provider.GetRequiredService<ISmartTriageResults>(),
                provider.GetRequiredService<IMailboxDirectory>()));
        services.AddSingleton(provider =>
        {
            ILogger<SmartTriageShell> logger = provider.GetRequiredService<ILogger<SmartTriageShell>>();
            var briefing = new DailyBriefingServices(
                provider.GetRequiredService<IDailyBriefing>(),
                provider.GetRequiredService<IAiAvailability>(),
                provider.GetRequiredService<ITextClipboard>(),
                provider.GetRequiredService<TimeProvider>(),
                provider.GetRequiredService<SynchronizationContext>())
            {
                ReportFailure = exception => SmartTriageShell.WorkFailed(logger, exception),
            };
            return new SmartTriageShell(
                provider.GetRequiredService<ISmartTriageResults>(),
                briefing,
                provider.GetRequiredService<ThreadListViewModel>(),
                provider.GetRequiredService<ReadingViewModel>(),
                provider.GetRequiredService<ThemeService>(),
                provider.GetRequiredService<SecondaryWindows>(),
                provider.GetRequiredService<SynchronizationContext>(),
                logger);
        });
        return services;
    }
}
