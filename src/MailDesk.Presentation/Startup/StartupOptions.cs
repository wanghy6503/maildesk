using MailDesk.Core.Compose;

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

    /// <summary>開啟一封新信。與 <see cref="MailtoUri"/>、<see cref="MessageFile"/> 互斥。</summary>
    public bool Compose { get; init; }

    /// <summary>
    /// 啟動時不顯示主視窗，只顯示系統匣圖示（開機啟動使用）。只對第一個執行個體有作用；轉送給既有的執行個體時忽略。
    /// </summary>
    public bool Background { get; init; }

    /// <summary>
    /// 移除 MailDesk 在這位使用者的系統中所做的註冊後結束：不開啟視窗、不取得單一執行個體、不建立設定檔目錄。
    /// 只能與 <see cref="ProfileDirectory"/> 及 <see cref="Unattended"/>（解除安裝程式在背景執行時不顯示錯誤視窗）同時指定。
    /// </summary>
    public bool Unregister { get; init; }

    /// <summary>
    /// 應用程式自己重新啟動時，舊程序的識別碼：新的程序等它結束之後才取得單一執行個體。未指定時為 <see langword="null"/>。
    /// </summary>
    public int? RestartAfterProcessId { get; init; }

    /// <summary>位置參數中的 <c>mailto:</c> 網址原文（去掉前後空白）；轉送給既有的執行個體時原樣傳遞。</summary>
    public string? MailtoUri { get; init; }

    /// <summary>由 <see cref="MailtoUri"/> 解析出的收件者、主旨與內文；其他參數（附件、寄件者等）已被忽略。</summary>
    public MailtoMessage? Mailto { get; init; }

    /// <summary>位置參數中的 <c>.eml</c> 檔案，已轉為絕對路徑；解析時不讀取檔案，存在與否在開啟時才知道。</summary>
    public string? MessageFile { get; init; }
}

/// <summary>啟動參數錯誤的種類；記錄轉送參數的問題時只記錄種類，不記錄參數的內容。</summary>
public enum StartupArgumentError
{
    /// <summary>無法辨識的選項，或不是 <c>mailto:</c> 網址也不是 <c>.eml</c> 檔案的位置參數。</summary>
    UnknownArgument,

    /// <summary>有值的選項缺少值，或值是空白。</summary>
    MissingValue,

    /// <summary>沒有值的旗標以 <c>--name=value</c> 帶了值。</summary>
    UnexpectedValue,

    /// <summary><c>--theme</c> 的值不是已知的外觀模式。</summary>
    InvalidTheme,

    /// <summary><c>--restart-after</c> 的值不是正整數的程序識別碼。</summary>
    InvalidProcessId,

    /// <summary><c>.eml</c> 檔案的路徑含有檔案系統不接受的字元。</summary>
    InvalidFilePath,

    /// <summary>位置參數超過一個。</summary>
    TooManyPositionalArguments,

    /// <summary><c>--compose</c>、<c>mailto:</c> 網址與檔案路徑同時指定了兩個以上。</summary>
    ConflictingActions,

    /// <summary><c>--unregister</c> 與 <c>--profile</c>、<c>--unattended</c> 以外的參數同時指定。</summary>
    UnregisterWithOtherArguments,

    /// <summary>
    /// <c>mailto:</c> 網址之後還有參數。登錄的命令列把網址放在最後，網址之後的參數只可能是網址夾帶的（啟動網址的程式沒有跳脫引號）。
    /// </summary>
    ArgumentAfterMailtoLink,
}

/// <summary>命令列解析結果。有任何錯誤時應用程式不應啟動，以免自動化流程在錯誤的設定檔上執行。</summary>
public sealed record StartupOptionsParseResult(StartupOptions Options, IReadOnlyList<string> Errors)
{
    public bool IsValid => Errors.Count == 0;

    /// <summary>每個錯誤的種類，與 <see cref="Errors"/> 的順序相同。</summary>
    public IReadOnlyList<StartupArgumentError> ErrorKinds { get; init; } = [];
}
