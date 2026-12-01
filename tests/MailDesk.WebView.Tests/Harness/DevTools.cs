using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace MailDesk.WebView.Tests.Harness;

/// <summary>瀏覽器在任何一個框架的主控台留下的訊息；沙箱、內容安全政策與瀏覽器內建的阻擋都會在這裡說明原因。</summary>
public sealed record ConsoleEntry(string Session, string Source, string Level, string Text, string? Url);

/// <summary>
/// DevTools 協定的薄封裝。測試只透過協定驅動頁面（輸入法組字、插入文字、模擬點擊），
/// 不使用任何作業系統層級的輸入。跨程序的 iframe 是獨立的目標，自動附加後才收得到它們的主控台訊息。
/// </summary>
public sealed class DevTools
{
    private readonly WebViewHost _host;
    private readonly ConcurrentQueue<ConsoleEntry> _console = new();

    internal DevTools(WebViewHost host) => _host = host;

    public IReadOnlyList<ConsoleEntry> ConsoleEntries => [.. _console];

    public void ClearConsole() => _console.Clear();

    /// <summary>在 WebView 的執行緒上呼叫協定方法；session 為 null 時是頂層頁面。</summary>
    public Task<JsonElement> CallAsync(string method, object? parameters = null, string? session = null) =>
        _host.InvokeAsync(() => CallOnUiThreadAsync(method, parameters, session));

    internal async Task EnableAsync()
    {
        CoreWebView2 core = _host.CoreWebView2;
        Subscribe(core, "Log.entryAdded", (session, payload) =>
        {
            JsonElement entry = payload.GetProperty("entry");
            _console.Enqueue(new ConsoleEntry(
                session,
                entry.GetProperty("source").GetString() ?? string.Empty,
                entry.GetProperty("level").GetString() ?? string.Empty,
                entry.GetProperty("text").GetString() ?? string.Empty,
                entry.TryGetProperty("url", out JsonElement url) ? url.GetString() : null));
        });
        Subscribe(core, "Runtime.exceptionThrown", (session, payload) =>
        {
            JsonElement details = payload.GetProperty("exceptionDetails");
            string text = details.TryGetProperty("exception", out JsonElement exception) && exception.TryGetProperty("description", out JsonElement description)
                ? description.GetString() ?? string.Empty
                : details.GetProperty("text").GetString() ?? string.Empty;
            _console.Enqueue(new ConsoleEntry(session, "exception", "error", text, null));
        });
        Subscribe(core, "Target.attachedToTarget", (parentSession, payload) =>
            _ = EnableChildAsync(payload.GetProperty("sessionId").GetString() ?? string.Empty));

        await CallOnUiThreadAsync("Log.enable", null, null);
        await CallOnUiThreadAsync("Runtime.enable", null, null);
        await CallOnUiThreadAsync("Target.setAutoAttach", new { autoAttach = true, waitForDebuggerOnStart = false, flatten = true }, null);
    }

    private async Task EnableChildAsync(string session)
    {
        // Log.enable 會先補送啟用前已累積的訊息，因此子目標不需要暫停等待附加
        try
        {
            await CallOnUiThreadAsync("Log.enable", null, session);
            await CallOnUiThreadAsync("Target.setAutoAttach", new { autoAttach = true, waitForDebuggerOnStart = false, flatten = true }, session);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // 子目標在啟用前已經消失（例如框架被移除），不影響測試
        }
    }

    private async Task<JsonElement> CallOnUiThreadAsync(string method, object? parameters, string? session)
    {
        string json = JsonSerializer.Serialize(parameters ?? new { });
        CoreWebView2 core = _host.CoreWebView2;
        string result = session is null
            ? await core.CallDevToolsProtocolMethodAsync(method, json)
            : await core.CallDevToolsProtocolMethodForSessionAsync(session, method, json);
        using var document = JsonDocument.Parse(result);
        return document.RootElement.Clone();
    }

    private static void Subscribe(CoreWebView2 core, string eventName, Action<string, JsonElement> handler)
    {
        core.GetDevToolsProtocolEventReceiver(eventName).DevToolsProtocolEventReceived += (_, args) =>
        {
            using var document = JsonDocument.Parse(args.ParameterObjectAsJson);
            handler(args.SessionId ?? string.Empty, document.RootElement.Clone());
        };
    }
}
