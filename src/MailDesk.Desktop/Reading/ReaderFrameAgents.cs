using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;

namespace MailDesk.Desktop.Reading;

/// <summary>
/// 把信內尋找的代理放進每一份郵件框架文件。
/// </summary>
/// <remarks>
/// <para>
/// 郵件框架是不授與任何能力的沙箱（不能執行指令碼、來源不透明、在受信任頁面以外的程序），受信任頁面讀不到它的內容，
/// 瀏覽器的 <c>ExecuteScriptAsync</c> 在這種框架中也不會執行。尋找因此由主機以開發者工具協定把代理放進框架文件自己的
/// 隔離環境：郵件內容依然不能執行任何指令碼，也碰不到代理的變數；代理只以 CSS 自訂醒目提示標示命中，並以
/// <c>postMessage</c> 把命中數與位置交給受信任頁面（帶目前頁面的工作階段當作權杖，訊息只送往受信任頁面的來源）。
/// </para>
/// <para>
/// 自動附加到每一個郵件框架的目標（獨立程序的框架各是一個目標），在附加時與之後每次框架導覽到 <c>about:srcdoc</c>
/// 時注入；框架與受信任頁面同一個程序時，改由頂層目標的框架導覽事件注入。同一份文件重複注入不會安裝第二次。
/// 協定只用來注入，不攔截、不改變任何導覽與請求，也不讀取郵件內容。只能在介面執行緒上使用。
/// </para>
/// </remarks>
internal sealed class ReaderFrameAgents
{
    /// <summary>代理在閱讀頁資產資料夾中的檔名；網頁資產建置時產生。</summary>
    public const string FileName = "find-agent.js";

    /// <summary>代理所在的隔離環境名稱。</summary>
    private const string WorldName = "maildesk-find";

    private readonly CoreWebView2 _core;
    private readonly string _source;
    private readonly ILogger _logger;

    /// <param name="core">閱讀區的瀏覽器；在第一次導覽之前建立。</param>
    /// <param name="source">代理的指令碼（<see cref="FileName"/> 的內容）。</param>
    /// <param name="logger">日誌。</param>
    public ReaderFrameAgents(CoreWebView2 core, string source, ILogger logger)
    {
        _core = core;
        _source = source;
        _logger = logger;
        core.GetDevToolsProtocolEventReceiver("Target.attachedToTarget").DevToolsProtocolEventReceived += OnAttached;
        core.GetDevToolsProtocolEventReceiver("Page.frameNavigated").DevToolsProtocolEventReceived += OnFrameNavigated;
    }

    /// <summary>目前頁面的工作階段；代理以它作為權杖。頁面每次載入時設定。</summary>
    public string? Session { get; set; }

    /// <summary>從資產資料夾讀取代理；檔案不存在時傳回 <see langword="null"/>（信內尋找無法使用，閱讀照常）。</summary>
    public static string? ReadSource(string assetFolder)
    {
        string path = Path.Combine(assetFolder, FileName);
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>開始自動附加到框架的目標並接收頂層的框架導覽事件。</summary>
    public async Task StartAsync()
    {
        try
        {
            await _core.CallDevToolsProtocolMethodAsync("Page.enable", "{}");
            await _core.CallDevToolsProtocolMethodAsync("Target.setAutoAttach", JsonSerializer.Serialize(new { autoAttach = true, waitForDebuggerOnStart = false, flatten = true }));
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or ArgumentException)
        {
            ReaderFindLog.AgentsNotStarted(_logger, exception.GetType().Name);
        }
    }

    private void OnAttached(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs args)
    {
        // 只處理頂層頁面直接附加的框架目標；郵件框架之內不會再有框架（消毒時已移除）
        if (!string.IsNullOrEmpty(args.SessionId))
        {
            return;
        }

        using JsonDocument document = JsonDocument.Parse(args.ParameterObjectAsJson);
        JsonElement root = document.RootElement;
        if (!root.TryGetProperty("sessionId", out JsonElement session)
            || !root.TryGetProperty("targetInfo", out JsonElement target)
            || target.GetProperty("type").GetString() != "iframe"
            || session.GetString() is not { Length: > 0 } sessionId
            || target.GetProperty("targetId").GetString() is not { Length: > 0 } frameId)
        {
            return;
        }

        _ = AttachAsync(sessionId, frameId);
    }

    private void OnFrameNavigated(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs args)
    {
        using JsonDocument document = JsonDocument.Parse(args.ParameterObjectAsJson);
        if (!document.RootElement.TryGetProperty("frame", out JsonElement frame)
            || frame.GetProperty("url").GetString() != "about:srcdoc"
            || frame.GetProperty("id").GetString() is not { Length: > 0 } frameId)
        {
            return;
        }

        // 獨立程序的框架在自己的目標中導覽；同一程序的框架在頂層目標中，是有上層框架的框架
        string? sessionId = string.IsNullOrEmpty(args.SessionId) ? null : args.SessionId;
        if (sessionId is null && !frame.TryGetProperty("parentId", out _))
        {
            return;
        }

        _ = InjectAsync(sessionId, frameId);
    }

    private async Task AttachAsync(string sessionId, string frameId)
    {
        try
        {
            await _core.CallDevToolsProtocolMethodForSessionAsync(sessionId, "Page.enable", "{}");
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or ArgumentException)
        {
            // 框架在附加之後立刻被移除
            LogNotInjected(exception);
            return;
        }

        // 附加時框架的文件可能已經載入完成，之後的導覽由框架導覽事件處理
        await InjectAsync(sessionId, frameId);
    }

    private async Task InjectAsync(string? sessionId, string frameId)
    {
        if (Session is not { } token)
        {
            return;
        }

        string config = JsonSerializer.Serialize(new { token, origin = ReaderBrowser.Origin });
        try
        {
            using JsonDocument world = JsonDocument.Parse(await CallAsync(
                sessionId,
                "Page.createIsolatedWorld",
                JsonSerializer.Serialize(new { frameId, worldName = WorldName })));
            int contextId = world.RootElement.GetProperty("executionContextId").GetInt32();
            await CallAsync(
                sessionId,
                "Runtime.evaluate",
                JsonSerializer.Serialize(new
                {
                    expression = _source + "\n;MailDeskFindAgent.install(" + config + ");",
                    contextId,
                    returnByValue = true,
                    silent = true,
                }));
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or ArgumentException or JsonException or KeyNotFoundException)
        {
            // 框架已被移除或已導覽到其他文件；新的文件會再觸發一次注入
            LogNotInjected(exception);
        }
    }

    private void LogNotInjected(Exception exception)
    {
        if (_logger.IsEnabled(LogLevel.Debug))
        {
            string type = exception.GetType().Name;
            ReaderFindLog.AgentNotInjected(_logger, type);
        }
    }

    private Task<string> CallAsync(string? sessionId, string method, string parameters) => sessionId is null
        ? _core.CallDevToolsProtocolMethodAsync(method, parameters)
        : _core.CallDevToolsProtocolMethodForSessionAsync(sessionId, method, parameters);
}

/// <summary>信內尋找的日誌。只記錄種類與原因，不記錄查詢、郵件內容或網址。</summary>
internal static partial class ReaderFindLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "The find agent was not found in the reader assets; find in conversation is unavailable")]
    public static partial void AgentMissing(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Find in conversation could not watch the message frames ({ExceptionType})")]
    public static partial void AgentsNotStarted(ILogger logger, string exceptionType);

    [LoggerMessage(Level = LogLevel.Debug, Message = "The find agent was not injected into a message frame ({ExceptionType})")]
    public static partial void AgentNotInjected(ILogger logger, string exceptionType);
}
