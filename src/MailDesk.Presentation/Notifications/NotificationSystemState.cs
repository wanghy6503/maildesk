namespace MailDesk.Presentation.Notifications;

/// <summary>
/// Windows 對 MailDesk 通知的現況，由外觀層實作：設定頁用它說明通知被關閉，並提供開啟系統設定的入口。
/// </summary>
/// <remarks>只能在介面執行緒上呼叫。</remarks>
public interface INotificationSystemState
{
    /// <summary>
    /// Windows 目前允許 MailDesk 顯示通知。使用者在系統設定中關閉、或群組原則關閉時為 <see langword="false"/>。
    /// 無法判斷時為 <see langword="true"/>（不把不確定當成錯誤）。
    /// </summary>
    bool AreNotificationsAllowed { get; }

    /// <summary>開啟 Windows 的通知設定。</summary>
    /// <returns>開啟成功時為 <see langword="true"/>；系統沒有處理這個要求時為 <see langword="false"/>。</returns>
    bool OpenSystemSettings();
}
