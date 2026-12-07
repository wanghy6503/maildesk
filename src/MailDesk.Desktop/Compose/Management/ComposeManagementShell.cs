using System.Windows;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Compose.Signatures;
using MailDesk.Core.Compose.Templates;
using MailDesk.Core.Mailbox;
using MailDesk.DesignSystem.Theming;
using MailDesk.Desktop.Windows;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Compose.Management;
using MailDesk.Presentation.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MailDesk.Desktop.Compose.Management;

/// <summary>
/// <see cref="IComposeManagementLauncher"/> 的桌面實作：同時最多一個管理視窗，已開啟時啟用它並切到要求的頁。
/// </summary>
/// <remarks>只能在介面執行緒上使用。</remarks>
internal sealed partial class ComposeManagementShell : IComposeManagementLauncher, IDisposable
{
    private readonly ComposeManagementServices _services;
    private readonly ComposeEditorHost _editorHost;
    private readonly ThemeService _theme;
    private readonly SecondaryWindows _windows;
    private readonly ILogger<ComposeManagementShell> _logger;
    private ComposeManagementWindow? _window;
    private ComposeManagementViewModel? _management;

    public ComposeManagementShell(ComposeManagementServices services, ComposeEditorHost editorHost, ThemeService theme, SecondaryWindows windows, ILogger<ComposeManagementShell> logger)
    {
        _services = services;
        _editorHost = editorHost;
        _theme = theme;
        _windows = windows;
        _logger = logger;
    }

    public void Open(ComposeManagementPage page, AccountId? account = null, ComposeViewModel? draft = null, bool createTemplateFromDraft = false)
    {
        if (_window is null || _management is null)
        {
            _management = new ComposeManagementViewModel(_services);
            _window = new ComposeManagementWindow(_management, _editorHost, Watch);
            _theme.Attach(_window);
            // 擁有者一律是主視窗：管理視窗屬於整個程式，不能隨開啟它的獨立撰寫視窗一起關閉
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
                _management = null;
            };
            _management.Page = page;
            SetDraft(_management, draft);
            _windows.Attach(_window, WindowKinds.ComposeManagement);
            _window.Show();
            Watch(LoadAsync(_management, account, createTemplateFromDraft && draft is not null));
            return;
        }

        _management.Page = page;
        if (draft is not null)
        {
            SetDraft(_management, draft);
        }

        Startup.WindowActivation.BringToFront(_window);
        if (account is { } target)
        {
            Watch(_management.Identities.ShowAccountAsync(target));
        }

        if (createTemplateFromDraft && draft is not null)
        {
            Watch(_management.Templates.CreateFromDraftCommand.ExecuteAsync(null));
        }
    }

    /// <summary>應用程式結束時釋放管理介面的檢視模型；視窗隨應用程式一起關閉。</summary>
    public void Dispose()
    {
        _management?.Dispose();
        _management = null;
        _window = null;
    }

    private static void SetDraft(ComposeManagementViewModel management, ComposeViewModel? draft) =>
        management.Templates.DraftSource = draft is null
            ? null
            : async () => draft.IsClosed ? null : await draft.CaptureTemplateAsync().ConfigureAwait(true);

    private static async Task LoadAsync(ComposeManagementViewModel management, AccountId? account, bool createTemplate)
    {
        await management.LoadAsync(account).ConfigureAwait(true);
        if (createTemplate)
        {
            await management.Templates.CreateFromDraftCommand.ExecuteAsync(null).ConfigureAwait(true);
        }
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
            ManagementWorkFailed(_logger, exception);
        }
#pragma warning restore CA1031
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Work in the identities, signatures and templates window failed")]
    private static partial void ManagementWorkFailed(ILogger logger, Exception exception);
}

/// <summary>把寄件身分、簽名與範本的管理介面註冊進相依注入容器。</summary>
internal static class ComposeManagementInterfaceServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IComposeManagementLauncher"/>（單一實例）。容器中必須另有 <see cref="IIdentityManager"/>、<see cref="ISignatureLibrary"/>
    /// 與 <see cref="ITemplateLibrary"/>（基礎設施的 <c>AddIdentityManagement</c>、<c>AddSignatureLibrary</c>、<c>AddTemplateLibrary</c>），
    /// 以及編輯器主機（<c>AddComposeEditorHost</c>）、主題服務、視窗的位置記憶（<c>AddSecondaryWindows</c>）與介面執行緒的同步內容。沒有註冊時撰寫檢視與帳號的選單不顯示管理的項目。
    /// </summary>
    public static IServiceCollection AddComposeManagementInterface(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IComposeManagementLauncher>(provider =>
        {
            ILogger<ComposeManagementShell> logger = provider.GetRequiredService<ILogger<ComposeManagementShell>>();
            var management = new ComposeManagementServices(
                provider.GetRequiredService<IIdentityManager>(),
                provider.GetRequiredService<ISignatureLibrary>(),
                provider.GetRequiredService<ITemplateLibrary>(),
                provider.GetRequiredService<SynchronizationContext>())
            {
                ReportFailure = exception => ComposeShellLog.ComposeWorkFailed(provider.GetRequiredService<ILogger<ComposeShell>>(), exception),
            };
            return new ComposeManagementShell(management, provider.GetRequiredService<ComposeEditorHost>(), provider.GetRequiredService<ThemeService>(), provider.GetRequiredService<SecondaryWindows>(), logger);
        });
        return services;
    }
}
