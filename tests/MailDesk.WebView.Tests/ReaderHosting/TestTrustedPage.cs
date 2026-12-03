using System.Text.Json.Nodes;
using MailDesk.Desktop.Reading;

namespace MailDesk.WebView.Tests.ReaderHosting;

/// <summary>
/// 測試用的受信任頁面：只實作驗證主機需要的最小協定，與產品的閱讀頁無關。
/// 頁面不宣告自己的內容安全政策，所以頁面上看到的政策完全來自主機的回應標頭；
/// 頁面中的行內指令碼若執行會設定 <c>window.inlineRan</c>，用來證明標頭的政策生效。
/// </summary>
/// <remarks>
/// 協定：頁面載入後送 <c>ready</c>；主機的 <c>show</c>（欄位 <c>mails</c>：每封郵件的 <c>id</c>、<c>html</c>、<c>csp</c>、可選的 <c>height</c>）
/// 取代整個討論串，頁面處理時立即回 <c>shown</c>（欄位 <c>count</c>），每個框架載入時回 <c>frameLoaded</c>（欄位 <c>id</c>）。
/// 框架以 <c>sandbox=""</c>、<c>referrerpolicy="no-referrer"</c> 建立，先插入文件並排版，之後才指定 <c>srcdoc</c>，框架政策放在框架文件最前面。
/// </remarks>
internal static class TestTrustedPage
{
    public const string Index = """
        <!doctype html>
        <html lang="zh-Hant-TW">
        <head>
        <meta charset="utf-8">
        <title>reader host test page</title>
        <link rel="stylesheet" href="./page.css">
        <script src="./page.js" defer></script>
        </head>
        <body>
        <main id="thread"></main>
        <script>window.inlineRan = true;</script>
        </body>
        </html>
        """;

    public const string Style = "html, body { margin: 0; padding: 0; } iframe { display: block; width: 100%; border: 0; margin: 0; }";

    public const string Script = """
        const session = new URLSearchParams(location.search).get('session');
        const thread = document.getElementById('thread');
        let revision = 0;
        function post(message) { chrome.webview.postMessage({ ...message, session, revision }); }
        function attribute(value) { return value.replace(/&/g, '&amp;').replace(/"/g, '&quot;').replace(/</g, '&lt;').replace(/>/g, '&gt;'); }
        chrome.webview.addEventListener('message', (event) => {
          const message = event.data;
          if (!message || message.session !== session || typeof message.revision !== 'number' || message.revision <= revision) {
            post({ type: 'rejected', reason: 'envelope' });
            return;
          }
          revision = message.revision;
          if (message.type !== 'show') {
            return;
          }
          thread.replaceChildren();
          for (const mail of message.mails) {
            const frame = document.createElement('iframe');
            frame.setAttribute('sandbox', '');
            frame.referrerPolicy = 'no-referrer';
            frame.dataset.id = mail.id;
            frame.style.height = (mail.height ?? 200) + 'px';
            thread.append(frame);
            frame.getBoundingClientRect();
            frame.addEventListener('load', () => post({ type: 'frameLoaded', id: mail.id }), { once: true });
            frame.srcdoc = '<!doctype html><html><head><meta http-equiv="Content-Security-Policy" content="' + attribute(mail.csp) + '">'
              + '<meta name="referrer" content="no-referrer"></head><body style="margin:0">' + mail.html + '</body></html>';
          }
          post({ type: 'shown', count: message.mails.length });
        });
        post({ type: 'ready' });
        """;

    /// <summary>
    /// 以專用的工作執行緒依序送出請求並記錄結果。工作執行緒的政策來自它自己的指令碼回應（主機只對 HTML 文件加上政策），
    /// 所以它的請求不受受信任頁面的內容安全政策限制，會全部抵達主機的請求處理常式：用來單獨驗證請求處理常式這一層。
    /// </summary>
    public const string ProbeWorker = """
        onmessage = async (event) => {
          const results = [];
          for (const probe of event.data) {
            try {
              const response = await fetch(probe.url, { method: probe.method, cache: 'no-store', credentials: 'omit' });
              results.push({ url: probe.url, status: response.status });
            } catch (error) {
              results.push({ url: probe.url, error: String(error) });
            }
          }
          postMessage(results);
        };
        """;

    /// <summary>每封郵件框架文件自己的內容安全政策，與產品相同。</summary>
    public const string FrameCsp = "default-src 'none'; img-src data:; style-src 'unsafe-inline'; form-action 'none'; base-uri 'none'";

    /// <summary>資產資料夾之外、與它相鄰的檔案；路徑穿越的請求不得取得它。</summary>
    public const string OutsideFileName = "outside-secret.txt";

    public static ReaderBridgeSchema Schema { get; } = new(
        new Dictionary<string, string[]>
        {
            ["shown"] = ["count"],
            ["frameLoaded"] = ["id"],
            ["rejected"] = ["reason"],
        },
        ["show"]);

    /// <summary>在 <paramref name="root"/> 下建立資產資料夾 <c>assets</c>，並在它旁邊放一個不得被取得的檔案。</summary>
    public static string Write(string root)
    {
        string assets = Path.Combine(root, "assets");
        Directory.CreateDirectory(Path.Combine(assets, "nested"));
        File.WriteAllText(Path.Combine(assets, "index.html"), Index);
        File.WriteAllText(Path.Combine(assets, "page.css"), Style);
        File.WriteAllText(Path.Combine(assets, "page.js"), Script);
        File.WriteAllText(Path.Combine(assets, "probe-worker.js"), ProbeWorker);
        File.WriteAllText(Path.Combine(assets, "nested", "data.json"), "{\"ok\":true}");
        File.WriteAllText(Path.Combine(assets, "notes.txt"), "not a web asset type");
        File.WriteAllText(Path.Combine(root, OutsideFileName), "secret");
        return assets;
    }

    /// <summary>一個 <c>show</c> 訊息的欄位。</summary>
    public static JsonObject Show(params (string Id, string Html, int Height)[] mails) => new()
    {
        ["mails"] = new JsonArray([.. mails.Select(mail => (JsonNode)new JsonObject
        {
            ["id"] = mail.Id,
            ["html"] = mail.Html,
            ["csp"] = FrameCsp,
            ["height"] = mail.Height,
        })]),
    };
}
