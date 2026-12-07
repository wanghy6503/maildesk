using MailDesk.Core.Diagnostics;
using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Diagnostics;

/// <summary>診斷匯出的檔案對話框，由桌面程式實作。只能在介面執行緒上呼叫。</summary>
public interface IDiagnosticsFileDialogs
{
    /// <summary>選擇 ZIP 檔的儲存位置；目的地已存在時對話框已經確認過取代。取消時傳回 <see langword="null"/>。</summary>
    /// <param name="suggestedFileName">預設的檔名（含副檔名）。</param>
    string? ChooseExportDestination(string suggestedFileName);
}

/// <summary>「診斷」頁需要的服務。</summary>
/// <param name="Health">健康檢查與最近一次的結果。</param>
/// <param name="Export">診斷匯出。</param>
/// <param name="Verbose">詳細記錄。</param>
/// <param name="Dialogs">選擇匯出的位置。</param>
/// <param name="Time">完成時間的當地時區與剩餘時間的計算。</param>
/// <param name="Ui">介面執行緒的同步內容；背景完成的檢查與詳細記錄的變更轉到這裡。</param>
public sealed record DiagnosticsPageServices(
    IHealthCheckService Health,
    IDiagnosticsExportService Export,
    IVerboseLogging Verbose,
    IDiagnosticsFileDialogs Dialogs,
    TimeProvider Time,
    SynchronizationContext Ui)
{
    /// <summary>帳號的名稱（健康檢查的項目只有帳號的識別碼）；沒有時以識別碼顯示。</summary>
    public IMailboxDirectory? Accounts { get; init; }

    /// <summary>非預期的失敗（記錄用）；預設忽略。使用者看到的是就地的說明。</summary>
    public Action<Exception>? ReportFailure { get; init; }
}
