namespace MailDesk.Infrastructure.Profiles;

/// <summary>
/// 設定檔目錄的配置。一個設定檔目錄容納單一使用者的全部本機資料，
/// 測試與開發只要換一個根目錄就與真實資料完全隔離。
/// </summary>
public sealed class ProfileLayout
{
    private ProfileLayout(string root)
    {
        Root = root;
    }

    /// <summary>未指定設定檔目錄時使用的位置：郵件快取量大且只對本機有意義，因此放在不漫遊的本機應用程式資料夾。</summary>
    public static string DefaultRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MailDesk");

    /// <summary>正規化後的絕對路徑，結尾不含分隔字元，可直接作為識別同一個設定檔的鍵。</summary>
    public string Root { get; }

    public string LogsDirectory => Path.Combine(Root, "logs");

    /// <summary>使用者偏好與各功能設定的檔案，位於設定檔目錄的根。</summary>
    public string SettingsFile => Path.Combine(Root, "settings.json");

    /// <summary>網頁區的瀏覽器使用者資料資料夾；瀏覽器自己建立，不預先產生。</summary>
    public string WebViewDirectory => Path.Combine(Root, "webview");

    /// <summary>郵件資料庫；WAL 模式另有同名加上 <c>-wal</c>、<c>-shm</c> 的檔案。</summary>
    public string DatabaseFile => Path.Combine(Root, "mail.db");

    /// <summary>以內容雜湊定址的郵件內容與附件；使用時才建立。</summary>
    public string ContentDirectory => Path.Combine(Root, "content");

    /// <summary>逐項加密的機密，一個機密一個檔案；與資料庫分開，備份資料庫時不會帶出機密。使用時才建立。</summary>
    public string SecretsDirectory => Path.Combine(Root, "secrets");

    /// <summary>schema 移轉之前的資料庫備份；使用時才建立。</summary>
    public string BackupsDirectory => Path.Combine(Root, "backups");

    /// <summary>
    /// 由使用者指定的目錄（可為相對路徑）或預設位置決定設定檔配置。
    /// </summary>
    /// <exception cref="ArgumentException">路徑含有檔案系統不接受的字元。</exception>
    public static ProfileLayout Resolve(string? requestedRoot)
    {
        string root = string.IsNullOrWhiteSpace(requestedRoot) ? DefaultRoot : requestedRoot;
        return new ProfileLayout(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)));
    }

    public void EnsureCreated()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(LogsDirectory);
    }
}
