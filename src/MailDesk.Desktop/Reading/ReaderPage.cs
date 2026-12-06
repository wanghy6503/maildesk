using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;
using MailDesk.DesignSystem.Web;
using MailDesk.Presentation.Reading.Links;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;

namespace MailDesk.Desktop.Reading;

/// <summary>一則通過外框驗證的頁面訊息。</summary>
public sealed class ReaderMessageEventArgs(ReaderMessage message) : EventArgs
{
    public ReaderMessage Message { get; } = message;
}

/// <summary>一則被拒絕的頁面訊息。</summary>
public sealed class ReaderMessageRejectedEventArgs(ReaderMessageRejection rejection) : EventArgs
{
    public ReaderMessageRejection Rejection { get; } = rejection;
}

/// <summary>
/// 一個網頁區上的受信任閱讀頁：已套用閱讀區瀏覽器政策、已載入閱讀頁，並提供一條驗證過的訊息通道。
/// 由 <see cref="ReaderHost.Attach"/> 建立。
/// </summary>
/// <remarks>
/// <para>
/// 網頁區每次建立瀏覽器（第一次載入，或卸載後重新載入）時，套用政策並以新的工作階段載入閱讀頁；
/// 頁面回報就緒（工作階段相符的 <c>ready</c>）時 <see cref="IsReady"/> 變為 <see langword="true"/> 並引發 <see cref="Ready"/>。
/// 每次 <see cref="Ready"/> 都代表一份全新的頁面：呼叫端要送出完整的狀態（介面字串、目前的討論串），先前送出的內容都已不在。
/// 網頁區卸載時 <see cref="IsReady"/> 變回 <see langword="false"/>。
/// </para>
/// <para>
/// 頁面的訊息只接受來自受信任頁面來源、外框正確、型別與欄位已登記、修訂沒有過期的（見 <see cref="ReaderBridge"/>）；
/// 欄位的值由呼叫端驗證。郵件框架不能執行指令碼，也沒有橋接；信內尋找的代理由主機放進框架文件的隔離環境，只與受信任頁面通訊（由 <see cref="ReaderFrameAgents"/> 注入）。
/// </para>
/// <para>
/// 連結（使用者在郵件中按下連結、右鍵選單的「開啟連結」）經過連結確認；右鍵選單以原生選單呈現，複製的動作寫入剪貼簿。
/// 只能在介面執行緒上使用。
/// </para>
/// </remarks>
public sealed class ReaderPage
{
    private readonly WebRegion _region;
    private readonly ReaderBridgeSchema _schema;
    private readonly ReaderAssets _assets;
    private readonly string? _findAgent;
    private readonly LinkConfirmation _links;
    private readonly IReaderContextMenu _contextMenu;
    private readonly ITextClipboard _clipboard;
    private readonly ILogger _logger;
    private CoreWebView2? _core;
    private ReaderBridge? _bridge;
    private ReaderBrowserPolicy? _policy;
    private ReaderFrameAgents? _frameAgents;

    internal ReaderPage(
        WebRegion region,
        WebRegionEnvironmentOptions environment,
        ReaderBridgeSchema schema,
        ReaderAssets assets,
        string? findAgent,
        LinkConfirmation links,
        IReaderContextMenu contextMenu,
        ITextClipboard clipboard,
        ILogger logger)
    {
        _region = region;
        _schema = schema;
        _assets = assets;
        _findAgent = findAgent;
        _links = links;
        _contextMenu = contextMenu;
        _clipboard = clipboard;
        _logger = logger;
        region.EnvironmentOptions = environment;
        region.CoreWebView2Initialized += OnBrowserCreated;
        region.Unloaded += OnRegionUnloaded;
    }

    /// <summary>
    /// 頁面回報就緒，工作階段相符。之後的每一次都是重新載入的全新頁面。
    /// 這個事件與 <see cref="MessageReceived"/> 都在瀏覽器的事件處理常式中依收到的順序引發：處理常式中可以呼叫 <see cref="Post"/>，
    /// 但不要同步等待瀏覽器或開啟對話框，需要時排到處理常式結束之後。
    /// </summary>
    public event EventHandler? Ready;

    /// <summary>頁面送來一則通過外框驗證的訊息（<c>ready</c> 以外）。欄位的值由處理常式驗證。</summary>
    public event EventHandler<ReaderMessageEventArgs>? MessageReceived;

