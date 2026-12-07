using MailDesk.Presentation.Startup;

namespace MailDesk.Presentation.Launch;

/// <summary>啟動路由對主視窗的操作，由桌面程式實作。只能在介面執行緒上呼叫。</summary>
public interface ILaunchShell
{
    /// <summary>把主視窗帶到前面：隱藏時顯示、最小化時還原，再設為前景視窗。</summary>
    void BringMainWindowToFront();

    /// <summary>在主視窗開啟帳號新增精靈；精靈已經開著時不重新開始（使用者輸入到一半的內容保留）。</summary>
    void OpenAccountWizard();
}

/// <summary>啟動路由的診斷紀錄，由桌面程式寫到日誌。紀錄只含種類與數量，不含參數、網址、位址或路徑。</summary>
public interface ILaunchDiagnostics
{
    /// <summary>轉送來的參數不合法；只顯示了主視窗。</summary>
    void ForwardedArgumentsRejected(IReadOnlyList<StartupArgumentError> errors);

    /// <summary>尚無帳號時等待的新信已達上限，這一封被捨棄。</summary>
    void PendingNewMessageDropped(int limit);

    /// <summary>處理要求時發生非預期的失敗。</summary>
    void RequestFailed(Exception exception);
}
