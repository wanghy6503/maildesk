namespace MailDesk.Core.Integration;

/// <summary>MailDesk 在這位使用者的系統中作為郵件程式（<c>mailto:</c> 連結的處理程式）的狀態。</summary>
public enum DefaultMailProgramState
{
    /// <summary>沒有註冊（或註冊不完整）：系統的預設應用程式設定中選不到 MailDesk。</summary>
    NotRegistered,

    /// <summary>已註冊，但使用者在系統中選擇的 <c>mailto:</c> 處理程式不是 MailDesk。</summary>
    RegisteredNotDefault,

    /// <summary>已註冊，而且是使用者選擇的 <c>mailto:</c> 處理程式。</summary>
    Default,
}

/// <summary>預設郵件程式的現況。</summary>
/// <param name="State">註冊與預設的狀態。</param>
/// <param name="IsCurrentProfile">
/// 註冊開啟的是不是目前的設定檔。只有一組註冊，以最後按下「設為預設郵件程式」的設定檔為準；沒有註冊時為 <see langword="false"/>。
/// </param>
public sealed record DefaultMailProgramStatus(DefaultMailProgramState State, bool IsCurrentProfile);

/// <summary>
/// 預設郵件程式的註冊，由桌面程式實作（每位使用者的登錄）。改變系統的動作只在使用者明確操作時進行；
/// MailDesk 不改寫系統保護的使用者選擇，「設為預設」由使用者在系統設定中完成。只能在介面執行緒上呼叫。
/// </summary>
public interface IDefaultMailProgram
{
    /// <summary>讀取現況。登錄無法讀取時視為沒有註冊（失敗已記錄），不擲例外。</summary>
    DefaultMailProgramStatus GetStatus();

    /// <summary>
    /// 寫入註冊，指向目前的執行檔與設定檔（取代其他設定檔的註冊）。不會讓 MailDesk 成為預設：之後以 <see cref="OpenSystemSettings"/>
    /// 讓使用者在系統中選擇。
    /// </summary>
    /// <returns>寫入成功時為 <see langword="true"/>；登錄無法寫入時為 <see langword="false"/>（失敗已記錄，已寫入的部分保留，再按一次會重寫）。</returns>
    bool Register();

    /// <summary>刪除註冊的所有鍵與值；沒有註冊時不做任何事。</summary>
    /// <returns>刪除成功（或本來就沒有）時為 <see langword="true"/>；登錄無法寫入時為 <see langword="false"/>（失敗已記錄）。</returns>
    bool Unregister();

    /// <summary>開啟系統的預設應用程式設定，並指向 MailDesk 的項目。</summary>
    /// <returns>設定頁已交給系統開啟時為 <see langword="true"/>；無法開啟時為 <see langword="false"/>（失敗已記錄）。</returns>
    bool OpenSystemSettings();
}
