namespace MailDesk.Presentation.Startup;

/// <summary>啟動時可指定的外觀模式。</summary>
public enum AppThemeMode
{
    /// <summary>跟隨作業系統的淺色或深色設定。</summary>
    System,
    Light,
    Dark,
}

/// <summary>
/// 由命令列決定、只影響本次執行的啟動選項。未指定的項目為 <see langword="null"/>，由已保存的偏好或預設值決定。
/// </summary>
public sealed record StartupOptions
{
    /// <summary>設定檔目錄；指定後所有本機資料都讀寫在這個目錄，用於測試與開發時隔離真實資料。</summary>
    public string? ProfileDirectory { get; init; }

    /// <summary>本次執行的外觀模式；不會改變已保存的偏好，用於自動化截圖。</summary>
    public AppThemeMode? Theme { get; init; }
}

/// <summary>命令列解析結果。有任何錯誤時應用程式不應啟動，以免自動化流程在錯誤的設定檔上執行。</summary>
public sealed record StartupOptionsParseResult(StartupOptions Options, IReadOnlyList<string> Errors)
{
    public bool IsValid => Errors.Count == 0;
}
