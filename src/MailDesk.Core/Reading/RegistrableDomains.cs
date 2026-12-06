using System.Collections.Frozen;
using System.Globalization;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Reading;

/// <summary>
/// 可註冊網域（一個組織能夠向註冊管理機構取得的網域，例如 <c>mail.example.co.uk</c> 的 <c>example.co.uk</c>）的判斷，
/// 以及回覆地址與寄件者是否屬於不同的組織。
/// </summary>
/// <remarks>
/// <para>
/// 網域先正規化：去掉前後空白與結尾的點、轉為小寫、國際化網域轉為 punycode（無法轉換時保留小寫的原文），
/// 所以大小寫與 Unicode／punycode 兩種寫法視為相同。
/// </para>
/// <para>
/// 公開後綴（任何人都可以在其下註冊的網域）使用內建的小型清單：所有頂層網域，加上常見國碼網域的第二層
/// （例如 <c>co.uk</c>、<c>com.tw</c>、<c>co.jp</c>）與幾個常見的共用託管網域（例如 <c>github.io</c>）。
/// 這不是完整的公開後綴清單：不在清單中的多層後綴（例如某些地區網域或少見的託管服務）會被當成可註冊網域，
/// 這時同一個後綴下的兩個不同組織會被視為相同（少了警示），而不會把同一個組織誤判為不同。
/// </para>
/// </remarks>
public static class RegistrableDomains
{
    /// <summary>
    /// 內建的多層公開後綴。頂層網域本身一律是公開後綴，不需要列出。
    /// </summary>
    private static readonly FrozenSet<string> MultiLabelSuffixes = FrozenSet.Create(
        StringComparer.Ordinal,
        // 英國
        "co.uk", "ac.uk", "gov.uk", "org.uk", "me.uk", "ltd.uk", "plc.uk", "net.uk", "sch.uk", "nhs.uk", "police.uk",
        // 台灣（含中文的第二層網域，以 punycode 列出：網路、組織、商業）
        "com.tw", "net.tw", "org.tw", "edu.tw", "gov.tw", "idv.tw", "mil.tw", "game.tw", "ebiz.tw", "club.tw",
        "xn--zf0ao64a.tw", "xn--uc0atv.tw", "xn--czrw28b.tw",
        // 日本
        "co.jp", "ne.jp", "or.jp", "ac.jp", "ad.jp", "ed.jp", "go.jp", "gr.jp", "lg.jp",
        // 中國、香港、澳門
        "com.cn", "net.cn", "org.cn", "gov.cn", "edu.cn", "ac.cn",
        "com.hk", "net.hk", "org.hk", "edu.hk", "gov.hk", "idv.hk",
        "com.mo", "net.mo", "org.mo", "edu.mo", "gov.mo",
        // 韓國、新加坡、馬來西亞、泰國、越南、菲律賓、印尼、印度
        "co.kr", "ne.kr", "or.kr", "re.kr", "ac.kr", "go.kr", "pe.kr",
        "com.sg", "net.sg", "org.sg", "edu.sg", "gov.sg", "per.sg",
        "com.my", "net.my", "org.my", "edu.my", "gov.my", "name.my",
        "co.th", "or.th", "ac.th", "go.th", "in.th", "net.th", "mi.th",
        "com.vn", "net.vn", "org.vn", "edu.vn", "gov.vn",
        "com.ph", "net.ph", "org.ph", "edu.ph", "gov.ph",
        "co.id", "or.id", "ac.id", "go.id", "net.id", "web.id", "sch.id", "my.id", "biz.id",
        "co.in", "net.in", "org.in", "firm.in", "gen.in", "ind.in", "ac.in", "edu.in", "gov.in", "res.in",
        // 大洋洲
        "com.au", "net.au", "org.au", "edu.au", "gov.au", "asn.au", "id.au",
        "co.nz", "net.nz", "org.nz", "ac.nz", "govt.nz", "school.nz", "geek.nz", "gen.nz", "kiwi.nz", "maori.nz",
        // 美洲
        "com.br", "net.br", "org.br", "gov.br", "edu.br",
        "com.mx", "org.mx", "net.mx", "edu.mx", "gob.mx",
        "com.ar", "net.ar", "org.ar", "gov.ar",
        "com.co", "net.co", "org.co", "edu.co", "gov.co",
        // 歐洲、中東、非洲
        "com.tr", "net.tr", "org.tr", "edu.tr", "gov.tr", "biz.tr", "info.tr", "gen.tr", "web.tr",
        "co.il", "org.il", "net.il", "ac.il", "gov.il", "muni.il",
        "com.ua", "net.ua", "org.ua", "gov.ua", "edu.ua", "in.ua",
        "co.za", "org.za", "net.za", "gov.za", "ac.za", "edu.za", "web.za",
        "com.sa", "net.sa", "org.sa", "gov.sa", "edu.sa",
        "com.eg", "net.eg", "org.eg", "gov.eg", "edu.eg",
        // 常見的共用託管網域：其下的每個名稱屬於不同的使用者
        "github.io", "gitlab.io", "blogspot.com", "herokuapp.com", "appspot.com", "azurewebsites.net", "cloudfront.net",
        "firebaseapp.com", "web.app", "netlify.app", "vercel.app", "pages.dev", "workers.dev", "onrender.com", "fly.dev");

