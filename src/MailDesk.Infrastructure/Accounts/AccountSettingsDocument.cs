using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MailDesk.Core.Accounts;

namespace MailDesk.Infrastructure.Accounts;

/// <summary>
/// 帳號連線設定在 <c>account.settings</c> 欄位中的 JSON：
/// <c>{ "version": 1, "incoming": 伺服器, "outgoing": 伺服器 }</c>，伺服器是
/// <c>{ "host", "port", "security", "userName", "authentication", "secret" }</c>，列舉以成員名稱保存。
/// </summary>
/// <remarks>
/// 讀取是嚴格的：缺少欄位、型別不符、不認得的列舉名稱或不合法的機密參照，都使整份設定成為無法解讀，
/// 而不是像介面偏好那樣退回預設值。連線設定退回預設值會悄悄改變連線的方式，
/// 例如把加密方式退回成不加密、把驗證方式換成另一種機密，因此一律交給使用者重新設定。
/// </remarks>
internal static partial class AccountSettingsDocument
{
    /// <summary>目前寫入的版本。格式改變時遞增，並在讀取時把較舊的版本升級到目前的版本。</summary>
    public const int CurrentVersion = 1;

    private const string VersionProperty = "version";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    public static string Serialize(AccountConnectionSettings settings) =>
        JsonSerializer.Serialize(new Document(CurrentVersion, ToDocument(settings.Incoming), ToDocument(settings.Outgoing)), SerializerOptions);

    /// <summary>解讀設定。</summary>
    /// <param name="json">欄位的內容。</param>
    /// <param name="failurePath">無法解讀時，出問題的 JSON 位置（只有位置，不含任何值），供日誌使用。</param>
    public static AccountSettingsReadResult Parse(string json, out string? failurePath)
    {
        failurePath = null;
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException exception)
        {
            failurePath = exception.Path ?? "$";
            return AccountSettingsReadResult.Unavailable(AccountSettingsStatus.Unreadable);
        }

        if (root is not JsonObject document)
        {
            failurePath = "$";
            return AccountSettingsReadResult.Unavailable(AccountSettingsStatus.Unreadable);
        }

        // 帳號列建立時的預設內容是空物件：帳號存在，但還沒有寫入過連線設定
        if (document.Count == 0)
        {
            return AccountSettingsReadResult.Unavailable(AccountSettingsStatus.NotConfigured);
        }

        if (document[VersionProperty] is not JsonValue versionValue || !versionValue.TryGetValue(out int version) || version < 1)
        {
            failurePath = "$." + VersionProperty;
            return AccountSettingsReadResult.Unavailable(AccountSettingsStatus.Unreadable);
        }

        if (version > CurrentVersion)
        {
            return AccountSettingsReadResult.Unavailable(AccountSettingsStatus.NewerVersion);
        }

        Document parsed;
        try
        {
            parsed = document.Deserialize<Document>(SerializerOptions)!;
        }
        catch (JsonException exception)
        {
            failurePath = exception.Path ?? "$";
            return AccountSettingsReadResult.Unavailable(AccountSettingsStatus.Unreadable);
        }

        ServerSettings? incoming = ToSettings(parsed.Incoming);
        ServerSettings? outgoing = ToSettings(parsed.Outgoing);
        if (incoming is null || outgoing is null)
        {
            failurePath = incoming is null ? "$.incoming" : "$.outgoing";
            return AccountSettingsReadResult.Unavailable(AccountSettingsStatus.Unreadable);
        }

        return AccountSettingsReadResult.Loaded(new AccountConnectionSettings(incoming, outgoing));
    }

    /// <summary>
    /// 從無法解讀的內容中找出看起來是機密參照的字串值。用於移除帳號時清除機密：
    /// 這個版本看不懂的設定（損毀或由較新版本寫入）仍可能參照機密，留下它們違反「移除帳號時刪除它的機密」。
    /// 誤判的代價只是刪除一個恰好同名、實際上不存在的檔案。
    /// </summary>
    public static IEnumerable<SecretId> FindSecretReferences(string json)
    {
        foreach (Match match in QuotedSecretId().Matches(json))
        {
            if (SecretId.TryParse(match.Groups[1].Value, out SecretId id))
            {
                yield return id;
            }
        }
    }

    private static Server ToDocument(ServerSettings settings) =>
        new(settings.Host, settings.Port, settings.Security.ToString(), settings.UserName, settings.Authentication.ToString(), settings.Secret.Value);

    private static ServerSettings? ToSettings(Server server)
    {
        if (!TryParseName(server.Security, out ConnectionSecurity security)
            || !TryParseName(server.Authentication, out AuthenticationMethod authentication)
            || !SecretId.TryParse(server.Secret, out SecretId secret))
        {
            return null;
        }

        try
        {
            return new ServerSettings(server.Host, server.Port, security, server.UserName, authentication, secret);
        }
        catch (ArgumentException)
        {
            // 主機或使用者名稱空白、連接埠超出範圍：與其他無法解讀的情形一樣交給使用者重新設定
            return null;
        }
    }

    /// <summary>只接受成員名稱（不分大小寫）；數字或不認得的名稱都不接受，避免把舊值誤讀成另一個成員。</summary>
    private static bool TryParseName<TEnum>(string text, out TEnum value)
        where TEnum : struct, Enum
    {
        string? name = Enum.GetNames<TEnum>().FirstOrDefault(candidate => string.Equals(candidate, text, StringComparison.OrdinalIgnoreCase));
        value = name is null ? default : Enum.Parse<TEnum>(name);
        return name is not null;
    }

    [GeneratedRegex("\"([0-9a-f]{32})\"", RegexOptions.CultureInvariant)]
    private static partial Regex QuotedSecretId();

    private sealed record Document(int Version, Server Incoming, Server Outgoing);

    private sealed record Server(string Host, int Port, string Security, string UserName, string Authentication, string Secret);
}
