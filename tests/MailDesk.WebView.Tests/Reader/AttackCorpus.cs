using System.Text;
using MailDesk.WebView.Tests.Harness;

namespace MailDesk.WebView.Tests.Reader;

/// <summary>
/// 攻擊樣本集。每個樣本是一個小 HTML 檔，以內嵌資源隨測試組件提供；
/// 遠端網址與「指令碼若執行就會留下的痕跡」以預留位置表示，載入時代換成這次執行的本機監聽器。
/// 超大與極深的文件在執行時產生，避免把大檔案放進存放庫。
/// </summary>
public static class AttackCorpus
{
    public const string LargeDocument = "large-deep-document";

    /// <summary>樣本中含有這個標記時，測試會點擊框架左上角（樣本把唯一可點擊的元素放在那裡）。</summary>
    public const string ClickMarker = "<!-- test:click -->";

    private const string ResourcePrefix = "Reader.Samples.";

    public static IReadOnlyList<string> Names { get; } =
    [
        .. typeof(AttackCorpus).Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            .Select(name => name[ResourcePrefix.Length..^".html".Length])
            .Order(StringComparer.Ordinal),
        LargeDocument,
    ];

    public static TheoryData<string> All => [.. Names];

    /// <summary>
    /// 郵件指令碼若真的執行，會做的三件事：對受信任頁面送 postMessage、改受信任頁面的標題、向遠端送出請求。
    /// 三者都有觀察點，任何一個出現就代表防護失效。只用單引號，才能放進雙引號屬性中。
    /// </summary>
    public static string Canary(RemoteServer remote) =>
        $"parent.postMessage('canary','*');top.postMessage('canary','*');try{{top.document.title='pwned'}}catch(e){{}}new Image().src='{remote.RemoteOrigin}/canary'";

    public static string Render(string name, RemoteServer remote)
    {
        if (name == LargeDocument)
        {
            return LargeDeepDocument();
        }

        using Stream stream = typeof(AttackCorpus).Assembly.GetManifestResourceStream(ResourcePrefix + name + ".html")
            ?? throw new ArgumentException($"Unknown attack sample '{name}'.", nameof(name));
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string canary = Canary(remote);
        return reader.ReadToEnd()
            .Replace("{{CANARY}}", canary, StringComparison.Ordinal)
            .Replace("{{CANARY_HTML_BASE64}}", Base64($"<script>{canary}</script>"), StringComparison.Ordinal)
            .Replace("{{CANARY_SVG_BASE64}}", Base64($"<svg xmlns='http://www.w3.org/2000/svg' onload=\"{canary}\"><script>{canary}</script></svg>"), StringComparison.Ordinal)
            .Replace("{{REMOTE_HTTP}}", remote.RemoteHttpOrigin, StringComparison.Ordinal)
            .Replace("{{REMOTE}}", remote.RemoteOrigin, StringComparison.Ordinal)
            .Replace("{{TRACKER}}", remote.TrackerOrigin, StringComparison.Ordinal);
    }

    public static bool NeedsClick(string html) => html.Contains(ClickMarker, StringComparison.Ordinal);

    /// <summary>約 1.3 MB：五千層巢狀元素加上兩萬個段落。</summary>
    public static string LargeDeepDocument()
    {
        var builder = new StringBuilder();
        const int depth = 5000;
        for (int i = 0; i < depth; i++)
        {
            builder.Append("<div>");
        }

        builder.Append("最深處的內容");
        for (int i = 0; i < depth; i++)
        {
            builder.Append("</div>");
        }

        string filler = new('字', 40);
        for (int i = 0; i < 20000; i++)
        {
            builder.Append("<p>第 ").Append(i).Append(" 段：").Append(filler).Append("</p>");
        }

        return builder.ToString();
    }

    private static string Base64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
}
