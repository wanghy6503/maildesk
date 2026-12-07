namespace MailDesk.Core.Ai.Mcp;

/// <summary>MCP 伺服器的設定：是否啟用與監聽的連接埠。預設關閉。</summary>
/// <param name="Enabled">啟用時只在 <c>http://127.0.0.1:&lt;連接埠&gt;/mcp</c> 監聽；關閉時沒有任何連接埠在監聽。</param>
/// <param name="Port">連接埠，<see cref="MinPort"/> 到 <see cref="MaxPort"/>。</param>
public sealed record McpServerSettings(bool Enabled, int Port)
{
    /// <summary>預設的連接埠。</summary>
    public const int DefaultPort = 2588;

    /// <summary>可以設定的最小連接埠；更小的是系統服務慣用的連接埠。</summary>
    public const int MinPort = 1024;

    /// <summary>可以設定的最大連接埠。</summary>
    public const int MaxPort = 65535;

    /// <summary>預設：關閉、<see cref="DefaultPort"/>。</summary>
    public static McpServerSettings Default { get; } = new(false, DefaultPort);

    /// <summary>連接埠在可以設定的範圍內。</summary>
    public static bool IsValidPort(int port) => port is >= MinPort and <= MaxPort;
}

/// <summary>MCP 伺服器的執行狀態。</summary>
public enum McpServerState
{
    /// <summary>沒有啟用，沒有任何連接埠在監聽。</summary>
    Stopped,

    /// <summary>已啟用，正在開始監聽。</summary>
    Starting,

    /// <summary>正在監聽並接受工作階段。</summary>
    Running,

    /// <summary>已啟用但無法開始監聽；原因在 <see cref="McpServerStatus.Failure"/>。修正之後以 <see cref="IMcpServerControl.ApplyAsync"/> 再試。</summary>
    Failed,
}

/// <summary>MCP 伺服器無法開始監聽的原因。</summary>
public enum McpServerFailure
{
    /// <summary>連接埠已被其他程式使用。</summary>
    PortInUse,

    /// <summary>作業系統不允許使用這個連接埠（例如被保留給其他用途）。</summary>
    PortUnavailable,

    /// <summary>權杖無法從機密儲存讀取（例如設定檔由另一位 Windows 使用者建立）；重新產生權杖之後可以啟動。</summary>
    TokenUnavailable,

    /// <summary>設定檔由備份還原，權杖是機密而不在備份中；重新產生權杖之後可以啟動。</summary>
    TokenNotRestored,

    /// <summary>其他非預期的錯誤；細節在日誌。</summary>
    Unexpected,
}

/// <summary>MCP 伺服器目前的狀態。</summary>
/// <param name="State">執行狀態。</param>
/// <param name="Port">設定的連接埠（執行中時就是監聽的連接埠）。</param>
/// <param name="Failure"><see cref="McpServerState.Failed"/> 時的原因；其他狀態為 <see langword="null"/>。</param>
/// <param name="Sessions">目前的工作階段數（最多 <see cref="IMcpServerControl.MaxSessions"/>）；沒有執行時是 0。</param>
public sealed record McpServerStatus(McpServerState State, int Port, McpServerFailure? Failure, int Sessions)
{
    /// <summary>執行中時的端點（<c>http://127.0.0.1:&lt;連接埠&gt;/mcp</c>）；其他狀態為 <see langword="null"/>。</summary>
    public Uri? Endpoint => State == McpServerState.Running ? McpEndpoints.For(Port) : null;
}

/// <summary>MCP 端點的位址。</summary>
public static class McpEndpoints
{
    /// <summary>端點的路徑。</summary>
    public const string Path = "/mcp";

    /// <summary>連接埠上的端點：<c>http://127.0.0.1:&lt;連接埠&gt;/mcp</c>。</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="port"/> 不是 1 到 65535。</exception>
    public static Uri For(int port)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, McpServerSettings.MaxPort);
        return new Uri($"http://127.0.0.1:{port}{Path}");
    }
}

