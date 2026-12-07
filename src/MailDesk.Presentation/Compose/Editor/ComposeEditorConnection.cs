using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json;

namespace MailDesk.Presentation.Compose.Editor;

/// <summary>連線的設定。</summary>
public sealed record ComposeEditorOptions
{
    /// <summary>編輯器的語言標記（例如 <c>zh-TW</c>），頁面語言與拼字檢查使用；見 <see cref="ComposeEditorAppearance.LanguageFor"/>。</summary>
    public string Language { get; init; } = "en-US";

    /// <summary>是否啟用拼字檢查。</summary>
    public bool Spellcheck { get; init; } = true;

    /// <summary>每次初始化時取得目前主題的 CSS 變數（未過濾；連線以 <see cref="ComposeEditorAppearance.FilterTokens"/> 過濾）。</summary>
    public Func<IEnumerable<KeyValuePair<string, string>>> Tokens { get; init; } = () => [];

    /// <summary>每次初始化時取得編輯器的介面文字；預設依目前的介面文化取自資源檔。</summary>
    public Func<IReadOnlyDictionary<string, string>> Strings { get; init; } = ComposeEditorAppearance.Strings;

    /// <summary>一個要求從排入到得到回應的時限（每次重送重新計時）。</summary>
    public TimeSpan ResponseTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>編輯器在組字時，重送要求的間隔。</summary>
    public TimeSpan ComposingRetryInterval { get; init; } = TimeSpan.FromMilliseconds(50);

    /// <summary>編輯器一直在組字時，從第一次被拒絕起重送的總時限。</summary>
    public TimeSpan ComposingRetryLimit { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>讀取內容因使用者的編輯而過期時，以新的修訂自動重送的次數上限。</summary>
    public int MaxStaleContentRetries { get; init; } = 10;
}

/// <summary>連線察覺的問題種類，只供記錄。</summary>
public enum ComposeEditorDiagnosticKind
{
    /// <summary>編輯器頁面送來的訊息不合規，已忽略。</summary>
    PageMessageRejected,

    /// <summary>編輯器拒絕了主機的訊息。</summary>
    EditorRejected,

    /// <summary>收到沒有對應要求的回應（例如逾時之後才到的內容），已忽略。</summary>
    UnexpectedResponse,

    /// <summary>編輯器沒有拒絕，卻也沒有送出要求應有的回應。</summary>
    MissingResponse,

    /// <summary>要求逾時。</summary>
    TimedOut,

    /// <summary>編輯器拒絕了初始化。</summary>
    InitializationRejected,
}

/// <summary>連線察覺的一個問題。只含訊息的種類與原因，不含任何內容。</summary>
/// <param name="Kind">種類。</param>
/// <param name="MessageType">相關的訊息型別（最多 64 個字元）；不知道時為 <see langword="null"/>。</param>
/// <param name="Detail">原因（列舉的名稱）；沒有時為 <see langword="null"/>。</param>
public sealed record ComposeEditorDiagnostic(ComposeEditorDiagnosticKind Kind, string? MessageType, string? Detail);

/// <summary>
/// <see cref="IComposeEditor"/> 的實作：透過 <see cref="IComposeEditorPage"/> 與編輯器頁面交換協定訊息。
/// 負責工作階段與修訂、要求的排隊與對應、組字時的重試、逾時，以及頁面不在時結束未完成的要求。
/// </summary>
/// <remarks>
/// <para>
/// 會改變或讀取文件的要求一次只有一個在進行：送出要求後緊接著送出一則界線訊息（見 <see cref="ComposeEditorProtocol"/>），
/// 界線被拒絕的回覆抵達時，要求的所有回應都已抵達，連線依收到的拒絕或回應決定結果。
/// 逾時的要求結束後，等它的界線抵達才送出下一個，避免遲到的回應被當成下一個要求的。
/// </para>
/// <para>只能在介面執行緒上使用；計時器的回呼經由建立時提供的同步內容回到介面執行緒。</para>
/// </remarks>
public sealed class ComposeEditorConnection : IComposeEditor, IDisposable
{
    /// <summary>一次最多登記的內嵌圖片數量。</summary>
    public const int MaxImages = 1000;

