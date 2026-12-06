namespace MailDesk.Presentation.Startup;

/// <summary>啟動時可指定的外觀模式。</summary>
public enum AppThemeMode
{
    /// <summary>跟隨作業系統的淺色或深色設定。</summary>
    System,
    Light,
    Dark,

    /// <summary>強制使用高對比的色彩，顏色取自系統目前的系統色。</summary>
    HighContrast,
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

    /// <summary>以內建的範例資料啟動，不讀寫任何郵件資料；用於展示、截圖與端對端測試。</summary>
    public bool SampleData { get; init; }

    /// <summary>
    /// 介面文字改用假語系：每段文字加上標記、母音加上變音符號並加長。
    /// 只供開發與測試使用，讓截圖一眼看出沒有經過資源檔的文字，以及版面是否容得下較長的翻譯。
    /// </summary>
    public bool PseudoLocalization { get; init; }

    /// <summary>
    /// 由自動化流程執行：不顯示任何等待使用者回應的視窗，只以結束代碼、標準錯誤與日誌表達結果，
    /// 否則一個錯誤對話方塊就會讓無人看管的測試卡住直到逾時。
    /// </summary>
    public bool Unattended { get; init; }

    /// <summary>
    /// MCP 的標準輸入輸出模式：外部代理以子程序啟動，把標準輸入輸出的 JSON-RPC 轉送到同一個設定檔中執行中的 MailDesk。
    /// 在單一執行個體的檢查之前分流，不建立任何視窗、不取得單一執行個體的鎖、不開啟郵件資料庫；只有 <see cref="ProfileDirectory"/> 有作用。
    /// </summary>
    public bool McpStdio { get; init; }
}

/// <summary>命令列解析結果。有任何錯誤時應用程式不應啟動，以免自動化流程在錯誤的設定檔上執行。</summary>
public sealed record StartupOptionsParseResult(StartupOptions Options, IReadOnlyList<string> Errors)
{
    public bool IsValid => Errors.Count == 0;
}
