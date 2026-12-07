using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Ai.Search;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Search;

/// <summary>「以描述搜尋」的對話框狀態。</summary>
public enum SearchDescribeState
{
    /// <summary>輸入描述（包含停止轉換之後）。</summary>
    Editing,

    /// <summary>轉換中：可以停止或關閉。</summary>
    Converting,

    /// <summary>轉換沒有結果：<see cref="SearchDescribeViewModel.Problem"/> 說明原因，可以修改描述再試。</summary>
    Failed,
}

/// <summary>
/// 「以描述搜尋」（命令 <see cref="CommandIds.SearchDescribe"/>）：輸入描述，以 AI 轉換成查詢；轉換期間可以停止，關閉對話框也會停止。
/// 成功時關閉對話框，把查詢以條件 chip 與文字放進搜尋欄（<see cref="SearchBarViewModel.ShowPending"/>，說明列顯示模型的說明），
/// 焦點移到搜尋欄；<b>不執行搜尋</b>，使用者確認或修改之後按 Enter 才搜尋。
/// </summary>
/// <remarks>
/// <para>
/// 送出前可以檢視將送出的內容：端點、模型、估計的大小與完整的文字。檢視與轉換以同一個方法建構（<see cref="IAiSearchConverter.Prepare"/>），
/// 按下轉換之後檢視顯示的就是實際交給閘道的請求。
/// </para>
/// <para>
/// AI 尚未設定時轉換不可用，<see cref="UnavailableReason"/> 說明原因並提供「設定 AI」。外傳的同意由閘道在轉換時詢問，
/// 拒絕時以失敗的原因說明。只能在介面執行緒上呼叫。
/// </para>
/// </remarks>
public sealed class SearchDescribeViewModel : OverlayViewModel, IDisposable
{
    private readonly WorkspaceContext _workspace;
    private readonly SearchBarViewModel _bar;
    private readonly IAiSearchConverter? _converter;
    private readonly IAiAvailability _availability;
    private readonly TimeProvider _time;
    private readonly Action<Exception> _onFailure;
    private readonly Func<AiOutputLanguage> _language;
    private readonly StringTable _text = SearchDescribeStrings.Table;
    private string _description = string.Empty;
    private SearchDescribeState _state;
    private string? _problem;
    private bool _isPreviewVisible;
    private AiRequestPreview? _preview;
    private string? _previewProblem;
    private CancellationTokenSource? _cancellation;
    private long _generation;

