using System.Text.Json;
using System.Text.Json.Nodes;
using MailDesk.Core.Accounts;
using MailDesk.Core.Ai.Mcp;

namespace MailDesk.Infrastructure.Mcp;

/// <summary>標準輸入輸出模式找到的端點狀態。</summary>
public enum McpEndpointAvailability
{
    /// <summary>設定為啟用，權杖讀得到；端點與權杖在結果中。執行中的 MailDesk 是否真的在監聽，要連線才知道。</summary>
    Available,

    /// <summary>設定檔不存在、讀不到，或 MCP 伺服器沒有啟用。</summary>
    NotEnabled,

    /// <summary>MCP 伺服器已啟用，但權杖無法從機密儲存讀取（例如另一位 Windows 使用者）。</summary>
    TokenUnavailable,
}

/// <summary>端點的查詢結果。<see cref="object.ToString"/> 不含權杖。</summary>
public sealed class McpEndpointLookup
{
    private McpEndpointLookup(McpEndpointAvailability availability, Uri? endpoint, string? token)
    {
        Availability = availability;
        Endpoint = endpoint;
        Token = token;
    }

    public static McpEndpointLookup NotEnabled { get; } = new(McpEndpointAvailability.NotEnabled, null, null);

    public static McpEndpointLookup TokenUnavailable { get; } = new(McpEndpointAvailability.TokenUnavailable, null, null);

    public McpEndpointAvailability Availability { get; }

    /// <summary><see cref="McpEndpointAvailability.Available"/> 時的端點。</summary>
    public Uri? Endpoint { get; }

    /// <summary><see cref="McpEndpointAvailability.Available"/> 時的權杖；只放進請求的 <c>Authorization</c> 標頭，不寫入任何輸出或日誌。</summary>
    public string? Token { get; }

    public static McpEndpointLookup Available(Uri endpoint, string token)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentException.ThrowIfNullOrEmpty(token);
        return new McpEndpointLookup(McpEndpointAvailability.Available, endpoint, token);
    }

    public override string ToString() => Availability.ToString();
}

/// <summary>標準輸入輸出模式取得執行中的 MailDesk 的端點與權杖。</summary>
public interface IMcpEndpointSource
{
    /// <summary>讀取目前的端點；每次都重新讀取，所以連接埠改變或權杖重新產生之後讀到的是新的值。不擲出例外。</summary>
    McpEndpointLookup Read();
}

/// <summary>
/// 從設定檔目錄讀取端點：設定檔的 <c>mcpServer</c> 區段（是否啟用、連接埠、權杖的參照）與機密儲存中的權杖（同一位 Windows 使用者才解得開）。
/// 只讀取，不建立、修改或改名任何檔案；設定檔正被 MailDesk 取代時短暫重試。
/// </summary>
public sealed class McpProfileEndpointSource : IMcpEndpointSource
{
    private static readonly TimeSpan[] RetryDelays = [TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200)];

    private static readonly JsonSerializerOptions SerializerOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly string _settingsFile;
    private readonly ISecretStore _secrets;

    /// <param name="settingsFile">設定檔目錄中的 <c>settings.json</c>。</param>
    /// <param name="secrets">同一個設定檔目錄的機密儲存（只呼叫讀取）。</param>
    public McpProfileEndpointSource(string settingsFile, ISecretStore secrets)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsFile);
        ArgumentNullException.ThrowIfNull(secrets);
        _settingsFile = settingsFile;
        _secrets = secrets;
    }

    public McpEndpointLookup Read()
    {
        McpServerSection? section = ReadSection();
        if (section is not { Enabled: true } || !McpServerSettings.IsValidPort(section.Port))
        {
            return McpEndpointLookup.NotEnabled;
        }

        return SecretId.TryParse(section.TokenSecret, out SecretId id) && ReadSecret(id) is SecretFound found
            ? McpEndpointLookup.Available(McpEndpoints.For(section.Port), found.Value)
            : McpEndpointLookup.TokenUnavailable;
    }

    private SecretReadResult ReadSecret(SecretId id)
    {
        try
        {
            return _secrets.Read(id);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return SecretUndecryptable.Instance;
        }
    }

    private McpServerSection? ReadSection()
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                // 允許 MailDesk 同時以改名取代設定檔
                using var stream = new FileStream(_settingsFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return JsonNode.Parse(stream) is JsonObject { } root
                    && root["sections"] is JsonObject sections
                    && sections[McpServerSection.SectionName] is JsonObject section
                    ? section.Deserialize<McpServerSection>(SerializerOptions)
                    : null;
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException or JsonException)
            {
                return null;
            }
            catch (IOException) when (attempt < RetryDelays.Length)
            {
                Thread.Sleep(RetryDelays[attempt]);
            }
            catch (IOException)
            {
                return null;
            }
        }
    }
}