    /// <summary>頁面送來的一則訊息被拒絕（已記錄在日誌）。</summary>
    public event EventHandler<ReaderMessageRejectedEventArgs>? MessageRejected;

    /// <summary>承載閱讀頁的網頁區。</summary>
    public WebRegion Region => _region;

    /// <summary>頁面已就緒，<see cref="Post"/> 會送出。</summary>
    public bool IsReady { get; private set; }

    /// <summary>目前這一次載入的工作階段識別碼；還沒載入或已卸載時為 <see langword="null"/>。</summary>
    public string? Session => _bridge?.Session;

    /// <summary>
    /// 目前顯示的內容有郵件在垃圾郵件中。成立時連結確認不提供「這個網域不再詢問」，已設為不再詢問的網域也照樣確認。
    /// 瀏覽器不回報連結在哪一封郵件的框架中，所以以整個顯示的內容判斷。
    /// </summary>
    public bool ShowsJunkMail { get; set; }

    /// <summary>
    /// 設定之後，右鍵選單的最後一項是「AI 助手」，選擇時以選取的文字（沒有選取時為 <see langword="null"/>）呼叫它。
    /// 沒有設定時（例如獨立閱讀視窗）選單沒有這一項。
    /// </summary>
    public Action<string?>? AssistantRequested { get; set; }

    /// <summary>
    /// 送出一則訊息給頁面：加上外框（型別、工作階段、遞增的修訂）後送出。
    /// 頁面還沒就緒（或已卸載）時不送出並傳回 <see langword="false"/>；之後的 <see cref="Ready"/> 時再送完整的狀態。
    /// </summary>
    /// <param name="type">型別。</param>
    /// <param name="fields">外框以外的欄位；不得含 <c>type</c>、<c>session</c>、<c>revision</c>。</param>
    public bool Post(string type, JsonObject? fields = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        if (!IsReady || _core is not { } core || _bridge is not { } bridge || !IsTrustedDocument(core))
        {
            return false;
        }

        string json = bridge.CreateEnvelope(type, fields);
        try
        {
            core.PostWebMessageAsJson(json);
            return true;
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException)
        {
            // 瀏覽器正在關閉
            return false;
        }
    }

    /// <summary>
    /// 開始信內尋找：把尋找代理放進目前與之後載入的郵件框架文件。送出 <c>find</c> 之前呼叫；已開始時不做任何事。
    /// 代理不存在（資產中沒有）或瀏覽器還沒建立時不做任何事，頁面在等候期間之後回報沒有命中。
    /// </summary>
    public void ActivateFind() => _frameAgents?.Activate();

    /// <summary>結束信內尋找：不再注入代理，並離開已附加的框架（附加會讓開信變慢）。送出 <c>clearFind</c> 之後呼叫。</summary>
    public void DeactivateFind() => _frameAgents?.Deactivate();

    /// <summary>
    /// 以新的工作階段重新載入閱讀頁。渲染程序當掉之後呼叫：頁面的內容已經消失，
    /// 重新載入之後 <see cref="Ready"/> 會再引發一次，呼叫端在那時重送完整的狀態。
    /// </summary>
    /// <remarks>
    /// 不能用瀏覽器自己的重新載入：政策只允許主機預期的那一次頁面載入，其他的頂層導覽一律取消。
    /// 瀏覽器還沒建立（或已卸載）時不做任何事並傳回 <see langword="false"/>。
    /// </remarks>
    public bool Reload()
    {
        if (_core is null || _policy is null)
        {
            return false;
        }

        Load();
        return true;
    }

    private static bool IsTrustedDocument(CoreWebView2 core) =>
        Uri.TryCreate(core.Source, UriKind.Absolute, out Uri? source)
        && string.Equals(source.GetLeftPart(UriPartial.Authority), ReaderBrowser.Origin, StringComparison.OrdinalIgnoreCase);

