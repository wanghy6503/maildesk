using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using MailDesk.WebView.Tests.Harness;

namespace MailDesk.WebView.Tests.Reader;

/// <summary>
/// 主機與一個閱讀頁工作階段之間的對話：送出介面字串與討論串、等待框架載入，並以主機端規則檢查每則頁面訊息。
/// 頁面不回報框架的載入；框架元素的 data-frame-state 在框架文件載入後變成 loaded，測試從頁面讀取它。
/// </summary>
public sealed class ReaderSession
{
    /// <summary>測試顯示的討論串識別。</summary>
    public const string ThreadId = "t1";

    private static readonly Lazy<string> InitTemplate = new(() => File.ReadAllText(
        Path.Combine(WebAssets.RepositoryRoot, "src", "web", "src", "reader", "fixtures", "host.init.json")));

    private readonly WebZone _zone;
    private readonly List<JsonObject> _cards = [];
    private long _revision;

    private ReaderSession(WebZone zone, string id)
    {
        _zone = zone;
        Id = id;
    }

    public string Id { get; }

    /// <summary>
    /// 載入閱讀頁並送出 init。介面字串取自協定的範例檔，因此受信任頁面的標題是 <see cref="ReadingSandboxTests.TrustedPageTitle"/>。
    /// </summary>
    public static async Task<ReaderSession> OpenAsync(WebZone zone)
    {
        var session = new ReaderSession(zone, BridgeEnvelope.NewSessionId());
        await zone.LoadPageAsync(session.Id);
        await session.SendAsync(JsonNode.Parse(InitTemplate.Value)!.AsObject());
        return session;
    }

    /// <summary>送出一則主機訊息：加上這個工作階段與下一個修訂編號。</summary>
    public Task SendAsync(JsonObject message)
    {
        _revision++;
        message["session"] = Id;
        message["revision"] = _revision;
        return _zone.PostJsonAsync(message.ToJsonString());
    }

    /// <summary>在討論串中加入（或取代）一封以框架顯示的郵件，並送出整個討論串；已顯示的郵件沒有改變，頁面保留它們的框架。</summary>
    public Task ShowAsync(string messageId, string html, string csp)
    {
        _cards.RemoveAll(card => card["messageId"]?.GetValue<string>() == messageId);
        _cards.Add(ReaderCards.Frame(messageId, html, csp));
        return SendThreadAsync();
    }

    /// <summary>以這些卡片取代整個討論串。</summary>
    public Task ShowThreadAsync(IEnumerable<JsonObject> cards)
    {
        _cards.Clear();
        _cards.AddRange(cards);
        return SendThreadAsync();
    }

    public async Task WaitForFrameLoadedAsync(string messageId, TimeSpan? timeout = null)
    {
        var stopwatch = Stopwatch.StartNew();
        TimeSpan limit = timeout ?? TimeSpan.FromSeconds(20);
        while (await FrameStateAsync(messageId) != "loaded")
        {
            if (stopwatch.Elapsed > limit)
            {
                throw new TimeoutException($"Timed out waiting for message frame '{messageId}' to load.");
            }

            await Task.Delay(25);
        }
    }

    /// <summary>郵件框架的狀態：blank（剛插入）、loading（已指定框架文件）、loaded（框架文件已載入）；沒有框架時是空字串。</summary>
    public async Task<string> FrameStateAsync(string messageId) =>
        (await _zone.EvaluateAsync(FrameStateScript(messageId))).GetString() ?? string.Empty;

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
    /// 顯示一封郵件，並在框架載入前不斷要求受信任頁面執行一小段指令碼（讀取框架的狀態），
    /// 傳回最慢的一次回應時間：這段時間內受信任頁面的介面無法回應使用者。
    /// </summary>
    public async Task<(TimeSpan Slowest, TimeSpan Loaded, int Probes)> ShowAndMeasureResponsivenessAsync(string messageId, string html, string csp)
    {
        var total = Stopwatch.StartNew();
        await ShowAsync(messageId, html, csp);
        TimeSpan slowest = TimeSpan.Zero;
        int probes = 0;
        string state = string.Empty;
        while (state != "loaded" && total.Elapsed < TimeSpan.FromSeconds(30))
        {
            var probe = Stopwatch.StartNew();
            state = await FrameStateAsync(messageId);
            slowest = probe.Elapsed > slowest ? probe.Elapsed : slowest;
            probes++;
            await Task.Delay(25);
        }

        TimeSpan loaded = total.Elapsed;
        await WaitForFrameLoadedAsync(messageId);
        return (slowest, loaded, probes);
    }

