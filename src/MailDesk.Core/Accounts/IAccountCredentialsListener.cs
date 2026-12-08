using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Accounts;

/// <summary>
/// 帳號的密碼或 OAuth 授權被取代（重新授權成功）時要知道的服務。密碼與 refresh token 是就地取代機密，
/// 不會產生帳號變更的通知，所以先前因帳密被拒而停下的其他同步（通訊錄、行事曆）由這裡喚醒，立即以新的帳密重試。
/// </summary>
public interface IAccountCredentialsListener
{
    /// <summary>帳號的帳密已經取代。實作只排入工作，不在呼叫端的執行緒上連線。</summary>
    void CredentialsReplaced(AccountId account);
}
