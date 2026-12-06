using System.Text.Json;
using System.Text.Json.Nodes;
using MailDesk.Presentation.Compose.Editor;

namespace MailDesk.Presentation.Tests.Compose.Editor;

/// <summary>只在測試推進時前進的時間；到期的計時器在推進的執行緒上依到期的順序同步執行。</summary>
internal sealed class ManualTimers : TimeProvider
{
    private readonly List<ManualTimer> _timers = [];

    public TimeSpan Now { get; private set; }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Now.Ticks;

    public int ActiveTimers => _timers.Count(timer => timer.Due is not null);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        timer.Change(dueTime, period);
        _timers.Add(timer);
        return timer;
    }

    public void Advance(TimeSpan duration)
    {
        TimeSpan end = Now + duration;
        while (_timers.Where(timer => timer.Due <= end).OrderBy(timer => timer.Due).FirstOrDefault() is { } next)
        {
            Now = next.Due!.Value;
            next.Due = null;
            next.Callback(next.State);
        }

        Now = end;
    }

    private sealed class ManualTimer(ManualTimers owner, TimerCallback callback, object? state) : ITimer
    {
        public TimerCallback Callback { get; } = callback;

        public object? State { get; } = state;

        public TimeSpan? Due { get; set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            Due = dueTime == Timeout.InfiniteTimeSpan ? null : owner.Now + dueTime;
            return true;
        }

        public void Dispose() => Due = null;

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>
/// 模擬編輯器頁面：記錄主機送出的每則訊息，並依協定的最小行為產生回應，回應排隊到 <see cref="Flush"/> 才送回（與瀏覽器一樣是非同步的）。
/// 預設的行為：界線與未知型別以 <c>unknown-type</c> 拒絕；<c>setDocument</c> 與 <c>importHtml</c> 回報來源為主機的 <c>changed</c>（匯入另外回報 <c>importReport</c>）；
/// <c>requestContent</c> 回覆 <c>content</c>；修訂的先後依協定檢查；<see cref="Composing"/> 時拒絕會改變或讀取文件的訊息。
/// </summary>
internal sealed class SimulatedEditorPage : IComposeEditorPage
{
    private readonly Queue<string> _outgoing = new();

    public bool IsAvailable { get; set; } = true;

    public List<string> Loads { get; } = [];

    public List<JsonObject> Received { get; } = [];

    public int FocusRequests { get; private set; }

    /// <summary>不回應任何訊息（模擬沒有回應的頁面）。</summary>
    public bool Silent { get; set; }

    public bool Composing { get; set; }

    /// <summary>編輯器目前的修訂；測試可以直接改變它來模擬使用者的編輯（並以 <see cref="UserEdit"/> 回報）。</summary>
    public long Revision { get; set; }

    public string Format { get; private set; } = "html";

    /// <summary>決定一個命令的結果：傳回拒絕的原因，或 <see langword="null"/> 表示執行（不改變文件）。</summary>
    public Func<JsonObject, string?> CommandOutcome { get; set; } = _ => null;

    /// <summary>決定一份文件是否被接受。</summary>
    public Func<JsonNode?, bool> AcceptDocument { get; set; } = _ => true;

    /// <summary><c>requestSelection</c> 回覆的文字。</summary>
    public string SelectionText { get; set; } = "selected";

    /// <summary><c>requestSelection</c> 回覆的是整份內文。</summary>
    public bool SelectionWhole { get; set; }

    public string? Session => Loads.Count == 0 ? null : Loads[^1];

    public event EventHandler? Available;

    public event EventHandler<ComposeEditorPageLost>? Lost;

    public event EventHandler<ComposeEditorPageMessage>? MessageReceived;

    public int MessageHandlerCount => MessageReceived?.GetInvocationList().Length ?? 0;

    public int AvailableHandlerCount => Available?.GetInvocationList().Length ?? 0;

    public int LostHandlerCount => Lost?.GetInvocationList().Length ?? 0;

    public IEnumerable<JsonObject> ReceivedOfType(string type) => Received.Where(message => (string?)message["type"] == type);

    public void Load(string session)
    {
        Loads.Add(session);
        Revision = 0;
        Format = "html";
    }

    public bool Post(string json)
    {
        if (!IsAvailable)
        {
            return false;
        }

        JsonObject message = JsonNode.Parse(json)!.AsObject();
        Received.Add(message);
        if (!Silent)
        {
            Respond(message);
        }

        return true;
    }

    public void FocusContent() => FocusRequests++;

    public void RaiseAvailable() => Available?.Invoke(this, EventArgs.Empty);

    public void RaiseLost(ComposeEditorPageLossReason reason) => Lost?.Invoke(this, new ComposeEditorPageLost(reason));

    /// <summary>頁面送出一則訊息（加上目前的工作階段，除非已經有）。</summary>
    public void Send(object message) => Enqueue(JsonSerializer.SerializeToNode(message)!.AsObject());

    public void SendRaw(string json, params string[] paths) => MessageReceived?.Invoke(this, new ComposeEditorPageMessage(json, paths));

    public void Ready() => Send(new { type = "ready" });

    /// <summary>使用者編輯：修訂加一並回報。</summary>
    public void UserEdit()
    {
        Revision++;
        Send(new { type = "changed", revision = Revision, origin = "user" });
    }

    /// <summary>回報輸入法組字開始或結束。</summary>
    public void Composition(bool composing) => Send(new { type = "composition", composing });

    /// <summary>送回所有排隊的回應，直到沒有新的回應。</summary>
    public void Flush()
    {
        while (_outgoing.TryDequeue(out string? json))
        {
            MessageReceived?.Invoke(this, new ComposeEditorPageMessage(json, []));
        }
    }

    /// <summary>載入頁面並完成初始化（ready、init、界線）。</summary>
    public void LoadAndInitialize()
    {
        Ready();
        Flush();
    }

    private void Enqueue(JsonObject message)
    {
        if (!message.ContainsKey("session") && Session is { } session)
        {
            message["session"] = session;
        }

        _outgoing.Enqueue(message.ToJsonString());
    }

    private void Reject(string reason, string? type) => Send(new { type = "rejected", reason, rejectedType = type });

    private void Respond(JsonObject message)
    {
        string type = (string)message["type"]!;
        if (type.StartsWith("barrier-", StringComparison.Ordinal)
            || type is not ("init" or "setDocument" or "importHtml" or "runCommand" or "requestContent" or "requestSelection" or "setQuoteDisplay" or "setImageSources" or "setLocked" or "focus"))
        {
            Reject("unknown-type", type);
            return;
        }

        if ((string?)message["session"] != Session)
        {
            Reject("wrong-session", type);
            return;
        }

        if (type == "init")
        {
            return;
        }

        if (type is "setDocument" or "importHtml" or "runCommand" or "requestContent" or "requestSelection")
        {
            if (Composing)
            {
                Reject("composing", type);
                return;
            }

            long revision = (long)message["revision"]!;
            bool replaces = type is "setDocument" or "importHtml";
            if (replaces ? revision <= Revision : revision < Revision)
            {
                Reject("stale-revision", type);
                return;
            }

            if (!replaces && revision > Revision)
            {
                Reject("invalid-payload", type);
                return;
            }

            switch (type)
            {
                case "setDocument" when !AcceptDocument(message["doc"]):
                    Reject("invalid-payload", type);
                    return;
                case "setDocument":
                case "importHtml":
                    Revision = revision;
                    Send(new { type = "changed", revision, origin = "host" });
                    if (type == "importHtml")
                    {
                        Send(new { type = "importReport", flattenedTables = 1, droppedImages = 0, droppedElements = 2 });
                    }

                    return;
                case "runCommand":
                    if (CommandOutcome(message) is { } reason)
                    {
                        Reject(reason, type);
                        return;
                    }

                    if ((string?)message["command"] is "convertToPlain" or "convertToHtml")
                    {
                        Format = (string?)message["command"] == "convertToPlain" ? "plain" : "html";
                        Revision++;
                        Send(new { type = "changed", revision = Revision, origin = "host" });
                    }

                    return;
                case "requestSelection":
                    Send(new
                    {
                        type = "selectedText",
                        requestId = (string)message["requestId"]!,
                        revision = Revision,
                        from = 1,
                        to = 1 + SelectionText.Length,
                        text = SelectionText,
                        whole = SelectionWhole,
                    });
                    return;
                default:
                    Send(new
                    {
                        type = "content",
                        requestId = (string)message["requestId"]!,
                        revision = Revision,
                        doc = new { type = "doc", content = new[] { new { type = "paragraph" } } },
                        html = "<div dir=\"auto\"></div>",
                        text = string.Empty,
                        userText = string.Empty,
                        unfilledVariables = 0,
                    });
                    return;
            }
        }
    }
}

/// <summary>建立連線與模擬頁面，並記錄連線引發的事件。</summary>
internal sealed class EditorHarness : IDisposable
{
    public EditorHarness(ComposeEditorOptions? options = null)
    {
        Connection = new ComposeEditorConnection(
            Page,
            options ?? new ComposeEditorOptions
            {
                Language = "zh-TW",
                Tokens = () => new Dictionary<string, string>
                {
                    ["--md-surface-content"] = "#FFFFFF",
                    ["--md-motion-duration-fast"] = "120ms",
                    ["--md-motion-ease-standard"] = "cubic-bezier(0.2, 0, 0, 1)",
                },
            },
            Time,
            context: null);
        Connection.Ready += (_, _) => ReadyCount++;
        Connection.PageLost += (_, e) => Losses.Add(e.Reason);
        Connection.Changed += (_, e) => Changes.Add(e);
        Connection.Diagnostic += (_, e) => Diagnostics.Add(e);
    }

    public SimulatedEditorPage Page { get; } = new();

    public ManualTimers Time { get; } = new();

    public ComposeEditorConnection Connection { get; }

    public int ReadyCount { get; private set; }

    public List<ComposeEditorPageLossReason> Losses { get; } = [];

    public List<ComposeEditorChange> Changes { get; } = [];

    public List<ComposeEditorDiagnostic> Diagnostics { get; } = [];

    /// <summary>開始一份草稿並完成初始化。</summary>
    public void StartReady(ComposeEditorFormat format = ComposeEditorFormat.Html)
    {
        Connection.Start(format);
        Page.LoadAndInitialize();
        Assert.True(Connection.IsReady);
    }

    public void Dispose() => Connection.Dispose();
}