    /// <summary>受信任頁面中郵件框架的位置（CSS 像素）。</summary>
    public async Task<(double Left, double Top, double Width, double Height)> FrameRectAsync(string messageId)
    {
        JsonElement rect = await _zone.EvaluateAsync(
            $"(() => {{ const r = document.querySelector('iframe[data-message-id=\"{messageId}\"]').getBoundingClientRect(); return [r.left, r.top, r.width, r.height]; }})()");
        return (rect[0].GetDouble(), rect[1].GetDouble(), rect[2].GetDouble(), rect[3].GetDouble());
    }

    /// <summary>
    /// 在框架文件中含有 <paramref name="marker"/> 的郵件框架內求值。受信任頁面讀不到沙箱框架的內容，
    /// 因此以 DevTools 協定附加到框架自己的目標；這只是測試的觀察手段，頁面與框架都不會知道。
    /// </summary>
    public async Task<JsonElement> EvaluateInFrameAsync(string marker, string expression)
    {
        string quoted = JsonSerializer.Serialize(marker);
        JsonElement targets = await _zone.DevTools.CallAsync("Target.getTargets");
        foreach (JsonElement target in targets.GetProperty("targetInfos").EnumerateArray())
        {
            if (target.GetProperty("type").GetString() != "iframe")
            {
                continue;
            }

            JsonElement attached = await _zone.DevTools.CallAsync("Target.attachToTarget", new { targetId = target.GetProperty("targetId").GetString(), flatten = true });
            string session = attached.GetProperty("sessionId").GetString() ?? string.Empty;
            try
            {
                JsonElement evaluated = await _zone.DevTools.CallAsync(
                    "Runtime.evaluate",
                    new { expression = $"document.body !== null && document.body.textContent.includes({quoted}) ? JSON.stringify({expression}) : null", returnByValue = true },
                    session);
                if (evaluated.GetProperty("result").GetProperty("value") is { ValueKind: JsonValueKind.String } value)
                {
                    using var document = JsonDocument.Parse(value.GetString() ?? "null");
                    return document.RootElement.Clone();
                }
            }
            finally
            {
                await _zone.DevTools.CallAsync("Target.detachFromTarget", new { sessionId = session });
            }
        }

        throw new InvalidOperationException($"No message frame contains '{marker}'.");
    }

    /// <summary>把受信任頁面中的一個元素捲到可見範圍內，傳回它的中心點（CSS 像素）。</summary>
    public async Task<(double X, double Y)> CenterOfAsync(string selector)
    {
        string quoted = JsonSerializer.Serialize(selector);
        JsonElement point = await _zone.EvaluateAsync(
            $"(() => {{ const e = document.querySelector({quoted}); e.scrollIntoView({{ block: 'center' }}); const r = e.getBoundingClientRect(); return [r.left + r.width / 2, r.top + r.height / 2]; }})()");
        return (point[0].GetDouble(), point[1].GetDouble());
    }

    /// <summary>以 DevTools 協定在指定位置模擬一次滑鼠左鍵點擊；不使用作業系統的輸入，也不會取得焦點。</summary>
    public async Task ClickAsync(double x, double y)
    {
        await _zone.DevTools.CallAsync("Input.dispatchMouseEvent", new { type = "mouseMoved", x, y });
        await _zone.DevTools.CallAsync("Input.dispatchMouseEvent", new { type = "mousePressed", x, y, button = "left", clickCount = 1 });
        await _zone.DevTools.CallAsync("Input.dispatchMouseEvent", new { type = "mouseReleased", x, y, button = "left", clickCount = 1 });
    }

    private static string FrameStateScript(string messageId) =>
        $"(() => {{ const f = document.querySelector('iframe[data-message-id=\"{messageId}\"]'); return f === null ? '' : (f.dataset.frameState ?? ''); }})()";

    private Task SendThreadAsync() => SendAsync(new JsonObject
    {
        ["type"] = "showThread",
        ["threadId"] = ThreadId,
        ["hidden"] = null,
        ["items"] = new JsonArray([.. _cards.Select(card => card.DeepClone())]),
    });
}
