using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MailDesk.Core.Accounts;
using MailDesk.Core.Ai.Mcp;
using MailDesk.Core.Settings;

namespace MailDesk.Infrastructure.Mcp;

/// <summary>
/// MCP 伺服器在設定檔中的區段：<c>{ "enabled": 布林, "port": 數字, "tokenSecret": 機密的參照 }</c>。
/// 權杖本身只在機密儲存，這裡只有它的參照；以自己的型別保存，設定檔的格式不隨 Core 的型別改變。
/// </summary>
internal sealed record McpServerSection
{
    public const string SectionName = "mcpServer";

    public bool Enabled { get; init; }

    public int Port { get; init; } = McpServerSettings.DefaultPort;

    /// <summary>權杖的機密參照；還沒有產生過權杖時為 <see langword="null"/>。</summary>
    public string? TokenSecret { get; init; }

    public McpServerSettings ToSettings() => new(Enabled, McpServerSettings.IsValidPort(Port) ? Port : McpServerSettings.DefaultPort);
}

/// <summary>權杖的產生與比較。</summary>
internal static class McpToken
{
    /// <summary>權杖的位元數。</summary>
    public const int Bits = 256;

    /// <summary>以密碼學安全的亂數產生 256 位元的權杖，寫成 64 個小寫十六進位字元。</summary>
    public static string Generate() => RandomNumberGenerator.GetHexString(Bits / 4, lowercase: true);

    /// <summary>
    /// 以固定時間比較：先各自取 SHA-256 再比較雜湊，耗時與兩者的內容和長度都無關，無法以回應時間逐字猜出權杖。
    /// </summary>
    public static bool Matches(string expected, string presented)
    {
        Span<byte> left = stackalloc byte[SHA256.HashSizeInBytes];
        Span<byte> right = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(Encoding.UTF8.GetBytes(expected), left);
        SHA256.HashData(Encoding.UTF8.GetBytes(presented), right);
        return CryptographicOperations.FixedTimeEquals(left, right);
    }
}

/// <summary>
/// MCP 權杖的機密參照：讓啟動時的機密清理不把權杖當成無主的機密刪除。讀取設定檔區段的原始 JSON，
/// 其中任何看得出來是機密參照的文字都算，所以即使區段被外部修改而無法還原，權杖也不會被刪除。
/// </summary>
public sealed class McpServerSecretSource : ISecretReferenceSource
{
    private readonly ISettingsStore _settings;

    public McpServerSecretSource(ISettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    public Task<IReadOnlySet<SecretId>> ListReferencedSecretsAsync(CancellationToken cancellationToken = default)
    {
        JsonElement section = _settings.Read<JsonElement>(McpServerSection.SectionName, default);
        var secrets = new HashSet<SecretId>();
        if (section.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in section.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.String && SecretId.TryParse(property.Value.GetString(), out SecretId id))
                {
                    secrets.Add(id);
                }
            }
        }

        return Task.FromResult<IReadOnlySet<SecretId>>(secrets);
    }
}
