using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Conversion;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Startup;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Conversion;

/// <summary>
/// 台灣繁體顯示的介面：設定中心「閱讀與中文顯示」的中文顯示頁、帳號節點選單中的帳號覆寫、第一次的詢問（通知列），
/// 以及引擎無法使用時狀態列的說明。
/// </summary>
/// <remarks>以範例資料啟動時沒有郵件資料庫：不提供帳號覆寫，也不詢問第一次的選擇（範例帳號不是使用者加入的帳號）。</remarks>
internal sealed class ChineseDisplayShell : IDisposable
{
    private readonly ToastService _toasts;
    private readonly ILogger<ChineseDisplayShell> _logger;
    private readonly ConversionFirstChoicePrompt? _prompt;
    private readonly ConversionUnavailableNotice _notice;

    public ChineseDisplayShell(
        IDisplayConversion display,
        IChineseConverter converter,
        IMailboxDirectory directory,
        NotificationBarService notifications,
        StatusBarService statusBar,
        ToastService toasts,
        SynchronizationContext uiContext,
        StartupOptions options,
        ILogger<ChineseDisplayShell> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _toasts = toasts;
        _logger = logger;
        Settings = new ChineseDisplaySettingsViewModel(display, converter, uiContext, canOverrideAccounts: !options.SampleData);
        _prompt = options.SampleData ? null : new ConversionFirstChoicePrompt(display, directory, notifications, uiContext, ReportFailure);
        _notice = new ConversionUnavailableNotice(display, converter, statusBar, uiContext);
    }

    /// <summary>設定中心的中文顯示頁承載的設定，也提供帳號覆寫的選項；整個應用程式共用一個，由這裡釋放。</summary>
    public ChineseDisplaySettingsViewModel Settings { get; }

    /// <summary>開始觀察引擎的狀態，並在需要時詢問第一次的選擇。只呼叫一次，在介面執行緒上。</summary>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _notice.Start();
        return _prompt?.StartAsync(cancellationToken) ?? Task.CompletedTask;
    }

    /// <summary>保存帳號覆寫（帳號節點的選單）；失敗時記錄並以短暫通知告知。</summary>
    public async void SetAccountMode(AccountId account, ChineseConversionMode? mode, CancellationToken cancellationToken)
    {
#pragma warning disable CA1031 // 選單的點擊沒有呼叫端可以接手例外；失敗記錄並告知使用者
        try
        {
            await Settings.SetAccountModeAsync(account, mode, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            ReportFailure(exception);
            _toasts.Show(new Toast(ChineseDisplayStrings.Get("SaveFailed")));
        }
#pragma warning restore CA1031
    }

    public void Dispose()
    {
        _prompt?.Dispose();
        _notice.Dispose();
        Settings.Dispose();
    }

    private void ReportFailure(Exception exception) => ChineseDisplayLog.Failed(_logger, exception);
}

/// <summary>台灣繁體顯示的介面的日誌訊息。不含郵件文字、保護詞或引擎的錯誤訊息。</summary>
internal static partial class ChineseDisplayLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "A Taiwan Traditional display setting could not be applied")]
    public static partial void Failed(ILogger logger, Exception exception);
}

/// <summary>把台灣繁體顯示的介面註冊進相依注入容器。</summary>
internal static class ChineseDisplayInterfaceServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="ChineseDisplayShell"/>。容器中必須另有台灣繁體顯示的設定與引擎（<c>AddDisplayConversion</c>）、導覽、
    /// 回饋服務、介面執行緒的同步內容、啟動選項與日誌。
    /// </summary>
    public static IServiceCollection AddChineseDisplayInterface(this IServiceCollection services, StartupOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        services.AddSingleton(provider => new ChineseDisplayShell(
            provider.GetRequiredService<IDisplayConversion>(),
            provider.GetRequiredService<IChineseConverter>(),
            provider.GetRequiredService<IMailboxDirectory>(),
            provider.GetRequiredService<NotificationBarService>(),
            provider.GetRequiredService<StatusBarService>(),
            provider.GetRequiredService<ToastService>(),
            provider.GetRequiredService<SynchronizationContext>(),
            options,
            provider.GetRequiredService<ILogger<ChineseDisplayShell>>()));
        return services;
    }
}