    private readonly IComposeEditorPage _page;
    private readonly ComposeEditorOptions _options;
    private readonly TimeProvider _time;
    private readonly SynchronizationContext? _context;
    private readonly LinkedList<Request> _queue = new();
    private readonly Dictionary<string, ImageEntry> _imagesByContentId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ComposeEditorImage> _imagesByToken = new(StringComparer.Ordinal);
    private Request? _inFlight;
    private string? _drainingBarrier;
    private long _barrierSequence;
    private long _requestSequence;
    private long _declaredRevision;
    private ConnectionState _state;
    private string? _session;
    private (string SourceMessageId, string Html)? _quote;
    private bool _locked;
    private bool _disposed;

    /// <param name="page">承載編輯器頁面的一方。</param>
    /// <param name="options">設定。</param>
    /// <param name="time">時間來源（逾時與重試）。</param>
    /// <param name="context">介面執行緒的同步內容，計時器的回呼經由它執行；<see langword="null"/> 時直接在計時器的執行緒上執行（只用於測試）。</param>
    public ComposeEditorConnection(IComposeEditorPage page, ComposeEditorOptions options, TimeProvider time, SynchronizationContext? context)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        _page = page;
        _options = options;
        _time = time;
        _context = context;
        page.Available += OnPageAvailable;
        page.Lost += OnPageLost;
        page.MessageReceived += OnPageMessage;
    }

    public event EventHandler? Ready;

    public event EventHandler<ComposeEditorPageLost>? PageLost;

    public event EventHandler<ComposeEditorChange>? Changed;

    public event EventHandler<ComposeEditorSelection>? SelectionChanged;

    public event EventHandler? CompositionChanged;

    public event EventHandler<ComposeEditorReport>? ContentReported;

    public event EventHandler<ComposePastedImage>? ImagePasted;

    public event EventHandler<ComposeDroppedFiles>? FilesDropped;

    public event EventHandler<ComposeEditorFocusDirection>? FocusLeft;

    public event EventHandler<ComposeEditorConfirmation>? ConfirmationRequested;

    /// <summary>連線察覺的問題，供承載者記錄。</summary>
    public event EventHandler<ComposeEditorDiagnostic>? Diagnostic;

    private enum ConnectionState
    {
        Idle,
        Loading,
        Initializing,
        Ready,
        Failed,
    }

    private enum RequestKind
    {
        Init,
        SetDocument,
        ImportHtml,
        RunCommand,
        RequestContent,
        RequestSelection,
        Notice,
    }

    public ComposeEditorFormat Format { get; private set; }

    public bool IsReady => _state == ConnectionState.Ready;

    public long Revision { get; private set; }

    public bool IsComposing { get; private set; }

    /// <summary>目前這一次載入的工作階段；沒有開始草稿時為 <see langword="null"/>。</summary>
    public string? Session => _session;

    /// <summary>內嵌圖片的顯示網址。</summary>
    public static string ImageAddress(string session, string token) => $"{ComposeEditorProtocol.ImageOrigin}/{session}/{token}";

    /// <summary>
    /// 取得目前工作階段登記過的一張內嵌圖片；承載者以它回應編輯器對圖片網址的請求。
    /// </summary>
    /// <param name="session">網址中的工作階段；不是目前的工作階段時一律找不到。</param>
    /// <param name="token">網址中的圖片代號。</param>
    /// <param name="image">找到時的圖片內容。</param>
    public bool TryGetImage(string session, string token, [NotNullWhen(true)] out ComposeEditorImage? image)
    {
        image = null;
        return _session is not null
            && string.Equals(session, _session, StringComparison.Ordinal)
            && token is not null
            && _imagesByToken.TryGetValue(token, out image);
    }

