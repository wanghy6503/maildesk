using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using MailDesk.Core.Ai.Mcp;

namespace MailDesk.Presentation.Ai.Access;

/// <summary>
/// 外部用戶端的設定協助的文字：Windows 的命令列與常見的 MCP 用戶端設定格式（<c>mcpServers</c>）的範例。兩者都不含權杖，
/// 只顯示讓使用者複製；MailDesk 不寫入任何第三方的設定檔。
/// </summary>
public static class McpClientSetupText
{
    /// <summary>設定範例中伺服器的名稱。</summary>
    public const string ServerName = "maildesk";

    /// <summary>
    /// 命令列：含空白的參數加上引號（引號前結尾的反斜線加倍，讓 Windows 的命令列剖析得到原本的路徑）。
    /// </summary>
    public static string CommandLine(McpClientSetup setup)
    {
        ArgumentNullException.ThrowIfNull(setup);
        return string.Join(' ', [Quote(setup.Executable), .. setup.Arguments.Select(Quote)]);
    }

    /// <summary>
    /// 設定範例：<c>{ "mcpServers": { "maildesk": { "command": 執行檔, "args": [參數] } } }</c>，縮排並以 <c>\n</c> 換行；
    /// 非 ASCII 的字元（例如中文的使用者名稱）原樣保留，路徑的反斜線依 JSON 跳脫。
    /// </summary>
    public static string ConfigJson(McpClientSetup setup)
    {
        ArgumentNullException.ThrowIfNull(setup);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("mcpServers");
            writer.WriteStartObject(ServerName);
            writer.WriteString("command", setup.Executable);
            writer.WriteStartArray("args");
            foreach (string argument in setup.Arguments)
            {
                writer.WriteStringValue(argument);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static string Quote(string argument)
    {
        if (argument.Length > 0 && !argument.Any(char.IsWhiteSpace) && !argument.Contains('"', StringComparison.Ordinal))
        {
            return argument;
        }

        int trailing = argument.Length - argument.TrimEnd('\\').Length;
        return "\"" + argument.Replace("\"", "\\\"", StringComparison.Ordinal) + new string('\\', trailing) + "\"";
    }
}
