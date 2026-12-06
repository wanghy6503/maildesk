using MailDesk.Core.Mailbox;
using MailDesk.Core.Rules;

namespace MailDesk.Presentation.Rules;

/// <summary>規則的管理需要的服務。</summary>
/// <param name="Rules">規則的讀取與寫入（只存在這台電腦）。</param>
/// <param name="Runner">模擬執行與對資料夾重跑。</param>
/// <param name="Directory">帳號與資料夾：選擇帳號、模擬與重跑的資料夾、搬移與標籤的目的地。</param>
/// <param name="Threads">模擬執行列出的討論串的主旨、寄件者與時間。</param>
/// <param name="Time">本機時區：模擬執行列出的時間。</param>
/// <param name="Ui">介面執行緒的同步內容；規則與目錄的變更通知、重跑的進度都轉到這裡。</param>
public sealed record RulesServices(
    IMailRules Rules,
    IRuleRunner Runner,
    IMailboxDirectory Directory,
    IThreadReader Threads,
    TimeProvider Time,
    SynchronizationContext Ui)
{
    /// <summary>讀取或動作的非預期失敗（記錄用）；預設忽略。使用者看到的是就地的「無法完成這個動作」。</summary>
    public Action<Exception>? ReportFailure { get; init; }
}

/// <summary>
/// 開啟規則的管理介面（一個獨立視窗），由桌面程式實作。整個程序同時最多一個；已開啟時啟用它並切到要求的帳號與規則。
/// 只能在介面執行緒上呼叫。
/// </summary>
public interface IRulesLauncher
{
    /// <summary>開啟（或啟用）規則的管理介面。</summary>
    /// <param name="account">
    /// 要顯示的帳號；<see langword="null"/> 時新開啟的介面顯示第一個帳號，已開啟的介面維持原本的帳號。
    /// 切換帳號時目前的規則有未儲存的變更會先詢問。
    /// </param>
    /// <param name="rule">要選取的規則（例如停用通知的「開啟規則」）；規則已不存在時就地說明。</param>
    void Open(AccountId? account = null, RuleId? rule = null);
}