    public void Start(ComposeEditorFormat format)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EndSession();
        Format = format;
        BeginPage();
    }

    public void EndDraft()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EndSession();
    }

    /// <summary>
    /// 以目前的外觀（主題的 CSS 變數與介面文字）再送一次 <c>init</c>；主題改變時呼叫。文件不受影響。頁面還沒初始化時不做任何事（初始化時會用最新的外觀）。
    /// </summary>
    public void RefreshAppearance()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_state == ConnectionState.Ready)
        {
            _queue.AddLast(new Request(RequestKind.Init));
            Pump();
        }
    }

    public Task<ComposeEditorStatus> SetDocumentAsync(string documentJson, CancellationToken cancellationToken = default)
    {
        string document = ComposeEditorProtocol.ValidateJson(documentJson, JsonValueKind.Object, nameof(documentJson));
        return StatusOf(Enqueue(new Request(RequestKind.SetDocument) { Payload = document }, cancellationToken));
    }

    public Task<ComposeEditorStatus> ImportHtmlAsync(string html, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(html);
        return StatusOf(Enqueue(new Request(RequestKind.ImportHtml) { Payload = html }, cancellationToken));
    }

    public Task<ComposeEditorStatus> RunCommandAsync(ComposeEditorCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return StatusOf(Enqueue(new Request(RequestKind.RunCommand) { Command = command }, cancellationToken));
    }

    public async Task<ComposeEditorContentResult> RequestContentAsync(CancellationToken cancellationToken = default)
    {
        Outcome outcome = await Enqueue(new Request(RequestKind.RequestContent), cancellationToken);
        return new ComposeEditorContentResult(outcome.Status, outcome.Content);
    }

    public async Task<ComposeEditorTextRangeResult> RequestSelectionAsync(CancellationToken cancellationToken = default)
    {
        Outcome outcome = await Enqueue(new Request(RequestKind.RequestSelection), cancellationToken);
        return new ComposeEditorTextRangeResult(outcome.Status, outcome.Range);
    }

    public void SetQuoteDisplay(string sourceMessageId, string html)
    {
        ArgumentNullException.ThrowIfNull(sourceMessageId);
        ArgumentNullException.ThrowIfNull(html);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_session is null)
        {
            return;
        }

        _quote = (sourceMessageId, html);
        Notify(session => ComposeEditorProtocol.SetQuoteDisplay(session, sourceMessageId, html));
    }

    public void SetImageSources(IReadOnlyDictionary<string, ComposeEditorImage> images)
    {
        ArgumentNullException.ThrowIfNull(images);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (images.Count > MaxImages)
        {
            throw new ArgumentException($"At most {MaxImages} images can be registered.", nameof(images));
        }

        foreach ((string contentId, ComposeEditorImage image) in images)
        {
            ComposeEditorImage.ThrowIfInvalidContentId(contentId, nameof(images));
            ArgumentNullException.ThrowIfNull(image, nameof(images));
        }

        if (_session is null)
        {
            return;
        }

        _imagesByContentId.Clear();
        _imagesByToken.Clear();
        foreach ((string contentId, ComposeEditorImage image) in images)
        {
            // 每次登記都換新的代號：先前的網址不再有效，瀏覽器也不會拿到舊的圖片
            string token = RandomNumberGenerator.GetHexString(32, lowercase: true);
            _imagesByContentId[contentId] = new ImageEntry(token, image);
            _imagesByToken[token] = image;
        }

        Notify(ImageSourcesMessage);
    }

    public void SetLocked(bool locked)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_session is null)
        {
            return;
        }

        _locked = locked;
        Notify(session => ComposeEditorProtocol.SetLocked(session, locked));
    }

    public void Focus(ComposeEditorFocusPosition position)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _page.FocusContent();
        if (_session is null)
        {
            return;
        }

        // 焦點的要求依呼叫的順序排在文件的要求之後，頁面初始化之前呼叫的也會在初始化之後送出
        _queue.AddLast(new Request(RequestKind.Notice) { Build = session => ComposeEditorProtocol.Focus(session, position) });
        Pump();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        EndSession();
        _page.Available -= OnPageAvailable;
        _page.Lost -= OnPageLost;
        _page.MessageReceived -= OnPageMessage;
        _disposed = true;
    }

    private static async Task<ComposeEditorStatus> StatusOf(Task<Outcome> request) => (await request).Status;

    private static string NewSession() => RandomNumberGenerator.GetHexString(32, lowercase: true);

    private static string TypeOf(RequestKind kind) => kind switch
    {
        RequestKind.Init => "init",
        RequestKind.SetDocument => "setDocument",
        RequestKind.ImportHtml => "importHtml",
        RequestKind.RunCommand => "runCommand",
        RequestKind.RequestContent => "requestContent",
        RequestKind.RequestSelection => "requestSelection",
        _ => string.Empty,
    };

    private string ImageSourcesMessage(string session) => ComposeEditorProtocol.SetImageSources(
        session,
        _imagesByContentId.ToDictionary(entry => entry.Key, entry => ImageAddress(session, entry.Value.Token), StringComparer.Ordinal));

    /// <summary>以新的工作階段載入頁面（頁面不能載入時等它可以載入）。</summary>
    private void BeginPage()
    {
        _session = NewSession();
        _state = ConnectionState.Loading;
        Revision = 0;
        _declaredRevision = 0;
        if (_page.IsAvailable)
        {
            _page.Load(_session);
        }
    }

    private void EndSession()
    {
        FailAll(ComposeEditorStatus.PageLost);
        _imagesByContentId.Clear();
        _imagesByToken.Clear();
        _quote = null;
        _locked = false;
        _session = null;
        _state = ConnectionState.Idle;
        Revision = 0;
        _declaredRevision = 0;
        SetComposing(false);
    }

    /// <summary>組字狀態改變時才引發通知；頁面不在時一律不是組字中。</summary>
    private void SetComposing(bool composing)
    {
        if (IsComposing != composing)
        {
            IsComposing = composing;
            CompositionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>不改變文件的狀態訊息：頁面已初始化時依序送出；還沒初始化時不送，初始化完成後連同其他狀態一次重送。</summary>
    private void Notify(Func<string, string> build)
    {
        if (_state == ConnectionState.Ready)
        {
            _queue.AddLast(new Request(RequestKind.Notice) { Build = build });
            Pump();
        }
    }

    private Task<Outcome> Enqueue(Request request, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<Outcome>(cancellationToken);
        }

        if (_session is null)
        {
            return Task.FromResult(new Outcome(ComposeEditorStatus.NotStarted, null, null));
        }

        request.Completion = new TaskCompletionSource<Outcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (cancellationToken.CanBeCanceled)
        {
            request.Registration = cancellationToken.Register(() => OnContext(() => Cancel(request, cancellationToken)));
        }

        _queue.AddLast(request);
        RestartTimer(request);
        Pump();
        return request.Completion.Task;
    }

    private void Cancel(Request request, CancellationToken cancellationToken)
    {
        if (request.IsDone)
        {
            return;
        }

        // 已送出的要求仍會被編輯器處理：它留在進行中（計時器照常），等界線抵達或逾時才送下一個
        if (_queue.Remove(request))
        {
            request.Timer?.Dispose();
        }

        request.Completion?.TrySetCanceled(cancellationToken);
    }

    /// <summary>依序送出排隊的要求，直到有一個要求在等待回應。</summary>
    private void Pump()
    {
        while (!_disposed && _inFlight is null && _drainingBarrier is null && _session is { } session && _queue.First is { } first)
        {
            Request next = first.Value;
            if (!(_state == ConnectionState.Ready || (_state == ConnectionState.Initializing && next.Kind == RequestKind.Init)))
            {
                return;
            }

            _queue.RemoveFirst();
            if (next.IsDone)
            {
                continue;
            }

            if (next.Kind == RequestKind.Notice)
            {
                _page.Post(next.Build!(session));
                continue;
            }

            Send(next, session);
        }
    }

    private void Send(Request request, string session)
    {
        request.Rejection = null;
        request.Responded = false;
        request.ReportSeen = false;
        request.Content = null;
        request.Range = null;
        request.Barrier = ComposeEditorProtocol.BarrierType(++_barrierSequence);
        string message;
        switch (request.Kind)
        {
            case RequestKind.Init:
                message = ComposeEditorProtocol.Init(
                    session, Format, _options.Spellcheck, _options.Language, _options.Strings(), ComposeEditorAppearance.FilterTokens(_options.Tokens()));
                break;
            case RequestKind.SetDocument:
            case RequestKind.ImportHtml:
                // 取代整份文件的修訂必須大於編輯器目前的修訂：以主機知道的最大值加一宣告新的起點
                _declaredRevision = Math.Max(_declaredRevision, Revision) + 1;
                request.Revision = _declaredRevision;
                message = request.Kind == RequestKind.SetDocument
                    ? ComposeEditorProtocol.SetDocument(session, request.Revision, request.Payload!)
                    : ComposeEditorProtocol.ImportHtml(session, request.Revision, request.Payload!);
                break;
            case RequestKind.RunCommand:
                request.Revision = Revision;
                message = ComposeEditorProtocol.RunCommand(session, Revision, request.Command!);
                break;
            case RequestKind.RequestSelection:
                request.Revision = Revision;
                request.RequestId = "r" + (++_requestSequence).ToString(System.Globalization.CultureInfo.InvariantCulture);
                message = ComposeEditorProtocol.RequestSelection(session, Revision, request.RequestId);
                break;
            default:
                request.Revision = Revision;
                request.RequestId = "r" + (++_requestSequence).ToString(System.Globalization.CultureInfo.InvariantCulture);
                message = ComposeEditorProtocol.RequestContent(session, Revision, request.RequestId);
                break;
        }

        _inFlight = request;
        if (request.Kind != RequestKind.Init)
        {
            RestartTimer(request);
        }

        if (!_page.Post(message) || !_page.Post(ComposeEditorProtocol.Barrier(session, _barrierSequence)))
        {
            // 頁面已經不在；頁面不在的通知隨後會到，其餘的要求在那時結束
            _inFlight = null;
            Complete(request, ComposeEditorStatus.PageLost);
        }
    }

    private void OnPageMessage(object? sender, ComposeEditorPageMessage e)
    {
        if (_disposed || _session is not { } session)
        {
            return;
        }

        if (!ComposeEditorProtocol.TryRead(e.Json, session, out ComposeEditorMessage? message, out ComposeEditorMessageProblem problem, out string? type))
        {
            Report(ComposeEditorDiagnosticKind.PageMessageRejected, type, problem.ToString());
            return;
        }

        switch (message)
        {
            case ComposeEditorReadyMessage:
                OnReady();
                break;
            case ComposeEditorChangedMessage changed:
                OnChanged(changed.Change);
                break;
            case ComposeEditorContentMessage content:
                OnContent(content);
                break;
            case ComposeEditorSelectionMessage selection:
                SelectionChanged?.Invoke(this, selection.Selection);
                break;
            case ComposeEditorSelectedTextMessage selected:
                OnSelectedText(selected.Range);
                break;
            case ComposeEditorCompositionMessage composition:
                SetComposing(composition.IsComposing);
                break;
            case ComposeEditorReportMessage report:
                if (report.Report.Kind == ComposeEditorReportKind.Import && _inFlight is { Kind: RequestKind.ImportHtml } import)
                {
                    import.ReportSeen = true;
                }

                ContentReported?.Invoke(this, report.Report);
                break;
            case ComposeEditorImagePastedMessage image:
                ImagePasted?.Invoke(this, image.Image);
                break;
            case ComposeEditorFilesDroppedMessage:
                OnFilesDropped(e.FilePaths);
                break;
            case ComposeEditorFocusLeaveMessage leave:
                FocusLeft?.Invoke(this, leave.Direction);
                break;
            case ComposeEditorConfirmMessage confirm:
                ConfirmationRequested?.Invoke(this, confirm.Action);
                break;
            case ComposeEditorRejectedMessage rejected:
                OnRejected(rejected);
                break;
        }
    }

    private void OnReady()
    {
        if (_state is ConnectionState.Initializing or ConnectionState.Ready or ConnectionState.Failed)
        {
            // 同一個工作階段的頁面自己重新載入了：先前的內容與要求都已不在
            FailAll(ComposeEditorStatus.PageLost);
            PageLost?.Invoke(this, new ComposeEditorPageLost(ComposeEditorPageLossReason.Reloaded));
            if (_session is null)
            {
                return;
            }
        }

        _state = ConnectionState.Initializing;
        Revision = 0;
        _declaredRevision = 0;
        SetComposing(false);
        _queue.AddFirst(new Request(RequestKind.Init));
        Pump();
    }

    private void OnChanged(ComposeEditorChange change)
    {
        Revision = Math.Max(Revision, change.Revision);
        if (_inFlight is { Kind: RequestKind.SetDocument or RequestKind.ImportHtml } replace
            && change.Origin == ComposeEditorChangeOrigin.Host
            && change.Revision == replace.Revision)
        {
            replace.Responded = true;
        }

        Changed?.Invoke(this, change);
    }

    private void OnContent(ComposeEditorContentMessage message)
    {
        Revision = Math.Max(Revision, message.Content.Revision);
        if (_inFlight is { Kind: RequestKind.RequestContent } read && read.RequestId == message.RequestId)
        {
            read.Responded = true;
            read.Content = message.Content;
            return;
        }

        Report(ComposeEditorDiagnosticKind.UnexpectedResponse, "content", null);
    }

    private void OnSelectedText(ComposeEditorTextRange range)
    {
        Revision = Math.Max(Revision, range.Revision);
        if (_inFlight is { Kind: RequestKind.RequestSelection } read && read.RequestId == range.RangeId)
        {
            read.Responded = true;
            read.Range = range;
            return;
        }

        Report(ComposeEditorDiagnosticKind.UnexpectedResponse, "selectedText", null);
    }

    private void OnFilesDropped(IReadOnlyList<string> paths)
    {
        string[] files = [.. paths.Where(path => !string.IsNullOrEmpty(path) && Path.IsPathFullyQualified(path))];
        if (files.Length == 0)
        {
            Report(ComposeEditorDiagnosticKind.PageMessageRejected, "filesDropped", nameof(ComposeEditorMessageProblem.InvalidField));
            return;
        }

        FilesDropped?.Invoke(this, new ComposeDroppedFiles(files));
    }

    private void OnRejected(ComposeEditorRejectedMessage rejected)
    {
        if (rejected.RejectedType is { } type && type.StartsWith(ComposeEditorProtocol.BarrierPrefix, StringComparison.Ordinal))
        {
            if (type == _drainingBarrier)
            {
                _drainingBarrier = null;
                Pump();
            }
            else if (_inFlight is { Waiting: false } current && type == current.Barrier)
            {
                FinishInFlight(current);
            }

            return;
        }

        if (_inFlight is { Waiting: false, Rejection: null } request && rejected.RejectedType == TypeOf(request.Kind))
        {
            request.Rejection = rejected.Reason;
            return;
        }

        Report(ComposeEditorDiagnosticKind.EditorRejected, rejected.RejectedType, rejected.Reason.ToString());
    }

    /// <summary>界線抵達：要求的所有回應都已收到，依拒絕或回應決定結果。</summary>
    private void FinishInFlight(Request request)
    {
        _inFlight = null;
        if (request.Kind == RequestKind.Init)
        {
            FinishInit(request);
            return;
        }

        if (request.IsDone)
        {
            // 已被取消；回應都已收到，可以送下一個（結果已經是取消，這裡只釋放計時器）
            Complete(request, ComposeEditorStatus.PageLost);
            Pump();
            return;
        }

        switch (request.Rejection)
        {
            case null:
                bool answered = request.Kind switch
                {
                    RequestKind.SetDocument or RequestKind.RequestContent or RequestKind.RequestSelection => request.Responded,
                    RequestKind.ImportHtml => request.Responded && request.ReportSeen,
                    _ => true,
                };
                if (!answered)
                {
                    Report(ComposeEditorDiagnosticKind.MissingResponse, TypeOf(request.Kind), null);
                    Complete(request, ComposeEditorStatus.Rejected);
                    break;
                }

                if (request.Command == ComposeEditorCommand.ConvertToPlain)
                {
                    Format = ComposeEditorFormat.Plain;
                }
                else if (request.Command == ComposeEditorCommand.ConvertToHtml)
                {
                    Format = ComposeEditorFormat.Html;
                }

                Complete(request, ComposeEditorStatus.Applied, request.Content, request.Range);
                break;
            case ComposeEditorRejectReason.Composing:
                request.ComposingSince ??= _time.GetTimestamp();
                if (_time.GetElapsedTime(request.ComposingSince.Value) < _options.ComposingRetryLimit)
                {
                    // 留在進行中，等一下以最新的修訂重送；這段時間不送其他要求，維持要求的順序
                    _inFlight = request;
                    request.Waiting = true;
                    request.RetryTimer = _time.CreateTimer(
                        _ => OnContext(() => RetryAfterComposing(request)), null, _options.ComposingRetryInterval, Timeout.InfiniteTimeSpan);
                    return;
                }

                Complete(request, ComposeEditorStatus.Composing);
                break;
            case ComposeEditorRejectReason.StaleRevision
                when request.Kind is RequestKind.RequestContent or RequestKind.RequestSelection && request.StaleRetries < _options.MaxStaleContentRetries:
                // 編輯器已先回報使用者的編輯，修訂已更新；讀取內容與選取沒有副作用，以新的修訂重送
                request.StaleRetries++;
                Send(request, _session!);
                return;
            case ComposeEditorRejectReason.StaleRevision:
                Complete(request, ComposeEditorStatus.StaleRevision);
                break;
            default:
                Report(ComposeEditorDiagnosticKind.EditorRejected, TypeOf(request.Kind), request.Rejection.ToString());
                Complete(request, ComposeEditorStatus.Rejected);
                break;
        }

        Pump();
    }

    private void FinishInit(Request request)
    {
        if (request.Rejection is { } reason)
        {
            Report(ComposeEditorDiagnosticKind.InitializationRejected, "init", reason.ToString());
            if (_state == ConnectionState.Initializing)
            {
                _state = ConnectionState.Failed;
                FailAll(ComposeEditorStatus.PageLost);
                PageLost?.Invoke(this, new ComposeEditorPageLost(ComposeEditorPageLossReason.InitializationRejected));
            }

            Pump();
            return;
        }

        if (_state == ConnectionState.Initializing && _session is { } session)
        {
            _state = ConnectionState.Ready;

            // 新的頁面是空的：先重送不屬於文件的狀態，呼叫端在 Ready 中只需要送文件
            if (_imagesByContentId.Count > 0)
            {
                _page.Post(ImageSourcesMessage(session));
            }

            if (_quote is { } quote)
            {
                _page.Post(ComposeEditorProtocol.SetQuoteDisplay(session, quote.SourceMessageId, quote.Html));
            }

            if (_locked)
            {
                _page.Post(ComposeEditorProtocol.SetLocked(session, true));
            }

            Ready?.Invoke(this, EventArgs.Empty);
        }

        Pump();
    }

    private void RetryAfterComposing(Request request)
    {
        request.RetryTimer?.Dispose();
        request.RetryTimer = null;
        request.Waiting = false;
        if (_inFlight != request || _session is not { } session)
        {
            return;
        }

        if (request.IsDone)
        {
            _inFlight = null;
            Complete(request, ComposeEditorStatus.PageLost);
            Pump();
            return;
        }

        Send(request, session);
    }

    private void RestartTimer(Request request)
    {
        request.Timer?.Dispose();
        request.Timer = _time.CreateTimer(_ => OnContext(() => OnTimeout(request)), null, _options.ResponseTimeout, Timeout.InfiniteTimeSpan);
    }

    private void OnTimeout(Request request)
    {
        if (_inFlight == request)
        {
            _inFlight = null;
            if (request.Waiting)
            {
                request.RetryTimer?.Dispose();
            }
            else
            {
                // 要求還在編輯器那邊：等它的界線抵達才送下一個，遲到的回應才不會被當成下一個要求的
                _drainingBarrier = request.Barrier;
            }
        }
        else if (!_queue.Remove(request))
        {
            return;
        }

        if (!request.IsDone)
        {
            Report(ComposeEditorDiagnosticKind.TimedOut, TypeOf(request.Kind), null);
        }

        Complete(request, ComposeEditorStatus.TimedOut);
        Pump();
    }

    private void OnPageAvailable(object? sender, EventArgs e)
    {
        if (_disposed || _session is null)
        {
            return;
        }

        // 先前的頁面（如果有）已經不在；以新的工作階段載入，避免舊頁面遲到的訊息被接受
        FailAll(ComposeEditorStatus.PageLost);
        SetComposing(false);
        BeginPage();
    }

    private void OnPageLost(object? sender, ComposeEditorPageLost e)
    {
        if (_disposed || _session is null)
        {
            return;
        }

        FailAll(ComposeEditorStatus.PageLost);
        _state = ConnectionState.Loading;
        Revision = 0;
        _declaredRevision = 0;
        SetComposing(false);
        PageLost?.Invoke(this, e);
    }

    /// <summary>以指定的結果結束所有排隊與進行中的要求。</summary>
    private void FailAll(ComposeEditorStatus status)
    {
        List<Request> pending = [.. _queue];
        if (_inFlight is not null)
        {
            pending.Insert(0, _inFlight);
        }

        _queue.Clear();
        _inFlight = null;
        _drainingBarrier = null;
        foreach (Request request in pending)
        {
            Complete(request, status);
        }
    }

    private static void Complete(Request request, ComposeEditorStatus status, ComposeEditorContent? content = null, ComposeEditorTextRange? range = null)
    {
        request.Timer?.Dispose();
        request.RetryTimer?.Dispose();
        request.Registration.Dispose();
        request.Completion?.TrySetResult(new Outcome(status, content, range));
    }

    private void Report(ComposeEditorDiagnosticKind kind, string? type, string? detail) =>
        Diagnostic?.Invoke(this, new ComposeEditorDiagnostic(kind, type, detail));

    private void OnContext(Action action)
    {
        if (_context is null)
        {
            action();
        }
        else
        {
            _context.Post(_ => action(), null);
        }
    }

    private sealed record ImageEntry(string Token, ComposeEditorImage Image);

    /// <summary>一個要求的結果：狀態與讀到的內容或範圍。</summary>
    private sealed record Outcome(ComposeEditorStatus Status, ComposeEditorContent? Content, ComposeEditorTextRange? Range);

    private sealed class Request(RequestKind kind)
    {
        public RequestKind Kind { get; } = kind;

        public string? Payload { get; init; }

        public ComposeEditorCommand? Command { get; init; }

        public Func<string, string>? Build { get; init; }

        public TaskCompletionSource<Outcome>? Completion { get; set; }

        public CancellationTokenRegistration Registration { get; set; }

        public ITimer? Timer { get; set; }

        public ITimer? RetryTimer { get; set; }

        public string? Barrier { get; set; }

        public long Revision { get; set; }

        public string? RequestId { get; set; }

        public ComposeEditorRejectReason? Rejection { get; set; }

        public bool Responded { get; set; }

        public bool ReportSeen { get; set; }

        public ComposeEditorContent? Content { get; set; }

        public ComposeEditorTextRange? Range { get; set; }

        public long? ComposingSince { get; set; }

        public int StaleRetries { get; set; }

        /// <summary>組字時等待重送；這段時間編輯器那邊沒有這個要求。</summary>
        public bool Waiting { get; set; }

        public bool IsDone => Completion?.Task.IsCompleted ?? false;
    }
}
