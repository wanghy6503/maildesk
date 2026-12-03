using MailDesk.Core.Accounts;
using MailDesk.Presentation.Accounts;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Workspace;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.Desktop.Accounts;

/// <summary>把帳號新增精靈註冊進相依注入容器。</summary>
internal static class AccountWizardServiceCollectionExtensions
{
    /// <summary>
    /// 註冊精靈的 ViewModel、Windows 上的原生能力、新帳號收件匣的選取，以及把 <c>account.add</c> 接到外殼的
    /// <see cref="AccountWizardEntry"/>（外殼啟動時呼叫它的 <see cref="AccountWizardEntry.Bind"/>）。
    /// </summary>
    /// <remarks>
    /// 精靈需要容器中的 <see cref="IAccountUseCases"/>、<see cref="IOAuthClientRegistry"/>、<see cref="TimeProvider"/>、
    /// <see cref="IOverlayPresenter"/>、資料夾窗格與工作區；以範例資料啟動時沒有帳號的用例，精靈不會被建立，
    /// <see cref="AccountWizardEntry"/> 改為說明原因。
    /// </remarks>
    public static IServiceCollection AddAccountWizard(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IAccountWizardPlatform, WindowsAccountWizardPlatform>();
        services.AddSingleton(provider => new AccountWizardViewModel(
            provider.GetRequiredService<IAccountUseCases>(),
            provider.GetRequiredService<IOAuthClientRegistry>(),
            provider.GetRequiredService<IAccountWizardPlatform>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<IOverlayPresenter>()));
        services.AddSingleton(provider => new NewAccountInboxSelection(
            provider.GetRequiredService<FolderTreeViewModel>(),
            provider.GetRequiredService<WorkspaceContext>()));
        services.AddSingleton<AccountWizardEntry>();
        return services;
    }
}
