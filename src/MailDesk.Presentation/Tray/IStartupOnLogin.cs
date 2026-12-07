namespace MailDesk.Presentation.Tray;

/// <summary>MailDesk 在這位使用者登入時自動啟動的狀態。</summary>
public enum StartupOnLoginState
{
    /// <summary>沒有登錄開機啟動的項目。預設狀態。</summary>
    Off,

    /// <summary>已登錄，登入時會啟動 MailDesk。</summary>
    On,

    /// <summary>已登錄，但使用者在工作管理員或系統設定中停用了這個項目；MailDesk 不自行改寫這個停用狀態。</summary>
    DisabledInWindows,
}

/// <summary>
/// 開機啟動的登錄，由桌面程式實作（每位使用者的登錄）。預設關閉，只有使用者在設定中心勾選才開啟；
/// 開啟時啟動的 MailDesk 不顯示主視窗，只顯示系統匣圖示。只能在介面執行緒上呼叫。
/// </summary>
public interface IStartupOnLogin
{
    /// <summary>讀取目前的狀態。登錄無法讀取時視為關閉（失敗已記錄），不擲例外。</summary>
    StartupOnLoginState GetState();

    /// <summary>登錄開機啟動，指向目前的執行檔與設定檔。已經登錄時改寫為目前的執行檔。</summary>
    /// <returns>寫入成功時為 <see langword="true"/>；登錄無法寫入時為 <see langword="false"/>（失敗已記錄）。</returns>
    bool Enable();

    /// <summary>刪除開機啟動的項目；沒有登錄時不做任何事。</summary>
    /// <returns>刪除成功（或本來就沒有）時為 <see langword="true"/>；登錄無法寫入時為 <see langword="false"/>（失敗已記錄）。</returns>
    bool Disable();
}
