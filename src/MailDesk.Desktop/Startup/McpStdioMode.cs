using System.IO;
using MailDesk.Infrastructure.Mcp;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Secrets;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Desktop.Startup;

/// <summary>
/// MCP 的標準輸入輸出模式（<c>--mcp-stdio</c>）：外部代理以子程序啟動，標準輸入輸出的 JSON-RPC 轉送到同一個設定檔中執行中的 MailDesk。
/// 不建立任何視窗、不取得單一執行個體的鎖、不建立設定檔目錄或日誌、不開啟郵件資料庫；只讀取設定檔與機密儲存中的權杖（同一位 Windows 使用者）。
/// 標準輸出只寫協定的內容，診斷寫到標準錯誤。
/// </summary>
internal static class McpStdioMode
{
    /// <returns>
    /// 用戶端關閉標準輸入而正常結束時是 <see cref="ExitCodes.Success"/>；MailDesk 沒有執行、MCP 沒有啟用或權杖讀不到
    /// （已經以 JSON-RPC 錯誤說明）或發生非預期的錯誤時是 <see cref="ExitCodes.UnhandledError"/>。
    /// </returns>
    public static int Run(ProfileLayout profile)
    {
        try
        {
            var secrets = new DpapiSecretStore(profile, NullLogger<DpapiSecretStore>.Instance);
            using var bridge = new McpStdioBridge(new McpProfileEndpointSource(profile.SettingsFile, secrets), Console.Error);
            using Stream input = Console.OpenStandardInput();
            using Stream output = Console.OpenStandardOutput();

            // 在執行緒集區上執行：進入點的執行緒是 STA，不在它上面等待非同步的轉送
            McpStdioOutcome outcome = Task.Run(() => bridge.RunAsync(input, output, CancellationToken.None)).GetAwaiter().GetResult();
            return outcome == McpStdioOutcome.Completed ? ExitCodes.Success : ExitCodes.UnhandledError;
        }
#pragma warning disable CA1031 // 這個模式沒有視窗與日誌：任何失敗只以標準錯誤與結束代碼說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Console.Error.WriteLine("MailDesk MCP: the stdio mode stopped unexpectedly: " + exception.GetType().Name);
            return ExitCodes.UnhandledError;
        }
    }
}
