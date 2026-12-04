using System.Collections.Frozen;
using System.Text.RegularExpressions;

namespace MailDesk.Core.Reading;

/// <summary>
/// 連結的文字與它實際前往的網址是否相符：文字看起來是網址，而它的主機名稱與實際的主機名稱不同
/// （兩邊都去掉開頭的 <c>www.</c> 後不相等，實際的主機也不是文字中主機的子網域）。
/// </summary>
/// <remarks>
/// 開啟連結前的確認與卡片層級的可疑郵件通知用的是同一條規則，所以判斷只有這一份。
/// 國際化網域一律以 punycode 比較；含有 <c>@</c> 或空白的文字不視為網址。
/// </remarks>
public static partial class LinkTextMismatch
{
    /// <summary>超過這個長度的連結文字不再比對：正常的網址不會這麼長，而比對的成本與長度成正比。</summary>
    private const int MaxTextLength = 2048;

    /// <summary>
    /// 郵件中常以檔名為文字的連結（程式碼託管服務的通知列出變更的檔案、附件與發行檔）的副檔名。
    /// 其中 md、sh、py、rs 也是國碼網域，zip、mov 也是通用網域：以它們結尾、沒有協定與 www. 的文字因此不比對，完整的網址仍然比對。
    /// </summary>
    private static readonly FrozenSet<string> FileExtensions = FrozenSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "md", "markdown", "txt", "rst", "json", "xml", "yml", "yaml", "toml", "ini", "cfg", "conf", "cff", "lock", "csv", "tsv", "log",
        "js", "mjs", "cjs", "ts", "tsx", "jsx", "vue", "css", "scss", "less", "html", "htm", "svg",
        "cs", "csproj", "sln", "props", "targets", "java", "kt", "kts", "gradle", "py", "rb", "go", "rs", "swift", "php", "dart", "lua",
        "cpp", "hpp", "sh", "ps1", "psm1", "bat", "cmd", "sql", "patch", "diff",
        "png", "jpg", "jpeg", "gif", "webp", "pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx",
        "zip", "gz", "tgz", "tar", "7z", "rar", "exe", "dll", "msi", "dmg", "apk", "mp3", "mp4", "mov", "wav");

    /// <summary>
    /// 連結文字看起來是另一個主機時，傳回文字中的主機名稱（punycode、小寫、去掉結尾的點，
    /// 開頭的 <c>www.</c> 保留，使用者才認得出警告裡的名稱就是他看到的那一個）；
    /// 相符、文字不像網址或沒有文字時傳回 <see langword="null"/>。
    /// </summary>
    /// <param name="linkText">連結的文字；拿不到時傳入 <see langword="null"/>（此時一律不算不符）。</param>
    /// <param name="actualHost">實際網址的主機名稱，punycode 形式。</param>
    public static string? MismatchedAsciiHost(string? linkText, string actualHost)
    {
        ArgumentNullException.ThrowIfNull(actualHost);
        if (string.IsNullOrWhiteSpace(linkText) || linkText.Length > MaxTextLength)
        {
            return null;
        }

        // 郵件中的連結文字常被括號、引號或標點包住；網址本身不含這些字元
        string candidate = linkText.Trim().Trim('<', '>', '(', ')', '[', ']', '"', '\'', ',', ';');
        if (candidate.Length == 0
            || candidate.Contains('@', StringComparison.Ordinal)
            || candidate.Any(char.IsWhiteSpace)
            || !LooksLikeAddress().IsMatch(candidate))
        {
            return null;
        }

        bool hasScheme = candidate.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || candidate.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        if (!Uri.TryCreate(hasScheme ? candidate : "http://" + candidate, UriKind.Absolute, out Uri? shown) || shown.IdnHost.Length == 0)
        {
            return null;
        }

        // 沒有協定也沒有 www. 的文字若以常見的副檔名結尾，是檔名（例如 README.md、pom.xml）而不是主機
        string shownHostAsWritten = shown.IdnHost.TrimEnd('.');
        if (!hasScheme && !candidate.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
            && FileExtensions.Contains(shownHostAsWritten[(shownHostAsWritten.LastIndexOf('.') + 1)..]))
        {
            return null;
        }

        string shownHost = Normalize(shown.IdnHost);
        string target = Normalize(actualHost);
        bool matches = shownHost == target || target.EndsWith("." + shownHost, StringComparison.Ordinal);
        return matches ? null : shown.IdnHost.TrimEnd('.').ToLowerInvariant();
    }

    /// <summary>連結的文字看起來是別的主機。</summary>
    /// <param name="linkText">連結的文字。</param>
    /// <param name="actualHost">實際網址的主機名稱，punycode 形式。</param>
    public static bool IsMismatched(string? linkText, string actualHost) => MismatchedAsciiHost(linkText, actualHost) is not null;

    /// <summary>小寫、去掉結尾的點與開頭的 <c>www.</c>。</summary>
    private static string Normalize(string host)
    {
        string trimmed = host.TrimEnd('.').ToLowerInvariant();
        return trimmed.StartsWith("www.", StringComparison.Ordinal) ? trimmed[4..] : trimmed;
    }

    /// <summary>以協定或 <c>www.</c> 開頭，或是「標籤.標籤…」而最後一個標籤至少兩個字母的網域，之後可以有連接埠與路徑。</summary>
    [GeneratedRegex(
        @"^(?:(?:https?://)\S+|www\.\S+|(?:[\p{L}\p{N}](?:[\p{L}\p{N}-]*[\p{L}\p{N}])?\.)+\p{L}{2,}\.?(?::\d{1,5})?(?:[/?#]\S*)?)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LooksLikeAddress();
}