    /// <param name="presenter">把覆蓋介面放到畫面上的一方。</param>
    /// <param name="workspace">工作脈絡：成功之後把焦點移到搜尋欄。</param>
    /// <param name="bar">搜尋欄：放進轉換的查詢。</param>
    /// <param name="converter">轉換服務；沒有（以範例資料啟動）時轉換不可用。</param>
    /// <param name="availability">AI 的可用性（「尚未設定 AI」與「設定 AI」）。</param>
    /// <param name="time">把失敗的可以再試的時間轉成當地時間。</param>
    /// <param name="onFailure">非預期的失敗（記錄用）。</param>
    /// <param name="language">說明的語言；沒有指定時依介面文化：中文是台灣繁體中文，其他是英文。</param>
    public SearchDescribeViewModel(
        IOverlayPresenter presenter,
        WorkspaceContext workspace,
        SearchBarViewModel bar,
        IAiSearchConverter? converter,
        IAiAvailability availability,
        TimeProvider time,
        Action<Exception> onFailure,
        Func<AiOutputLanguage>? language = null)
        : base(presenter)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(bar);
        ArgumentNullException.ThrowIfNull(availability);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(onFailure);
        _workspace = workspace;
        _bar = bar;
        _converter = converter;
        _availability = availability;
        _time = time;
        _onFailure = onFailure;
        _language = language ?? InterfaceLanguage;
        ConvertCommand = new RelayCommand(Convert);
        StopCommand = new RelayCommand(Stop);
        TogglePreviewCommand = new RelayCommand(() => IsPreviewVisible = !IsPreviewVisible);
        SetUpCommand = new RelayCommand(SetUp);
        _availability.Changed += OnAvailabilityChanged;
    }

    public string Title => _text["Title"];

    /// <summary>標題下的說明：怎麼描述，以及轉換之後按 Enter 才搜尋。</summary>
    public string Hint => _text["Hint"];

    public string DescriptionLabel => _text["DescriptionLabel"];

    /// <summary>會送出什麼、不會送出什麼。</summary>
    public string Sharing => _text["Sharing"];

    public string ConvertText => _text["Convert"];

    public string StopText => _text["Stop"];

    public string CloseText => _text["Close"];

    public string ConvertingText => _text["Converting"];

    /// <summary>檢視將送出的內容的切換按鈕的文字。</summary>
    public string PreviewToggleText => _text[IsPreviewVisible ? "Preview.Hide" : "Preview.Show"];

    public string PreviewTextLabel => _text["Preview.Text"];

    /// <summary>使用者的描述。</summary>
    public string Description
    {
        get => _description;
        set
        {
            if (SetProperty(ref _description, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(CanConvert));
                RefreshPreview();
            }
        }
    }

    public SearchDescribeState State
    {
        get => _state;
        private set
        {
            if (SetProperty(ref _state, value))
            {
                OnPropertyChanged(nameof(IsConverting));
                OnPropertyChanged(nameof(CanConvert));
            }
        }
    }

    public bool IsConverting => State == SearchDescribeState.Converting;

    /// <summary>沒有結果的原因（無法轉換、失敗的原因、已停止）；沒有問題時為 <see langword="null"/>。</summary>
    public string? Problem
    {
        get => _problem;
        private set => SetProperty(ref _problem, value);
    }

    /// <summary>轉換不可用的原因（「尚未設定 AI」）；可用時為 <see langword="null"/>。</summary>
    public string? UnavailableReason => _converter is null
        ? _availability.UnavailableReason ?? AiStrings.Get("NotConfigured")
        : _availability.UnavailableReason;

    /// <summary>提供「設定 AI」：轉換不可用而且可以開啟 AI 設定。</summary>
    public bool CanSetUp => UnavailableReason is not null && _availability.CanOpenSettings;

    public string SetUpText => _availability.SetUpLabel;

    /// <summary>可以轉換：AI 可用、描述不是空白、沒有正在轉換。</summary>
    public bool CanConvert => UnavailableReason is null && !IsConverting && Description.Trim().Length > 0;

    /// <summary>顯示將送出的內容。</summary>
    public bool IsPreviewVisible
    {
        get => _isPreviewVisible;
        set
        {
            if (SetProperty(ref _isPreviewVisible, value))
            {
                OnPropertyChanged(nameof(PreviewToggleText));
                RefreshPreview();
            }
        }
    }

    /// <summary>將送出的內容；不顯示、描述是空白或不可用時為 <see langword="null"/>。轉換開始之後是實際交給閘道的請求的檢視。</summary>
    public AiRequestPreview? Preview
    {
        get => _preview;
        private set
        {
            if (SetProperty(ref _preview, value))
            {
                OnPropertyChanged(nameof(PreviewEndpoint));
                OnPropertyChanged(nameof(PreviewModel));
                OnPropertyChanged(nameof(PreviewSize));
                OnPropertyChanged(nameof(PreviewText));
            }
        }
    }

    /// <summary>無法顯示將送出的內容的原因（描述是空白、尚未設定）；有內容或不顯示時為 <see langword="null"/>。</summary>
    public string? PreviewProblem
    {
        get => _previewProblem;
        private set => SetProperty(ref _previewProblem, value);
    }

    /// <summary>端點的主機與路徑，以及本機或遠端。</summary>
    public string PreviewEndpoint => Preview?.Endpoint is { } endpoint
        ? _text.Format("Preview.Endpoint", endpoint.Origin + endpoint.Path, AiText.Location(endpoint.IsLocal))
        : string.Empty;

    /// <summary>模型設定檔的名稱與送出的模型識別碼。</summary>
    public string PreviewModel => Preview?.Endpoint is { } endpoint
        ? _text.Format("Preview.Model", endpoint.ModelDisplayName, endpoint.ModelId)
        : string.Empty;

    /// <summary>估計的輸入 token。</summary>
    public string PreviewSize => Preview is { } preview
        ? _text.Format("Preview.Size", AiText.Tokens(preview.EstimatedInputTokens))
        : string.Empty;

    /// <summary>完整的文字：固定指令、使用者訊息與 schema。</summary>
    public string PreviewText => Preview is { Segments: [{ } segment, ..] } ? segment.Text : string.Empty;

    public IRelayCommand ConvertCommand { get; }

    public IRelayCommand StopCommand { get; }

    public IRelayCommand TogglePreviewCommand { get; }

    public IRelayCommand SetUpCommand { get; }

    /// <summary>最近一次轉換；供呼叫端等待。</summary>
    public Task CurrentWork { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// 綁定命令 <see cref="CommandIds.SearchDescribe"/>：開啟對話框。命令登錄為需要 AI 已設定，所以尚未設定時由命令系統說明原因，不會開啟。
    /// </summary>
    public void BindCommand(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Bind(CommandIds.SearchDescribe, _ => Open());
    }

    /// <summary>
    /// 轉換（Enter 或「轉換」）：不可用、描述空白或正在轉換時不做任何事。建構請求時 AI 已不可用的話，以原因說明。
    /// </summary>
    public void Convert()
    {
        if (!CanConvert || _converter is null)
        {
            return;
        }

        AiSearchRequest request;
        try
        {
            request = _converter.Prepare(Description, _language());
        }
        catch (AiGatewayException exception)
        {
            Problem = AiText.Failure(exception.Failure, _time);
            State = SearchDescribeState.Failed;
            return;
        }

        if (IsPreviewVisible)
        {
            Preview = request.Preview;
            PreviewProblem = null;
        }

        // 上一次的權杖可能還在已過期的轉換中使用，所以不釋放它；沒有計時器的取消來源不需要釋放
        _cancellation = new CancellationTokenSource();
        long generation = ++_generation;
        Problem = null;
        State = SearchDescribeState.Converting;
        CurrentWork = RunAsync(_converter, request, generation, _cancellation.Token);
    }

    /// <summary>停止進行中的轉換；沒有時不做任何事。</summary>
    public void Stop()
    {
        if (IsConverting)
        {
            _cancellation?.Cancel();
        }
    }

    public void Dispose()
    {
        _availability.Changed -= OnAvailabilityChanged;
        _cancellation?.Cancel();
        _cancellation?.Dispose();
        _cancellation = null;
    }

    /// <summary>開啟時保留上次的描述（可以修改後再試），清除上次的結果與問題。</summary>
    protected override void Refresh()
    {
        Stop();
        _generation++;
        State = SearchDescribeState.Editing;
        Problem = null;
        OnPropertyChanged(nameof(UnavailableReason));
        OnPropertyChanged(nameof(CanSetUp));
        OnPropertyChanged(nameof(CanConvert));
        RefreshPreview();
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        // 關閉對話框（Esc、關閉按鈕）時停止轉換；之後才送達的結果（包括剛好完成的轉換）一律丟棄，不放進搜尋欄
        if (e.PropertyName == nameof(IsOpen) && !IsOpen && IsConverting)
        {
            _generation++;
            _cancellation?.Cancel();
            State = SearchDescribeState.Editing;
        }
    }

    private static AiOutputLanguage InterfaceLanguage() =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? AiOutputLanguage.TraditionalChinese : AiOutputLanguage.English;

    private async Task RunAsync(IAiSearchConverter converter, AiSearchRequest request, long generation, CancellationToken cancellationToken)
    {
        AiSearchResult result;
        try
        {
            result = await converter.ConvertAsync(request, cancellationToken);
        }
#pragma warning disable CA1031 // 對話框不得因為轉換的非預期失敗而讓應用程式結束；以文字說明，失敗交給呼叫端記錄
        catch (Exception exception)
#pragma warning restore CA1031
        {
            if (generation == _generation)
            {
                Problem = _text["Unexpected"];
                State = SearchDescribeState.Failed;
            }

            _onFailure(exception);
            return;
        }

        // 之後又開始了另一次轉換，或對話框重新開啟過：這次的結果已經過期
        if (generation != _generation)
        {
            return;
        }

        switch (result.Outcome)
        {
            case AiSearchOutcome.Converted when result.Query is { } query:
                State = SearchDescribeState.Editing;
                Problem = null;
                Close();
                _bar.ShowPending(query, _text.Format("Note", result.Explanation));
                _workspace.Focus.MoveTo(FocusRegion.TitleSearch);
                break;
            case AiSearchOutcome.Cancelled:
                State = SearchDescribeState.Editing;
                Problem = _text["Stopped"];
                break;
            case AiSearchOutcome.Failed when result.Failures.Count > 0:
                Problem = AiText.Failure(result.Failures[0], _time);
                State = SearchDescribeState.Failed;
                break;
            default:
                Problem = _text["NotConvertible"];
                State = SearchDescribeState.Failed;
                break;
        }
    }

    private void RefreshPreview()
    {
        if (!IsPreviewVisible)
        {
            Preview = null;
            PreviewProblem = null;
            return;
        }

        if (UnavailableReason is not null || _converter is null)
        {
            Preview = null;
            PreviewProblem = UnavailableReason;
            return;
        }

        if (Description.Trim().Length == 0)
        {
            Preview = null;
            PreviewProblem = _text["Preview.Empty"];
            return;
        }

        try
        {
            Preview = _converter.Prepare(Description, _language()).Preview;
            PreviewProblem = null;
        }
        catch (AiGatewayException exception)
        {
            Preview = null;
            PreviewProblem = AiText.Failure(exception.Failure, _time);
        }
    }

    private void SetUp()
    {
        Close();
        _availability.OpenSettings();
    }

    private void OnAvailabilityChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(UnavailableReason));
        OnPropertyChanged(nameof(CanSetUp));
        OnPropertyChanged(nameof(CanConvert));
        RefreshPreview();
    }
}
