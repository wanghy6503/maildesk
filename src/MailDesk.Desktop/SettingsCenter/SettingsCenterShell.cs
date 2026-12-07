using System.Windows;
using MailDesk.DesignSystem.Theming;
using MailDesk.Desktop.Windows;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.SettingsCenter;

/// <summary>
/// <see cref="ISettingsCenterLauncher"/> 的桌面實作：同時最多一個設定中心，已開啟時啟用它並切到要求的頁面。
/// 頁面來自登錄的 <see cref="SettingsCenterPageRegistration"/>，每次開啟視窗時重新列舉（頁面第一次顯示時才建立）。
/// </summary>
/// <remarks>
/// 只能在介面執行緒上使用。建構時不取得任何服務：系統匣與外殼在啟動時就取得這個實例，
/// 而確認、短暫通知這類服務在建立時擷取介面執行緒的同步內容，所以一律在 <see cref="Open"/> 時才取得。
/// 設定中心沒有擁有者視窗：主視窗縮在系統匣時（例如從系統匣選單或通知開啟）它可以單獨顯示，並有自己的工作列按鈕。
/// </remarks>
internal sealed class SettingsCenterShell : ISettingsCenterLauncher, IDisposable
{
    private readonly IServiceProvider _services;
    private readonly ILogger<SettingsCenterShell> _logger;
    private SettingsCenterWindow? _window;
    private SettingsCenterViewModel? _center;

    public SettingsCenterShell(IServiceProvider services, ILogger<SettingsCenterShell> logger)
    {
        _services = services;
        _logger = logger;
    }

    /// <summary>目前開著的設定中心（測試用）；沒有開啟時為 <see langword="null"/>。</summary>
    public SettingsCenterViewModel? Current => _center;

    public void Open(string? pageId = null, string? itemId = null)
    {
        if (_window is not null && _center is not null)
        {
            Startup.WindowActivation.BringToFront(_window);
            if (pageId is not null)
            {
                Watch(_center.ShowAsync(pageId, itemId));
            }

            return;
        }

        List<SettingsCenterPageRegistration> registrations = [.. _services.GetServices<SettingsCenterPageRegistration>()];
        Dictionary<string, Type> views = new(StringComparer.Ordinal);
        foreach (SettingsCenterPageRegistration registration in registrations)
        {
            views.TryAdd(registration.Descriptor.Id, registration.View);
        }

        _center = new SettingsCenterViewModel(
            registrations.Select(registration => new SettingsCenterPageSource(
                registration.Descriptor,
                context => registration.Create(_services, context))),
            exception => SettingsCenterLog.PageFailed(_logger, exception),
            page => SettingsCenterLog.UnknownPage(_logger, page));
        _window = new SettingsCenterWindow(_center, views, Watch);
        _services.GetRequiredService<ThemeService>().Attach(_window);
        _window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        _window.Closed += (_, _) =>
        {
            _window = null;
            _center = null;
        };
        _services.GetRequiredService<SecondaryWindows>().Attach(_window, WindowKinds.Settings);
        Watch(_center.ShowAsync(pageId, itemId));
        _window.Show();
        _window.Activate();
    }

    /// <summary>應用程式結束時關閉設定中心並釋放頁面。</summary>
    public void Dispose()
    {
        _center?.Dispose();
        _center = null;
        _window = null;
    }

    private void Watch(Task work) => _ = ObserveAsync(work);

    private async Task ObserveAsync(Task work)
    {
        try
        {
            await work.ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // 設定中心已經關閉
        }
#pragma warning disable CA1031 // 背景工作的失敗不得讓應用程式結束；記錄後由使用者重試
        catch (Exception exception)
#pragma warning restore CA1031
        {
            SettingsCenterLog.PageFailed(_logger, exception);
        }
    }
}

/// <summary>設定中心的日誌；不記錄任何設定的值。</summary>
internal static partial class SettingsCenterLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Work in the settings center failed unexpectedly")]
    public static partial void PageFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The settings center was asked for the page '{PageId}', which is not registered; the current or first page is shown instead")]
    public static partial void UnknownPage(ILogger logger, string pageId);
}
