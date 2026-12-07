namespace MailDesk.Presentation.Tray;

/// <summary>
/// 結束整個應用程式的共同流程，由桌面程式實作：關閉所有視窗（撰寫中的草稿先保存）、停止背景工作、釋放儲存，
/// 結束代碼 0。系統匣的「結束 MailDesk」、圖示關閉時關閉主視窗，以及應用程式自己重新啟動都走這裡。
/// </summary>
/// <remarks>只能在介面執行緒上呼叫。</remarks>
public interface IApplicationShutdown
{
    /// <summary>
    /// 已經開始結束。主視窗據此判斷這次關閉是真的要結束，而不是縮到系統匣。
    /// </summary>
    bool IsExiting { get; }

    /// <summary>
    /// 開始結束。保存草稿是非同步的，因此呼叫後不保證立即結束；重複呼叫不會重新開始。
    /// </summary>
    void BeginExit();
}
