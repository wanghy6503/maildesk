using System.Text.Json;
using MailDesk.WebView.Tests.Harness;

namespace MailDesk.WebView.Tests.Reader;

/// <summary>主機與一個閱讀頁工作階段之間的對話：送出郵件、等待頁面回報，並以主機端規則檢查每則頁面訊息。</summary>
public sealed class ReaderSession
{
    private readonly WebZone _zone;
    private long _revision;

    private ReaderSession(WebZone zone, string id)
    {
        _zone = zone;
        Id = id;
    }

    public string Id { get; }

    public static async Task<ReaderSession> OpenAsync(WebZone zone)
    {
        var session = new ReaderSession(zone, BridgeEnvelope.NewSessionId());
        await zone.LoadPageAsync(session.Id);
        return session;
    }

    public Task ShowAsync(string messageId, string html, string csp)
    {
        _revision++;
        return _zone.PostAsync(new { type = "showMessage", session = Id, revision = _revision, id = messageId, html, csp });
    }

    public Task<JsonElement> WaitForFrameLoadedAsync(string messageId, TimeSpan? timeout = null) =>
        _zone.Inbox.WaitForAsync(
            message => BridgeInbox.IsType(message, "frameLoaded") && message.GetProperty("id").GetString() == messageId,
            $"message frame '{messageId}' to load",
            timeout ?? TimeSpan.FromSeconds(20));

    /// <summary>依收到的順序以主機端規則檢查所有頁面訊息，分成接受與拒絕兩組。</summary>
    public (IReadOnlyList<JsonElement> Accepted, IReadOnlyList<(JsonElement Message, string Reason)> Rejected) ValidateInbox()
    {
        var accepted = new List<JsonElement>();
        var rejected = new List<(JsonElement, string)>();
        long last = 0;
        foreach (JsonElement message in _zone.Inbox.Messages)
        {
            string? reason = ReaderProtocol.Validate(message, Id, last);
            if (reason is null)
            {
                accepted.Add(message);
                last = message.GetProperty("revision").GetInt64();
            }
            else
            {
                rejected.Add((message, reason));
            }
        }

        return (accepted, rejected);
    }

    /// <summary>
    /// 顯示一封郵件，並在框架載入前不斷要求受信任頁面執行一小段指令碼，
    /// 傳回最慢的一次回應時間：這段時間內受信任頁面的介面無法回應使用者。
    /// </summary>
    public async Task<(TimeSpan Slowest, TimeSpan Loaded, int Probes)> ShowAndMeasureResponsivenessAsync(string messageId, string html, string csp)
    {
        var total = System.Diagnostics.Stopwatch.StartNew();
        await ShowAsync(messageId, html, csp);
        TimeSpan slowest = TimeSpan.Zero;
        int probes = 0;
        bool Loaded() => _zone.Inbox.Messages.Any(message => BridgeInbox.IsType(message, "frameLoaded") && message.GetProperty("id").GetString() == messageId);
        while (!Loaded() && total.Elapsed < TimeSpan.FromSeconds(30))
        {
            var probe = System.Diagnostics.Stopwatch.StartNew();
            await _zone.ExecuteScriptAsync("document.getElementById('toolbar-reply').textContent");
            slowest = probe.Elapsed > slowest ? probe.Elapsed : slowest;
            probes++;
            await Task.Delay(25);
        }

        await WaitForFrameLoadedAsync(messageId);
        return (slowest, total.Elapsed, probes);
    }

    /// <summary>受信任頁面中郵件框架的位置（CSS 像素）。</summary>
    public async Task<(double Left, double Top, double Width, double Height)> FrameRectAsync(string messageId)
    {
        JsonElement rect = await _zone.EvaluateAsync(
            $"(() => {{ const r = document.querySelector('iframe[data-message-id=\"{messageId}\"]').getBoundingClientRect(); return [r.left, r.top, r.width, r.height]; }})()");
        return (rect[0].GetDouble(), rect[1].GetDouble(), rect[2].GetDouble(), rect[3].GetDouble());
    }

    /// <summary>以 DevTools 協定在指定位置模擬一次滑鼠左鍵點擊；不使用作業系統的輸入，也不會取得焦點。</summary>
    public async Task ClickAsync(double x, double y)
    {
        await _zone.DevTools.CallAsync("Input.dispatchMouseEvent", new { type = "mouseMoved", x, y });
        await _zone.DevTools.CallAsync("Input.dispatchMouseEvent", new { type = "mousePressed", x, y, button = "left", clickCount = 1 });
        await _zone.DevTools.CallAsync("Input.dispatchMouseEvent", new { type = "mouseReleased", x, y, button = "left", clickCount = 1 });
    }
}
