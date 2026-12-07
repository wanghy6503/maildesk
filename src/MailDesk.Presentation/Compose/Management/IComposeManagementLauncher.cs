using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Compose.Management;

/// <summary>
/// 開啟寄件身分、簽名與範本的管理介面（一個獨立視窗；設定中心、帳號的選單與撰寫檢視都經由它開啟），由桌面程式實作。整個程序同時最多一個管理介面；
/// 已開啟時啟用它並切到要求的頁。只能在介面執行緒上呼叫。
/// </summary>
public interface IComposeManagementLauncher
{
    /// <summary>開啟（或啟用）管理介面。</summary>
    /// <param name="page">要顯示的頁。</param>
    /// <param name="account">寄件身分頁要選取的帳號（從帳號的右鍵選單開啟時）；沒有時為 <see langword="null"/>。</param>
    /// <param name="draft">
    /// 開啟它的撰寫檢視（從撰寫檢視的選單開啟時）：範本頁因此可以「從目前的草稿建立範本」。沒有時為 <see langword="null"/>，
    /// 已開啟的管理介面保留原本的草稿。
    /// </param>
    /// <param name="createTemplateFromDraft">開啟後立即從 <paramref name="draft"/> 建立一個新的範本（撰寫檢視的「以這份草稿建立範本」）。</param>
    void Open(ComposeManagementPage page, AccountId? account = null, ComposeViewModel? draft = null, bool createTemplateFromDraft = false);
}
