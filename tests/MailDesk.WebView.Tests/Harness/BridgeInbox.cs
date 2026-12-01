using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace MailDesk.WebView.Tests.Harness;

/// <summary>
/// 收集頁面透過 chrome.webview.postMessage 送給主機的訊息。只接受來自本信任區頂層文件的訊息；
/// 任何 iframe（也就是郵件內容）送來的訊息都另外記錄，因為郵件指令碼根本不應該能執行。
/// 內容格式的驗證由各信任區的協定類別負責，這裡只保留原始訊息。
/// </summary>
public sealed class BridgeInbox
{
    private readonly string _origin;
    private readonly ConcurrentQueue<JsonElement> _messages = new();
    private readonly ConcurrentQueue<string> _unexpected = new();

    internal BridgeInbox(string origin) => _origin = origin;

    public IReadOnlyList<JsonElement> Messages => [.. _messages];

    /// <summary>來自其他來源或 iframe 的訊息來源網址；正常情況下永遠是空的。</summary>
    public IReadOnlyList<string> UnexpectedSources => [.. _unexpected];

    public void Clear()
    {
        _messages.Clear();
        _unexpected.Clear();
    }

    internal void Attach(CoreWebView2 core)
    {
        core.WebMessageReceived += (_, args) =>
        {
            if (!string.Equals(OriginOf(args.Source), _origin, StringComparison.Ordinal))
            {
                _unexpected.Enqueue(args.Source);
                return;
            }

            using var document = JsonDocument.Parse(args.WebMessageAsJson);
            _messages.Enqueue(document.RootElement.Clone());
        };
        core.FrameCreated += (_, args) => WatchFrame(args.Frame);
    }

    public async Task<JsonElement> WaitForAsync(Func<JsonElement, bool> predicate, string description, TimeSpan? timeout = null)
    {
        var stopwatch = Stopwatch.StartNew();
        TimeSpan limit = timeout ?? TimeSpan.FromSeconds(15);
        while (true)
        {
            foreach (JsonElement message in _messages)
            {
                if (predicate(message))
                {
                    return message;
                }
            }

            if (stopwatch.Elapsed > limit)
            {
                string received = string.Join(Environment.NewLine, _messages.Select(message => Truncate(message.GetRawText())));
                throw new TimeoutException($"Timed out waiting for {description}. Messages received:{Environment.NewLine}{received}");
            }

            await Task.Delay(20);
        }
    }

    public static bool IsType(JsonElement message, string type) =>
        message.ValueKind == JsonValueKind.Object
        && message.TryGetProperty("type", out JsonElement value)
        && value.ValueKind == JsonValueKind.String
        && value.GetString() == type;

    private void WatchFrame(CoreWebView2Frame frame)
    {
        frame.WebMessageReceived += (_, args) => _unexpected.Enqueue($"iframe:{args.Source}");
        frame.FrameCreated += (_, args) => WatchFrame(args.Frame);
    }

    private static string OriginOf(string uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out Uri? parsed) ? parsed.GetLeftPart(UriPartial.Authority) : string.Empty;

    private static string Truncate(string text) => text.Length <= 300 ? text : text[..300] + "…";
}
