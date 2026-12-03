using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Accounts;

/// <summary>
/// 帳號新增精靈的介面文字。資源檔與這個型別同名，預設為台灣繁體中文，另有英文。
/// 檢視中的固定標籤以 <c>{loc:Text {x:Type accounts:AccountWizardStrings}, 鍵}</c> 取得；會變動的文字由 ViewModel 提供。
/// </summary>
/// <remarks>
/// 供應者的設定說明以 <see cref="Core.Accounts.Providers.MailProviderDescriptor.SetupHelpResourceKey"/> 為鍵；
/// 錯誤的說明以 <c>ErrorReason_</c> 與 <c>ErrorAdvice_</c> 加上 <see cref="Core.Accounts.MailErrorReason"/> 的名稱為鍵。
/// </remarks>
public sealed class AccountWizardStrings
{
    private AccountWizardStrings()
    {
    }

    internal static StringTable Table { get; } = StringTable.For<AccountWizardStrings>();
}
