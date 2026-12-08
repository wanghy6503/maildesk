namespace MailDesk.Desktop.Integration;

/// <summary>
/// 這位使用者的登錄（<c>HKEY_CURRENT_USER</c>），所有路徑都相對於建立時指定的根位置。產品的根位置就是 <c>HKEY_CURRENT_USER</c>；
/// 測試指向 <c>HKEY_CURRENT_USER\Software\MailDesk.Tests\&lt;隨機識別&gt;</c>，讀寫同樣的相對路徑而不碰使用者真正的註冊。
/// 預設郵件程式、開機啟動與通知的應用程式識別都經由它讀寫。
/// </summary>
/// <remarks>
/// 路徑以反斜線分隔、不得為空白（不能對根位置本身刪除或寫入）。值名稱為 <see langword="null"/> 時是鍵的預設值。
/// 寫入與刪除在登錄無法存取時擲出 <see cref="UnauthorizedAccessException"/>、<see cref="System.Security.SecurityException"/> 或
/// <see cref="System.IO.IOException"/>；讀取不存在的鍵或值不是錯誤。
/// </remarks>
public interface IUserRegistry
{
    /// <summary>鍵是否存在。</summary>
    bool KeyExists(string path);

    /// <summary>建立鍵（連同不存在的上層鍵）；已存在時不做任何事。</summary>
    void CreateKey(string path);

    /// <summary>讀取字串值；鍵或值不存在，或值不是字串時為 <see langword="null"/>。環境變數不展開。</summary>
    string? GetString(string path, string? name);

    /// <summary>
    /// 讀取二進位值；鍵或值不存在，或值不是二進位時為 <see langword="null"/>。
    /// Windows 以二進位值記錄開機啟動項目是否被使用者停用，MailDesk 只讀取它。
    /// </summary>
    IReadOnlyList<byte>? GetBinary(string path, string? name);

    /// <summary>寫入字串值（<c>REG_SZ</c>），需要時建立鍵。</summary>
    void SetString(string path, string? name, string value);

    /// <summary>鍵中所有值的名稱（預設值是空字串）；鍵不存在時是空的清單。</summary>
    IReadOnlyList<string> GetValueNames(string path);

    /// <summary>鍵中所有子鍵的名稱（只有一層）；鍵不存在時是空的清單，也不建立它。</summary>
    IReadOnlyList<string> GetSubKeyNames(string path);

    /// <summary>刪除一個值；鍵或值不存在時不做任何事。</summary>
    void DeleteValue(string path, string name);

    /// <summary>刪除鍵與它所有的子鍵；不存在時不做任何事。</summary>
    void DeleteTree(string path);
}