    /// <summary>
    /// 網域的可註冊網域（正規化後）。網域本身是公開後綴或只有一個標籤時傳回它自己；空白時傳回空字串。
    /// </summary>
    /// <param name="domain">網域，可以是 Unicode 或 punycode、任何大小寫。</param>
    public static string Of(string? domain)
    {
        string normalized = Normalize(domain);
        if (normalized.Length == 0)
        {
            return string.Empty;
        }

        string[] labels = normalized.Split('.');
        if (labels.Length <= 2)
        {
            return normalized;
        }

        // 最長的後綴優先：清單中的後綴最多兩個標籤，比對最後兩個標籤即可
        string lastTwo = labels[^2] + "." + labels[^1];
        int suffixLabels = MultiLabelSuffixes.Contains(lastTwo) ? 2 : 1;
        return string.Join('.', labels[^(suffixLabels + 1)..]);
    }

    /// <summary>兩個網域的可註冊網域不同；任何一個是空白時傳回 <see langword="false"/>（無從比較）。</summary>
    public static bool Differ(string? first, string? second)
    {
        string a = Of(first);
        string b = Of(second);
        return a.Length > 0 && b.Length > 0 && !string.Equals(a, b, StringComparison.Ordinal);
    }

    /// <summary>
    /// 回覆地址中可註冊網域與寄件者不同的位址，依原本的順序；都相同、沒有回覆地址或寄件者沒有網域時是空的。
    /// 討論串中的每封郵件各自檢查。
    /// </summary>
    /// <param name="from">寄件者。</param>
    /// <param name="replyTo">回覆地址。</param>
    public static IReadOnlyList<EmailAddress> ReplyToOutsideSender(EmailAddress from, IReadOnlyList<EmailAddress> replyTo)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(replyTo);
        string sender = SuspiciousMessages.DomainOf(from.Address);
        return sender.Length == 0
            ? []
            : [.. replyTo.Where(address => Differ(sender, SuspiciousMessages.DomainOf(address.Address)))];
    }

    /// <summary>去掉前後空白與結尾的點、小寫、轉為 punycode；無法轉換時保留小寫的原文。</summary>
    private static string Normalize(string? domain)
    {
        if (string.IsNullOrWhiteSpace(domain))
        {
            return string.Empty;
        }

        string trimmed = domain.Trim().TrimEnd('.').ToLowerInvariant();
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        try
        {
            return new IdnMapping().GetAscii(trimmed).ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            return trimmed;
        }
    }
}