    private void OnBrowserCreated(object? sender, EventArgs e)
    {
        if (_region.CoreWebView2 is not { } core)
        {
            return;
        }

        var policy = new ReaderBrowserPolicy(core, _assets, _logger);
        policy.LinkActivated += (_, link) => Later(() => _ = HandleLinkAsync(link.Address, link.IsUserInitiated, link.LinkText));
        policy.ContextMenuRequested += (_, request) => Later(() => _ = ShowContextMenuAsync(request));
        core.WebMessageReceived += OnWebMessageReceived;

        // 信內尋找的代理由主機放進郵件框架文件（框架不能執行指令碼，頁面也讀不到框架的內容）；只在尋找期間啟用
        _frameAgents = null;
        if (_findAgent is { } agent)
        {
            _frameAgents = new ReaderFrameAgents(core, agent, _logger);
        }
        else
        {
            ReaderFindLog.AgentMissing(_logger);
        }

        _core = core;
        _policy = policy;
        Load();
    }

    /// <summary>以新的工作階段載入閱讀頁。</summary>
    private void Load()
    {
        if (_policy is not { } policy)
        {
            return;
        }

        _bridge = new ReaderBridge(_schema, ReaderBridge.NewSession());
        if (_frameAgents is not null)
        {
            // 新的頁面沒有進行中的尋找
            _frameAgents.Deactivate();
            _frameAgents.Session = _bridge.Session;
        }

        IsReady = false;
        policy.Navigate($"{ReaderBrowser.Origin}{ReaderBrowser.PagePath}?session={_bridge.Session}");
    }

    private void OnRegionUnloaded(object sender, RoutedEventArgs e)
    {
        IsReady = false;
        _core = null;
        _bridge = null;
        _policy = null;
        _frameAgents = null;
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (!ReferenceEquals(sender, _core) || _bridge is not { } bridge)
        {
            return;
        }

        if (!bridge.TryReceive(args.Source, args.WebMessageAsJson, out ReaderMessage? message, out ReaderMessageRejection rejection))
        {
            ReaderLog.MessageRejected(_logger, rejection);
            MessageRejected?.Invoke(this, new ReaderMessageRejectedEventArgs(rejection));
            return;
        }

        if (message.Type == ReaderBridge.ReadyType)
        {
            IsReady = true;
            Ready?.Invoke(this, EventArgs.Empty);
            return;
        }

        MessageReceived?.Invoke(this, new ReaderMessageEventArgs(message));
    }

    /// <summary>瀏覽器的事件處理常式執行期間瀏覽器被阻塞；開對話框、選單與呼叫瀏覽器都排到處理常式結束之後。</summary>
    private void Later(Action action) => _region.Dispatcher.BeginInvoke(DispatcherPriority.Normal, action);

    private async Task HandleLinkAsync(string address, bool isUserInitiated, string? linkText)
    {
        LinkOutcome outcome = await _links.HandleAsync(new LinkRequest(address, isUserInitiated, linkText, ShowsJunkMail));
        if (outcome == LinkOutcome.Ignored)
        {
            ReaderLog.LinkIgnored(_logger);
        }
        else if (outcome is LinkOutcome.OpenFailed or LinkOutcome.CopyFailed)
        {
            ReaderLog.LinkNotHandedOver(_logger, outcome);
        }
    }

    private async Task ShowContextMenuAsync(ReaderContextMenuRequest request)
    {
        // 設定了 AI 助手的入口時，選單的最後一項是「AI 助手」（有選取的文字時以它為範圍）
        IReadOnlyList<ReaderMenuItem> items = AssistantRequested is null
            ? request.Items
            : [.. request.Items, ReaderContextMenu.AssistantItem(request.Selection)];
        if (items.Count == 0)
        {
            return;
        }

        // 實測瀏覽器回報的位置已經是裝置無關單位（與頁面的 CSS 像素相同；閱讀區不縮放），不必再依顯示器的像素密度換算
        var position = new Point(request.Location.X, request.Location.Y);
        if (await _contextMenu.ShowAsync(_region, position, items) is not { } chosen)
        {
            return;
        }

        if (chosen.Command == ReaderMenuCommand.Assistant)
        {
            AssistantRequested?.Invoke(chosen.Value.Length > 0 ? chosen.Value : null);
        }
        else if (chosen.Command == ReaderMenuCommand.OpenLink)
        {
            await HandleLinkAsync(chosen.Value, isUserInitiated: true, chosen.LinkText);
        }
        else if (!_clipboard.TrySetText(chosen.Value))
        {
            ReaderLog.LinkNotHandedOver(_logger, LinkOutcome.CopyFailed);
        }
    }
}
