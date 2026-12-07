namespace MailDesk.Presentation.Startup;

/// <summary>
/// 結束目前的程序並以同一個設定檔重新啟動，由桌面程式實作。新的程序帶著原本的設定檔與外觀相關的參數，
/// 並以重新啟動的參數等待目前的程序完全結束之後才取得單一執行個體，所以不會被當成「第二次啟動」而把參數轉送回來。
/// 只能在介面執行緒上呼叫。
/// </summary>
public interface IApplicationRestart
{
    /// <summary>
    /// 啟動新的程序，然後走一般的結束流程（關閉所有視窗、停止背景工作、釋放儲存）。
    /// 新的程序無法啟動時不結束目前的程序，回傳 <see langword="false"/>。
    /// </summary>
    bool Restart();
}