/// <summary>
/// 外部用戶端的設定協助：以標準輸入輸出模式啟動 MailDesk 的命令。命令不含權杖——標準輸入輸出模式自己從設定檔與機密儲存讀取，
/// 所以外部用戶端的設定檔不需要權杖。MailDesk 不寫入任何第三方的設定檔，只顯示讓使用者自行複製。
/// </summary>
/// <param name="Executable">MailDesk 執行檔的完整路徑。</param>
/// <param name="Arguments">參數：<c>--mcp-stdio</c>、<c>--profile</c> 與目前設定檔目錄的完整路徑。</param>
public sealed record McpClientSetup(string Executable, IReadOnlyList<string> Arguments);

/// <summary>
/// MCP 伺服器的控制：設定、執行狀態與權杖。伺服器以 Streamable HTTP 只在回送位址上提供 <see cref="McpEndpoints.Path"/>，
/// 每個請求都要帶權杖；工具就是信箱工具（以 MCP 用戶端的授權），整理以上只建立待使用者確認的提案。
/// </summary>
/// <remarks>
/// <para>
/// 伺服器在背景執行緒上執行，不使用介面執行緒；應用程式結束或停用時停止並結束所有工作階段。可以從任何執行緒呼叫這個介面。
/// </para>
/// <para>
/// 權杖是 256 位元的亂數，只存在機密儲存（設定檔只保存它的參照），以固定時間比較；重新產生之後舊的權杖立即失效。
/// </para>
/// </remarks>
public interface IMcpServerControl
{
    /// <summary>同時最多的工作階段數；超過時新的工作階段被拒絕。</summary>
    const int MaxSessions = 4;

    /// <summary>目前保存的設定。</summary>
    McpServerSettings Settings { get; }

    /// <summary>目前的狀態。</summary>
    McpServerStatus Status { get; }

    /// <summary><see cref="Status"/> 改變之後引發（啟動、停止、失敗、工作階段數改變）；在任何執行緒上引發，處理常式必須立即返回。</summary>
    event EventHandler? StatusChanged;

    /// <summary>
    /// 保存設定並使伺服器符合它：關閉時停止並結束所有工作階段；啟用時開始監聽（連接埠改變時先停止再以新的連接埠開始，已執行中且相同時不變）。
    /// 完成時 <see cref="Status"/> 已經反映結果；無法監聽不擲出例外，以 <see cref="McpServerState.Failed"/> 與原因表示。
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">連接埠不在 <see cref="McpServerSettings.MinPort"/> 到 <see cref="McpServerSettings.MaxPort"/> 之間。</exception>
    /// <exception cref="Exception">設定無法保存時擲出保存的例外（例如 <see cref="IOException"/>）；設定與伺服器都維持原狀。</exception>
    Task ApplyAsync(McpServerSettings settings, CancellationToken cancellationToken);

    /// <summary>
    /// 目前的權杖；還沒有權杖時產生一個並保存到機密儲存。權杖無法從機密儲存讀取時為 <see langword="null"/>（以 <see cref="RegenerateToken"/> 取代）。
    /// </summary>
    /// <exception cref="Exception">新的權杖或它的參照無法保存時擲出保存的例外（例如 <see cref="IOException"/>）。</exception>
    string? GetToken();

    /// <summary>
    /// 產生新的權杖並取代舊的；舊的權杖立即失效，以它連線的用戶端下一個請求就被拒絕（標準輸入輸出模式會自動讀取新的權杖）。
    /// 伺服器因權杖無法讀取而失敗時，再以 <see cref="ApplyAsync"/> 啟動。
    /// </summary>
    /// <returns>新的權杖。</returns>
    /// <exception cref="Exception">新的權杖無法保存時擲出保存的例外（例如 <see cref="IOException"/>）；舊的權杖不變。</exception>
    string RegenerateToken();

    /// <summary>外部用戶端以標準輸入輸出模式啟動 MailDesk 的命令（含目前設定檔的路徑，不含權杖）。</summary>
    McpClientSetup GetClientSetup();
}
