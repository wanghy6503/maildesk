using MailDesk.Core.Backup;
using MailDesk.Presentation.Startup;

namespace MailDesk.Presentation.Backup;

/// <summary>
/// 備份與還原需要的檔案與資料夾選擇對話框，由桌面程式實作。只能在介面執行緒上呼叫；每個方法顯示一個對話框並等待使用者選擇。
/// </summary>
public interface IBackupFileDialogs
{
    /// <summary>選擇備份檔的儲存位置；目的地已存在時對話框已經確認過取代。取消時傳回 <see langword="null"/>。</summary>
    /// <param name="suggestedFileName">預設的檔名（含副檔名）。</param>
    string? ChooseBackupDestination(string suggestedFileName);

    /// <summary>選擇要還原的備份檔；取消時傳回 <see langword="null"/>。</summary>
    string? ChooseBackupFile();

    /// <summary>選擇還原的目標資料夾；取消時傳回 <see langword="null"/>。</summary>
    /// <param name="initialFolder">對話框一開始顯示的位置；不存在時由對話框決定。</param>
    string? ChooseRestoreFolder(string? initialFolder);
}

/// <summary>以另一個執行個體開啟指定的設定檔，由桌面程式實作（以 <c>--profile</c> 啟動同一個執行檔）。不同的設定檔可以同時執行。</summary>
public interface IProfileLauncher
{
    /// <summary>啟動新的程序開啟 <paramref name="profileDirectory"/>；無法啟動時傳回 <see langword="false"/>。</summary>
    bool Open(string profileDirectory);
}

/// <summary>「備份」頁需要的服務。</summary>
/// <param name="Backup">建立備份與估計。</param>
/// <param name="Dialogs">選擇儲存位置。</param>
/// <param name="Ui">介面執行緒的同步內容；進度的通知轉到這裡。</param>
public sealed record BackupPageServices(IBackupService Backup, IBackupFileDialogs Dialogs, SynchronizationContext Ui)
{
    /// <summary>非預期的失敗（記錄用）；預設忽略。使用者看到的是就地的說明。</summary>
    public Action<Exception>? ReportFailure { get; init; }
}

/// <summary>「還原」頁需要的服務。</summary>
/// <param name="Restore">檢查與還原。</param>
/// <param name="Dialogs">選擇備份檔與目標資料夾。</param>
/// <param name="Launcher">開啟還原的設定檔。</param>
/// <param name="Restart">還原到目前的設定檔之後重新啟動；沒有時請使用者自己重新開啟 MailDesk。</param>
/// <param name="Time">備份建立時間的當地時區。</param>
/// <param name="Ui">介面執行緒的同步內容；進度的通知轉到這裡。</param>
public sealed record RestorePageServices(
    IRestoreService Restore,
    IBackupFileDialogs Dialogs,
    IProfileLauncher Launcher,
    IApplicationRestart? Restart,
    TimeProvider Time,
    SynchronizationContext Ui)
{
    /// <summary>非預期的失敗（記錄用）；預設忽略。使用者看到的是就地的說明。</summary>
    public Action<Exception>? ReportFailure { get; init; }
}
