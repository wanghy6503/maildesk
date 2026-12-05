namespace MailDesk.WebView.Tests.ComposeHosting;

/// <summary>
/// 測試用的編輯器頁面：只實作驗證主機需要的最小協定，與產品的編輯器無關。
/// 頁面不宣告自己的內容安全政策，所以頁面上看到的政策完全來自主機的回應標頭；
/// 頁面中的行內指令碼若執行會設定 <c>window.inlineRan</c>，用來證明標頭的政策生效。
/// </summary>
/// <remarks>
/// 協定：頁面載入後送帶工作階段的 <c>ready</c>；未知的型別（包含主機的界線訊息）以 <c>unknown-type</c> 拒絕；
/// <c>setDocument</c> 保存文件並回報來源為主機的 <c>changed</c>；<c>requestContent</c> 以保存的文件回覆 <c>content</c>；
/// <c>setImageSources</c> 為每個來源建立一個 <c>img</c>；檔案選擇欄位改變時以附加物件送出 <c>filesDropped</c>。
/// 收到的每則主機訊息型別記在 <c>window.received</c>；<c>window.hold</c> 成立時不處理也不回應任何訊息（模擬沒有回應的頁面）。
/// </remarks>
internal static class TestComposePage
{
    public const string Index = """
        <!doctype html>
        <html lang="zh-Hant-TW">
        <head>
        <meta charset="utf-8">
        <title>compose host test page</title>
        <link rel="stylesheet" href="./page.css">
        <script src="./page.js" defer></script>
        </head>
        <body>
        <input type="file" id="files" multiple>
        <textarea id="text" spellcheck="true">hello wrold</textarea>
        <div id="images"></div>
        <div id="frames"></div>
        <script>window.inlineRan = true;</script>
        </body>
        </html>
        """;

    public const string Script = """
        const session = new URLSearchParams(location.search).get('session');
        const known = new Set(['init', 'setDocument', 'importHtml', 'runCommand', 'setQuoteDisplay', 'setImageSources', 'requestContent', 'setLocked', 'focus']);
        let revision = 0;
        let doc = { type: 'doc', content: [] };
        window.received = [];
        function post(message) { chrome.webview.postMessage({ ...message, session }); }
        function reject(reason, type) { post({ type: 'rejected', reason, rejectedType: type }); }
        chrome.webview.addEventListener('message', (event) => {
          const message = event.data;
          if (window.hold) { return; }
          if (!known.has(message.type)) { reject('unknown-type', String(message.type).slice(0, 64)); return; }
          if (message.session !== session) { reject('wrong-session', message.type); return; }
          window.received.push(message.type);
          switch (message.type) {
            case 'setDocument':
              if (message.revision <= revision) { reject('stale-revision', message.type); return; }
              revision = message.revision;
              doc = message.doc;
              post({ type: 'changed', revision, origin: 'host' });
              return;
            case 'requestContent':
              if (message.revision !== revision) { reject('stale-revision', message.type); return; }
              post({ type: 'content', requestId: message.requestId, revision, doc, html: '<div dir="auto"></div>', text: '', userText: '', unfilledVariables: 0 });
              return;
            case 'setImageSources': {
              const images = document.getElementById('images');
              images.replaceChildren();
              for (const [cid, url] of Object.entries(message.sources)) {
                const image = document.createElement('img');
                image.dataset.cid = cid;
                image.src = url;
                images.append(image);
              }
              return;
            }
            default:
              return;
          }
        });
        document.getElementById('files').addEventListener('change', (event) => {
          chrome.webview.postMessageWithAdditionalObjects({ type: 'filesDropped', session }, event.target.files);
        });
        post({ type: 'ready' });
        """;

    /// <summary>以專用的工作執行緒依序送出請求：它的政策來自它自己的指令碼回應，請求會全部抵達主機的請求處理常式，用來單獨驗證那一層。</summary>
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

    /// <summary>資產資料夾之外、與它相鄰的檔案；路徑穿越的請求不得取得它。</summary>
    public const string OutsideFileName = "outside-secret.txt";

    /// <summary>在 <paramref name="root"/> 下建立資產資料夾 <c>assets</c>，並在它旁邊放一個不得被取得的檔案。</summary>
    public static string Write(string root)
    {
        string assets = Path.Combine(root, "assets");
        Directory.CreateDirectory(Path.Combine(assets, "nested"));
        File.WriteAllText(Path.Combine(assets, "index.html"), Index);
        File.WriteAllText(Path.Combine(assets, "page.css"), "body { margin: 0; } img { display: block; }");
        File.WriteAllText(Path.Combine(assets, "page.js"), Script);
        File.WriteAllText(Path.Combine(assets, "probe-worker.js"), ProbeWorker);
        File.WriteAllText(Path.Combine(assets, "nested", "data.json"), "{\"ok\":true}");
        File.WriteAllText(Path.Combine(assets, "notes.txt"), "not a web asset type");
        File.WriteAllText(Path.Combine(root, OutsideFileName), "secret");
        return assets;
    }
}
