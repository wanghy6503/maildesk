using MailDesk.Core.Accounts;
using MailDesk.Presentation.Accounts;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.Desktop.Accounts;

/// <summary>
/// 把「新增帳號」接到外殼：<c>account.add</c> 開啟精靈；帳號加入後以短暫通知告知，並在收件匣出現時選取它。
/// 以範例資料啟動時沒有帳號的用例，命令改為說明原因。
/// </summary>
internal sealed class AccountWizardEntry(IServiceProvider services, ToastService toasts)
{
    /// <summary>綁定 <c>account.add</c>；外殼在檢查命令是否都有執行者之前呼叫一次。</summary>
    public void Bind(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        if (services.GetService<IAccountUseCases>() is null)
        {
            string reason = StringTable.For<AccountWizardStrings>()["UnavailableSampleData"];
            registry.Bind(CommandIds.AddAccount, _ => toasts.Show(new Toast(reason)));
            return;
        }

        AccountWizardViewModel wizard = services.GetRequiredService<AccountWizardViewModel>();
        NewAccountInboxSelection selection = services.GetRequiredService<NewAccountInboxSelection>();
        wizard.BindCommand(registry);
        wizard.AccountAdded += (_, e) =>
        {
            toasts.Show(new Toast(e.Message));
            selection.Select(e.Account);
        };
    }
}
