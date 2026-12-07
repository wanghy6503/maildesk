namespace MailDesk.Core.Diagnostics;

/// <summary>診斷匯出的 ZIP 中的一個部分，依寫入的順序排列。</summary>
public enum DiagnosticsExportPart
{
    /// <summary>環境：作業系統、.NET、瀏覽器元件與 MailDesk 的版本、螢幕數量與每個螢幕的 DPI、介面語言。</summary>
    Environment,

    /// <summary>最近一次的健康檢查結果（沒有時當場做一次不耗時的檢查）。</summary>
    HealthCheck,

    /// <summary>最近 7 天的日誌，再遮罩一次。</summary>
    Logs,

    /// <summary>設定檔：位址與網域的清單以數量代替，機密的參照、網址與提示詞遮罩，其他值照原樣。</summary>
    Settings,

    /// <summary>資料庫的統計：每個帳號的郵件數與資料夾數、操作日誌與待寄各狀態的數量、移轉版本。</summary>
    DatabaseStatistics,
}

/// <summary>匯出前列出將包含的內容。</summary>
/// <param name="Parts">將寫入的部分，依寫入的順序；不存在的部分（例如還沒有設定檔）不列出。</param>
/// <param name="LogFiles">將包含的日誌檔數。</param>
public sealed record DiagnosticsExportPlan(IReadOnlyList<DiagnosticsExportPart> Parts, int LogFiles);

/// <summary>完成的診斷匯出。</summary>
/// <param name="FilePath">ZIP 檔的完整路徑。</param>
/// <param name="FileBytes">ZIP 檔的大小。</param>
public sealed record DiagnosticsExportResult(string FilePath, long FileBytes);

/// <summary>
/// 診斷匯出：一個 ZIP 檔，存到使用者選擇的位置。不包含機密與權杖、郵件的內容、主旨、位址、檔名、提示詞與模型的回應。
/// </summary>
public interface IDiagnosticsExportService
{
    /// <summary>預設的檔名，例如 <c>MailDesk-diagnostics-20261207-1530.zip</c>（當地時間）。</summary>
    string SuggestFileName();

    /// <summary>列出將包含的內容；只讀取目錄，不讀取檔案的內容。</summary>
    Task<DiagnosticsExportPlan> PlanAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 寫出 ZIP 檔：先寫到目的地旁的暫存檔，完成後才換成 <paramref name="destinationPath"/>（已存在時取代）；失敗或取消時刪除暫存檔，
    /// 目的地維持原狀。
    /// </summary>
    /// <exception cref="IOException">無法寫入目的地。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有寫入目的地的權限。</exception>
    /// <exception cref="OperationCanceledException">被取消。</exception>
    Task<DiagnosticsExportResult> ExportAsync(string destinationPath, CancellationToken cancellationToken = default);
}

/// <summary>一個螢幕。</summary>
/// <param name="DpiX">水平 DPI（96 是 100% 縮放）；無法取得時為 0。</param>
/// <param name="DpiY">垂直 DPI；無法取得時為 0。</param>
public sealed record DiagnosticsScreen(int DpiX, int DpiY);

/// <summary>診斷匯出的環境資訊；只有版本與設定，沒有使用者名稱、電腦名稱或路徑。</summary>
/// <param name="OperatingSystem">作業系統的描述與版本。</param>
/// <param name="DotNet">.NET 執行階段的描述。</param>
/// <param name="BrowserRuntime">WebView2 執行階段的版本；沒有安裝時為 <see langword="null"/>。</param>
/// <param name="Application">MailDesk 的版本。</param>
/// <param name="Screens">目前連接的螢幕。</param>
/// <param name="InterfaceLanguage">介面語言的文化名稱，例如 <c>zh-TW</c>。</param>
public sealed record DiagnosticsEnvironment(
    string OperatingSystem,
    string DotNet,
    string? BrowserRuntime,
    string Application,
    IReadOnlyList<DiagnosticsScreen> Screens,
    string InterfaceLanguage);

/// <summary>取得診斷匯出的環境資訊，由桌面程式實作（螢幕與瀏覽器元件只有桌面程式知道）。</summary>
public interface IDiagnosticsEnvironmentSource
{
    /// <summary>讀取目前的環境；可以在任何執行緒上呼叫。</summary>
    DiagnosticsEnvironment Capture();
}
