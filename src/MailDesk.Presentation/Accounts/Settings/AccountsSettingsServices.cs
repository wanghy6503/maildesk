using MailDesk.Core.Accounts;
using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Calendar;
using MailDesk.Core.Contacts;
using MailDesk.Core.Conversion;
using MailDesk.Core.LocalArchive;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Presentation.Maintenance;
using MailDesk.Presentation.Notifications;
using MailDesk.Presentation.Status;

namespace MailDesk.Presentation.Accounts.Settings;

/// <summary>
/// 帳號頁使用的服務。每個設定都經由它的擁有者讀寫，所以其他入口（帳號的右鍵選單、資料夾窗格、AI 管理視窗）的變更立即互相反映；
/// 選用的服務不存在時（例如沒有 AI 或新郵件通知）對應的設定不顯示。
/// </summary>
public sealed class AccountsSettingsServices
{
    /// <summary>帳號的用例：改名、識別色、排列順序、停用與啟用、重新授權與放行憑證。</summary>
    public required IAccountUseCases Accounts { get; init; }

    /// <summary>帳號的名稱、識別色、是否啟用與寄件暫停，依排列順序。</summary>
    public required IAccountProfiles Profiles { get; init; }

    /// <summary>帳號目錄：資料夾與用途；它的變更通知讓頁面重新讀取。</summary>
    public required IMailboxDirectory Directory { get; init; }

    /// <summary>帳號的連線設定（只讀，判斷重新登入的方式與重新設定的帶入值）。</summary>
    public required IAccountSettingsStore ConnectionSettings { get; init; }

    /// <summary>帳號的同步狀態與可以執行的動作。</summary>
    public required SyncStatusViewModel Status { get; init; }

    /// <summary>主視窗與其他視窗的導覽：精靈、資料夾用途、寄件身分、AI 管理視窗。</summary>
    public required IAccountSettingsNavigation Navigation { get; init; }

    /// <summary>深連結的要求：頁面建立或開啟中時取走並選取帳號。</summary>
    public required AccountSettingsLink Link { get; init; }

    /// <summary>移除帳號的確認與移除。</summary>
    public required AccountRemovalFlow Removal { get; init; }

    /// <summary>介面執行緒的同步內容：擁有者服務的變更通知經由它轉到介面執行緒。</summary>
    public required SynchronizationContext Ui { get; init; }

    /// <summary>憑證的有效期間以它的本地時區呈現。</summary>
    public required TimeProvider Time { get; init; }

    /// <summary>台灣繁體顯示的帳號覆寫；沒有時不顯示這個設定。</summary>
    public IDisplayConversion? Conversion { get; init; }

    /// <summary>智慧整理的逐帳號設定；沒有 AI 時不顯示。</summary>
    public ISmartTriageSettings? SmartTriage { get; init; }

    /// <summary>新郵件通知的設定（逐帳號的開關）；沒有時不顯示。</summary>
    public NotificationSettingsService? Notifications { get; init; }

    /// <summary>寄件暫停的寫入；沒有時不顯示。</summary>
    public ISubmissionCommands? Sending { get; init; }

    /// <summary>寄送的讀取：寄件暫停改變時的通知。</summary>
    public ISubmissionReader? SendingReader { get; init; }

    /// <summary>本機封存的改名。</summary>
    public ILocalArchive? LocalArchive { get; init; }

    /// <summary>複製 OAuth 登入網址。</summary>
    public IAccountWizardPlatform? Platform { get; init; }

    /// <summary>通訊錄的同步（「通訊錄」區段）；沒有時不顯示這個區段。</summary>
    public IContactSync? ContactSync { get; init; }

    /// <summary>行事曆的同步（「行事曆」區段）；沒有時不顯示這個區段。</summary>
    public ICalendarSync? CalendarSync { get; init; }

    /// <summary>OAuth 帳號的通訊錄與行事曆授權（漸進同意）；沒有時按下授權說明這個版本還不能取得授權。</summary>
    public ISyncAuthorization? SyncAuthorization { get; init; }

    /// <summary>非預期的失敗時呼叫（記錄用）；使用者看到的是就地的說明。</summary>
    public Action<Exception>? ReportFailure { get; init; }
}
