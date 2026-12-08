using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MailDesk.Infrastructure.OAuth;

/// <summary>授權碼流程中的小工具：PKCE、state、授予範圍的核對與 id_token 的解讀。</summary>
internal static class OAuthProtocol
{
    /// <summary>
    /// PKCE 的 code verifier：32 個密碼學安全的隨機位元組，以 base64url（不含填充）表示，共 43 個字元。
    /// </summary>
    public static string NewCodeVerifier() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    /// <summary>S256 的 code challenge：verifier 的 ASCII 位元組的 SHA-256，以 base64url（不含填充）表示。</summary>
    public static string CodeChallenge(string codeVerifier) =>
        Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));

    /// <summary>防止跨站請求偽造的 state：32 個密碼學安全的隨機位元組，以 base64url 表示。</summary>
    public static string NewState() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    /// <summary>
    /// 授予的範圍是否包含所有郵件範圍。回應沒有範圍欄位時，依 OAuth 的規定視為授予了請求的全部範圍。
    /// 比對不分大小寫：Microsoft 回傳的範圍大小寫不一定與請求相同。
    /// </summary>
    public static bool GrantsAll(string? grantedScope, IEnumerable<string> requiredScopes)
    {
        if (grantedScope is null)
        {
            return true;
        }

        var granted = new HashSet<string>(grantedScope.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
        return requiredScopes.All(scope => granted.Contains(scope)
            || (scope.StartsWith(GraphResource, StringComparison.OrdinalIgnoreCase) && granted.Contains(scope[GraphResource.Length..])));
    }

    /// <summary>Microsoft Graph 的資源前綴：Graph 的權杖回應以不含前綴的短名稱列出範圍（例如 <c>Contacts.ReadWrite</c>）。</summary>
    private const string GraphResource = "https://graph.microsoft.com/";

    /// <summary>
    /// 從 id_token 依序取出第一個有值、看起來是電子郵件位址的宣告。id_token 直接由權杖端點經 TLS 取得，
    /// 所以只解讀內容、不驗證簽章，不需要 JWT 或金鑰的函式庫。
    /// </summary>
    /// <returns>沒有 id_token、格式錯誤或沒有位址時為 <see langword="null"/>。</returns>
    public static string? ReadAddress(string? idToken, IEnumerable<string> claims)
    {
        string[]? segments = idToken?.Split('.');
        if (segments is not { Length: >= 2 } || segments[1].Length is 0 or > 16 * 1024)
        {
            return null;
        }

        byte[] payload;
        try
        {
            payload = Base64Url.DecodeFromChars(segments[1]);
        }
        catch (FormatException)
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 16 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            foreach (string claim in claims)
            {
                if (document.RootElement.TryGetProperty(claim, out JsonElement value)
                    && value.ValueKind == JsonValueKind.String
                    && value.GetString()?.Trim() is { } address
                    && LooksLikeAddress(address))
                {
                    return address;
                }
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>粗略的位址檢查：只為了排除顯然不是位址的宣告值（例如 Microsoft 的 preferred_username 可能是電話號碼）。</summary>
    private static bool LooksLikeAddress(string value)
    {
        int at = value.IndexOf('@', StringComparison.Ordinal);
        return value.Length <= 320
            && at > 0
            && at == value.LastIndexOf('@')
            && at < value.Length - 1
            && !value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c));
    }
}
