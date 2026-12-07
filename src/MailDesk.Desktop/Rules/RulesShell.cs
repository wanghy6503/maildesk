using System.Windows;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Rules;
using MailDesk.DesignSystem.Theming;
using MailDesk.Desktop.Windows;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Rules;
using MailDesk.Presentation.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Rules;

/// <summary>
/// <see cref="IRulesLauncher"/> 的桌面實作：同時最多一個規則的管理視窗，已開啟時啟用它並切到要求的帳號與規則。
/// </summary>
/// <remarks>只能在介面執行緒上使用。</remarks>
internal sealed partial class RulesShell : IRulesLauncher, IDisposable
{
    private readonly RulesServices _services;
    private readonly ThemeService _theme;
    private readonly SecondaryWindows _windows;
    private readonly ILogger<RulesShell> _logger;
    private RulesWindow? _window;
    private RulesViewModel? _rules;

    public RulesShell(RulesServices services, ThemeService theme, SecondaryWindows windows, ILogger<RulesShell> logger)
    {
        _services = services;
        _theme = theme;
        _windows = windows;
        _logger = logger;
    }

    public void Open(AccountId? account = null, RuleId? rule = null)
    {
        if (_window is not null && _rules is not null)
        {
            Startup.WindowActivation.BringToFront(_window);
            if (account is not null || rule is not null)
            {
                Watch(_rules.ShowAsync(account, rule));
            }

            return;
        }

        _rules = new RulesViewModel(_services);
        _window = new RulesWindow(_rules, Watch);
        _theme.Attach(_window);

        // 擁有者一律是主視窗：規則屬於整個程式，不隨其他視窗關閉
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

        _window.Closed += (_, _) =>
        {
            _window = null;
            _rules = null;
        };
        _windows.Attach(_window, WindowKinds.Rules);
        _window.Show();
        Watch(_rules.LoadAsync(account, rule));
    }

    /// <summary>應用程式結束時釋放呈現模型；視窗隨應用程式一起關閉。</summary>
    public void Dispose()
    {
        _rules?.Dispose();
        _rules = null;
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
            // 視窗已經關閉
        }
#pragma warning disable CA1031 // 背景工作的失敗不得讓應用程式結束；記錄後由使用者重試
        catch (Exception exception)
        {
            RulesWorkFailed(_logger, exception);
        }
#pragma warning restore CA1031
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Work in the rules window failed")]
    private static partial void RulesWorkFailed(ILogger logger, Exception exception);
}

/// <summary>把規則的管理介面註冊進相依注入容器。</summary>
internal static class RulesInterfaceServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IRulesLauncher"/>（單一實例）與規則停用的通知（「開啟規則」前往那條規則）。容器中必須另有
    /// <see cref="IMailRules"/> 與 <see cref="IRuleRunner"/>（基礎設施的 <c>AddRules</c>）、<see cref="IMailboxDirectory"/>、
    /// <see cref="IThreadReader"/>、<see cref="TimeProvider"/>、主題服務、視窗的位置記憶（<c>AddSecondaryWindows</c>）、通知列與介面執行緒的同步內容。
    /// 以範例資料啟動時不要呼叫：沒有規則，「管理規則」說明不可用。
    /// </summary>
    public static IServiceCollection AddRulesInterface(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IRulesLauncher>(provider =>
        {
            ILogger<RulesShell> logger = provider.GetRequiredService<ILogger<RulesShell>>();
            var rules = new RulesServices(
                provider.GetRequiredService<IMailRules>(),
                provider.GetRequiredService<IRuleRunner>(),
                provider.GetRequiredService<IMailboxDirectory>(),
                provider.GetRequiredService<IThreadReader>(),
                provider.GetRequiredService<TimeProvider>(),
                provider.GetRequiredService<SynchronizationContext>())
            {
                ReportFailure = exception => RulesLog.WorkFailed(logger, exception),
            };
            return new RulesShell(rules, provider.GetRequiredService<ThemeService>(), provider.GetRequiredService<SecondaryWindows>(), logger);
        });
        services.AddSingleton(provider => new RuleDisabledNotice(
            provider.GetRequiredService<IMailRules>(),
            provider.GetRequiredService<NotificationBarService>(),
            provider.GetRequiredService<SynchronizationContext>(),
            openRules: (account, rule) =>
            {
                provider.GetRequiredService<IRulesLauncher>().Open(account, rule);
                return Task.CompletedTask;
            },
            onFailure: exception => RulesLog.NoticeFailed(provider.GetRequiredService<ILogger<RuleDisabledNotice>>(), exception)));
        return services;
    }
}

/// <summary>規則介面的日誌。</summary>
internal static partial class RulesLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Reading or writing rules failed unexpectedly")]
    public static partial void WorkFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Opening or checking a disabled-rule notice failed unexpectedly")]
    public static partial void NoticeFailed(ILogger logger, Exception exception);
}
