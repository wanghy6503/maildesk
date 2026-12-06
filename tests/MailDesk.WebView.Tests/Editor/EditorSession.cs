using System.Text.Json;
using System.Text.Json.Nodes;
using MailDesk.WebView.Tests.Harness;

namespace MailDesk.WebView.Tests.Editor;

/// <summary>
/// 主機與一個編輯器工作階段之間的對話。所有輸入都透過 DevTools 協定送進頁面（輸入法組字、插入文字、按鍵事件），
/// 不使用作業系統的鍵盤或滑鼠，也不會取得焦點；頁面以焦點模擬認為自己擁有焦點。
/// 每則編輯器訊息都依主機端規則檢查，接受的訊息才會更新主機所知道的修訂編號。
/// </summary>
public sealed class EditorSession
{
    /// <summary>注音輸入法輸入各字時，組字區依序顯示的內容（聲調鍵即選字）。</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Zhuyin = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["中"] = ["ㄓ", "ㄓㄨ", "ㄓㄨㄥ"],
        ["文"] = ["ㄨ", "ㄨㄣ", "ㄨㄣˊ"],
        ["你"] = ["ㄋ", "ㄋㄧ", "ㄋㄧˇ"],
        ["好"] = ["ㄏ", "ㄏㄠ", "ㄏㄠˇ"],
        ["字"] = ["ㄗ", "ㄗˋ"],
        ["一"] = ["ㄧ"],
        ["粗"] = ["ㄘ", "ㄘㄨ"],
    };

    /// <summary>主機提供的介面文字（測試用的英文）。</summary>
    public static JsonObject Strings() => new()
    {
        ["quoteExpand"] = "Show quoted text",
        ["quoteCollapse"] = "Hide quoted text",
        ["quoteRemove"] = "Remove quoted text",
        ["quoteMakeEditable"] = "Edit quoted text",
        ["quoteUnavailable"] = "The original message is not available",
        ["variablePlaceholder"] = "Template field {name}",
        ["imageAlt"] = "Image: {alt}",
    };

    private readonly WebZone _zone;
    private readonly List<JsonElement> _accepted = [];
    private readonly List<(JsonElement Message, string Reason)> _rejected = [];
    private int _processed;
    private int _requests;
    private long _revision;

    private EditorSession(WebZone zone, string id)
    {
        _zone = zone;
        Id = id;
    }

    public string Id { get; }

    /// <summary>主機已接受的最新修訂；讀取前先處理已到達的訊息，送出的請求才不會帶著過期的修訂。</summary>
    public long Revision
    {
        get
        {
            Pump();
            return _revision;
        }
    }

    public IReadOnlyList<JsonElement> Accepted
    {
        get
        {
            Pump();
            return [.. _accepted];
        }
    }

    public IReadOnlyList<(JsonElement Message, string Reason)> RejectedByHost
    {
        get
        {
            Pump();
            return [.. _rejected];
        }
    }

    /// <summary>編輯器回報的文件變更（changed）。</summary>
    public IReadOnlyList<JsonElement> Changes => [.. Accepted.Where(message => BridgeInbox.IsType(message, "changed"))];

    /// <summary>編輯器拒絕主機訊息時回報的原因。</summary>
    public IReadOnlyList<string> RejectionsByEditor =>
        [.. Accepted.Where(message => BridgeInbox.IsType(message, "rejected")).Select(message => message.GetProperty("reason").GetString()!)];

    /// <summary>載入頁面、送出 init，並讓編輯器取得（模擬的）焦點。</summary>
    public static async Task<EditorSession> OpenAsync(WebZone zone)
    {
        var session = new EditorSession(zone, BridgeEnvelope.NewSessionId());
        await zone.LoadPageAsync(session.Id);
        await session.PostAsync(new JsonObject
        {
            ["type"] = "init",
            ["session"] = session.Id,
            ["format"] = "html",
            ["spellcheck"] = false,
            ["language"] = "zh-Hant-TW",
            ["strings"] = Strings(),
            ["tokens"] = new JsonObject { ["--md-surface-content"] = "#FFFFFF" },
        });
        await zone.DevTools.CallAsync("Emulation.setFocusEmulationEnabled", new { enabled = true });
        // 記錄組字事件，用來確認開始與結束成對出現；只是觀察，不改變編輯器行為
        await zone.ExecuteScriptAsync("""
            (async () => {
              for (let i = 0; i < 100 && !document.querySelector('.ProseMirror'); i++) {
                await new Promise((resolve) => setTimeout(resolve, 20));
              }
              window.__composition = { start: 0, end: 0, events: [] };
              const editable = document.querySelector('.ProseMirror');
              for (const type of ['compositionstart', 'compositionupdate', 'compositionend']) {
                editable.addEventListener(type, (event) => {
                  if (type === 'compositionstart') window.__composition.start++;
                  if (type === 'compositionend') window.__composition.end++;
                  window.__composition.events.push(type + ':' + event.data);
                });
              }
              editable.focus();
            })()
            """);
        await session.WaitForAsync(message => BridgeInbox.IsType(message, "selection") && message.GetProperty("focused").GetBoolean(), "the editor to report focus");
        return session;
    }

    public Task<JsonElement> WaitForAsync(Func<JsonElement, bool> predicate, string description, TimeSpan? timeout = null) =>
        WaitForNewAsync(0, predicate, description, timeout);

    /// <summary>等待第 baseline 則（含）之後第一則符合條件的已接受訊息。條件中不可以再讀取 Accepted。</summary>
    public async Task<JsonElement> WaitForNewAsync(int baseline, Func<JsonElement, bool> predicate, string description, TimeSpan? timeout = null)
    {
        DateTime deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (true)
        {
            Pump();
            for (int index = baseline; index < _accepted.Count; index++)
            {
                if (predicate(_accepted[index]))
                {
                    return _accepted[index];
                }
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Timed out waiting for {description}. Accepted: {string.Join(" | ", _accepted.Select(m => Truncate(m.GetRawText())))}. Rejected by host: {string.Join(" | ", _rejected.Select(r => r.Reason + " " + Truncate(r.Message.GetRawText())))}");
            }

            await Task.Delay(15);
        }
    }

    /// <summary>設定文件並等到編輯器以這個修訂回報變更（代表它已接受這份文件）。</summary>
    public async Task SetDocumentAsync(JsonNode doc)
    {
        long revision = Revision + 1;
        await PostAsync(new JsonObject { ["type"] = "setDocument", ["session"] = Id, ["revision"] = revision, ["doc"] = doc });
        await WaitForAsync(
            message => BridgeInbox.IsType(message, "changed") && message.GetProperty("revision").GetInt64() == revision,
            $"the editor to accept the document at revision {revision}");
    }

    /// <summary>以 HTML 匯入整份文件，傳回匯入的結果回報。</summary>
    public async Task<JsonElement> ImportHtmlAsync(string html)
    {
        long revision = Revision + 1;
        int baseline = Accepted.Count;
        await PostAsync(new JsonObject { ["type"] = "importHtml", ["session"] = Id, ["revision"] = revision, ["html"] = html });
        await WaitForNewAsync(baseline, message => BridgeInbox.IsType(message, "changed") && message.GetProperty("revision").GetInt64() == revision, $"the import at revision {revision}");
        return await WaitForNewAsync(baseline, message => BridgeInbox.IsType(message, "importReport"), "the import report");
    }

    /// <summary>要求目前的內容；編輯器拒絕（例如修訂已經過期）時傳回 null。</summary>
    public async Task<JsonElement?> TryRequestContentAsync()
    {
        string requestId = $"request-{++_requests}";
        long revision = Revision;
        int baseline = _accepted.Count;
        await PostAsync(new JsonObject { ["type"] = "requestContent", ["session"] = Id, ["revision"] = revision, ["requestId"] = requestId });
        JsonElement reply = await WaitForNewAsync(
            baseline,
            message => (BridgeInbox.IsType(message, "content") && message.GetProperty("requestId").GetString() == requestId)
                || (BridgeInbox.IsType(message, "rejected") && message.GetProperty("rejectedType").GetString() == "requestContent"),
            $"content for {requestId}");
        return BridgeInbox.IsType(reply, "content") ? reply : null;
    }

    public async Task<JsonElement> RequestContentAsync() =>
        await TryRequestContentAsync() ?? throw new InvalidOperationException($"The editor rejected the content request: {string.Join(", ", RejectionsByEditor)}.");

    /// <summary>讀出選取的範圍與文字（requestSelection）；編輯器拒絕時傳回 null。</summary>
    public async Task<JsonElement?> TryRequestSelectionAsync()
    {
        string requestId = $"select-{++_requests}";
        long revision = Revision;
        int baseline = _accepted.Count;
        await PostAsync(new JsonObject { ["type"] = "requestSelection", ["session"] = Id, ["revision"] = revision, ["requestId"] = requestId });
        JsonElement reply = await WaitForNewAsync(
            baseline,
            message => (BridgeInbox.IsType(message, "selectedText") && message.GetProperty("requestId").GetString() == requestId)
                || (BridgeInbox.IsType(message, "rejected") && message.GetProperty("rejectedType").GetString() == "requestSelection"),
            $"the selection for {requestId}");
        return BridgeInbox.IsType(reply, "selectedText") ? reply : null;
    }

    /// <summary>
    /// 以撰寫助手的命令取代讀出的範圍，等到編輯器以文件變更（接受）或拒絕回覆；傳回拒絕的原因，接受時傳回 null。
    /// </summary>
    public async Task<string?> ReplaceRangeAsync(JsonElement range, string text)
    {
        int baseline = _accepted.Count;
        await RunCommandAsync("replaceRange", new JsonObject
        {
            ["range"] = range.GetProperty("requestId").GetString(),
            ["expected"] = range.GetProperty("text").GetString(),
            ["text"] = text,
        });
        JsonElement reply = await WaitForNewAsync(
            baseline,
            message => BridgeInbox.IsType(message, "changed") || (BridgeInbox.IsType(message, "rejected") && message.GetProperty("rejectedType").GetString() == "runCommand"),
            "the replacement to be applied or refused");
        return BridgeInbox.IsType(reply, "rejected") ? reply.GetProperty("reason").GetString() : null;
    }

    /// <summary>以 DOM 選取選起第一個含有指定文字的文字節點中的那段文字，並等編輯器讀入新的選取。</summary>
    public async Task SelectTextAsync(string needle)
    {
        string json = JsonSerializer.Serialize(needle);
        JsonElement selected = await _zone.EvaluateAsync($$"""
            (() => {
              const walker = document.createTreeWalker(document.querySelector('.ProseMirror'), NodeFilter.SHOW_TEXT);
              for (let node = walker.nextNode(); node; node = walker.nextNode()) {
                const index = node.data.indexOf({{json}});
                if (index >= 0) { getSelection().setBaseAndExtent(node, index, node, index + {{json}}.length); return true; }
              }
              return false;
            })()
            """);
        Assert.True(selected.GetBoolean(), $"Text '{needle}' was not found in the editor.");
        await Task.Delay(150);
    }

    public Task RunCommandAsync(string command, JsonObject? args = null)
    {
        var message = new JsonObject { ["type"] = "runCommand", ["session"] = Id, ["revision"] = Revision, ["command"] = command };
        if (args is not null)
        {
            message["args"] = args;
        }

        return PostAsync(message);
    }

    public Task PostAsync(JsonNode message) => _zone.PostJsonAsync(message.ToJsonString());

    /// <summary>
    /// 等待文件變成符合條件的內容：等到變更停止（150 毫秒內沒有新的 changed）後再讀取內容，
    /// 避免讀取請求因為還在進行的變更而過期。
    /// </summary>
    public async Task<JsonElement> WaitForDocumentAsync(Func<JsonElement, bool> predicate, string description)
    {
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        JsonElement? last = null;
        while (DateTime.UtcNow < deadline)
        {
            await WaitForQuietAsync();
            JsonElement? content = await TryRequestContentAsync();
            if (content is JsonElement reply)
            {
                last = reply.GetProperty("doc");
                if (predicate(last.Value))
                {
                    return last.Value;
                }
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"Timed out waiting for {description}. Last document: {last?.GetRawText()}");
    }

    /// <summary>等到 150 毫秒內沒有新的文件變更。</summary>
    public async Task WaitForQuietAsync()
    {
        int count = Changes.Count;
        DateTime quietSince = DateTime.UtcNow;
        while (DateTime.UtcNow - quietSince < TimeSpan.FromMilliseconds(150))
        {
            await Task.Delay(25);
            int now = Changes.Count;
            if (now != count)
            {
                count = now;
                quietSince = DateTime.UtcNow;
            }
        }
    }

    /// <summary>以 DOM 選取把游標放在第一個含有指定文字的文字節點中，並等編輯器讀入新的選取。</summary>
    public async Task PlaceCaretAsync(string needle, int offsetAfterNeedleStart)
    {
        string json = JsonSerializer.Serialize(needle);
        JsonElement placed = await _zone.EvaluateAsync($$"""
            (() => {
              const walker = document.createTreeWalker(document.querySelector('.ProseMirror'), NodeFilter.SHOW_TEXT);
              for (let node = walker.nextNode(); node; node = walker.nextNode()) {
                const index = node.data.indexOf({{json}});
                if (index >= 0) { getSelection().collapse(node, index + {{offsetAfterNeedleStart}}); return true; }
              }
              return false;
            })()
            """);
        Assert.True(placed.GetBoolean(), $"Text '{needle}' was not found in the editor.");
        // 編輯器在 selectionchange 事件中讀入 DOM 選取；選取狀態的回報節流到每 100 毫秒一次
        await Task.Delay(150);
    }

    /// <summary>以注音輸入法的方式輸入一串字：組字區逐步更新，最後一次確定送出。</summary>
    public async Task ComposeAsync(string characters, Func<Task>? whileComposing = null)
    {
        string committed = string.Empty;
        foreach (char character in characters)
        {
            foreach (string step in Zhuyin[character.ToString()])
            {
                await SetCompositionAsync(committed + step);
            }

            committed += character;
            await SetCompositionAsync(committed);
        }

        if (whileComposing is not null)
        {
            await whileComposing();
        }

        await _zone.DevTools.CallAsync("Input.insertText", new { text = committed });
    }

    public Task SetCompositionAsync(string text) =>
        _zone.DevTools.CallAsync("Input.imeSetComposition", new { text, selectionStart = text.Length, selectionEnd = text.Length });

    /// <summary>以空字串取代組字內容，等同使用者按 Esc 取消組字。</summary>
    public Task CancelCompositionAsync() =>
        _zone.DevTools.CallAsync("Input.imeSetComposition", new { text = string.Empty, selectionStart = 0, selectionEnd = 0 });

    /// <summary>一般（非輸入法）打字：每個字元送出按下與放開事件。</summary>
    public async Task TypeAsync(string text)
    {
        foreach (char character in text)
        {
            string key = character.ToString();
            await _zone.DevTools.CallAsync("Input.dispatchKeyEvent", new { type = "keyDown", key, text = key, unmodifiedText = key });
            await _zone.DevTools.CallAsync("Input.dispatchKeyEvent", new { type = "keyUp", key });
        }
    }

    public async Task PressEnterAsync()
    {
        await _zone.DevTools.CallAsync("Input.dispatchKeyEvent", new { type = "keyDown", key = "Enter", code = "Enter", windowsVirtualKeyCode = 13, nativeVirtualKeyCode = 13, text = "\r", unmodifiedText = "\r" });
        await _zone.DevTools.CallAsync("Input.dispatchKeyEvent", new { type = "keyUp", key = "Enter", code = "Enter", windowsVirtualKeyCode = 13, nativeVirtualKeyCode = 13 });
    }

    /// <summary>頁面中觀察到的組字事件：開始次數、結束次數與完整順序。</summary>
    public async Task<(int Start, int End, string Events)> CompositionEventsAsync()
    {
        JsonElement state = await _zone.EvaluateAsync("[window.__composition.start, window.__composition.end, window.__composition.events.join(' | ')]");
        return (state[0].GetInt32(), state[1].GetInt32(), state[2].GetString() ?? string.Empty);
    }

    /// <summary>以合成的 paste 事件送入剪貼簿內容（不使用系統剪貼簿，避免影響這台桌面的使用者）。</summary>
    public Task PasteAsync(string? html, string? text)
    {
        string script = $$"""
            (() => {
              const data = new DataTransfer();
              const html = {{JsonSerializer.Serialize(html)}};
              const text = {{JsonSerializer.Serialize(text)}};
              if (html !== null) data.setData('text/html', html);
              if (text !== null) data.setData('text/plain', text);
              document.querySelector('.ProseMirror').dispatchEvent(new ClipboardEvent('paste', { clipboardData: data, bubbles: true, cancelable: true }));
            })()
            """;
        return _zone.ExecuteScriptAsync(script);
    }

    private static string Truncate(string text) => text.Length <= 400 ? text : text[..400] + "…";

    private void Pump()
    {
        IReadOnlyList<JsonElement> messages = _zone.Inbox.Messages;
        for (; _processed < messages.Count; _processed++)
        {
            JsonElement message = messages[_processed];
            string? reason = EditorProtocol.Validate(message, Id, _revision);
            if (reason is null)
            {
                _accepted.Add(message);
                if (BridgeInbox.IsType(message, "changed"))
                {
                    _revision = message.GetProperty("revision").GetInt64();
                }
            }
            else
            {
                _rejected.Add((message, reason));
            }
        }
    }
}
