using System.Text.RegularExpressions;

namespace MailDesk.Infrastructure.Logging;

/// <summary>
/// 日誌寫入前的最後一道防線：把看起來像機密或個人識別的片段換成遮罩。
/// 程式碼本來就不應該把機密寫進日誌；這裡處理的是第三方函式庫的例外訊息、網址與通訊協定片段這類無法事先控制的文字。
/// 寧可多遮也不漏遮：被遮掉的診斷資訊可以重現問題取得，外洩的機密收不回來。
/// </summary>
public static partial class SensitiveDataRedactor
{
    public const string Mask = "***";

    private static readonly string UserProfileDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        string result = AuthorizationCredential().Replace(text, "$1 " + Mask);
        result = NamedSecret().Replace(result, "$1$2" + Mask);
        result = AuthorizationResponseParameter().Replace(result, "$1" + Mask);
        result = JsonWebToken().Replace(result, Mask);
        result = EmailAddress().Replace(result, Mask + "@$1");

        // 使用者設定檔路徑含有登入名稱
        return UserProfileDirectory.Length == 0
            ? result
            : result.Replace(UserProfileDirectory, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>HTTP 驗證標頭的憑證部分，例如 <c>Bearer</c> 之後的權杖。</summary>
    [GeneratedRegex(@"\b(Bearer|Basic)\s+[A-Za-z0-9._~+/=-]{8,}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AuthorizationCredential();

    /// <summary>
    /// 名稱以密碼、權杖、金鑰這類字眼結尾的欄位，不論寫成 <c>name=value</c>、<c>name: value</c> 或 JSON 屬性。
    /// 名稱可帶前綴，因此 access_token、refresh_token、client_secret、X-Api-Key 都會符合。
    /// </summary>
    [GeneratedRegex(
        @"(?<![A-Za-z0-9])((?:[A-Za-z0-9]+[_-])*(?:password|passwd|pwd|secret|token|api[_-]?key|authorization|code_verifier|assertion))(""?\s*[:=]\s*""?)(?!\*\*\*)[^\s""&;,}]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NamedSecret();

    /// <summary>
    /// 授權流程導回網址中的一次性授權碼與狀態值。只在網址參數的位置比對，
    /// 因為 code 這個字在一般訊息中太常見（結束代碼、錯誤代碼）。
    /// </summary>
    [GeneratedRegex(@"([?&](?:code|state)=)[^&\s#""]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AuthorizationResponseParameter();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]{6,}\.[A-Za-z0-9_-]{6,}\.[A-Za-z0-9_-]{6,}", RegexOptions.CultureInvariant)]
    private static partial Regex JsonWebToken();

    /// <summary>保留網域以便判斷是哪一家供應者，遮掉可識別個人的帳號部分。</summary>
    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@((?:[A-Za-z0-9-]+\.)+[A-Za-z]{2,})", RegexOptions.CultureInvariant)]
    private static partial Regex EmailAddress();
}
