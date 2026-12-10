using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Compose;
using MailDesk.Core.Ai.Custom;
using MailDesk.Core.Ai.Reading;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Compose.Editor;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Ai.Compose;

/// <summary>撰寫助手需要的服務。</summary>
/// <param name="Assistant">撰寫助手；沒有時（AI 的服務不在容器中）動作不可用，以「尚未設定 AI」說明。</param>
/// <param name="Availability">AI 的可用性（「尚未設定 AI」與「設定 AI」）。</param>
public sealed record AiComposeServices(IAiComposeAssistant? Assistant, IAiAvailability Availability)
{
    /// <summary>介面語言；沒有指定時依介面文化：中文是台灣繁體中文，其他是英文。</summary>
    public Func<AiOutputLanguage>? Language { get; init; }

    /// <summary>自訂動作的執行；與 <see cref="Settings"/> 都有時列出適用於草稿的自訂動作，否則不列出。</summary>
    public IAiCustomActionService? CustomActions { get; init; }

    /// <summary>AI 的設定：自訂動作的清單與它的改變。</summary>
    public IAiSettingsService? Settings { get; init; }
}

/// <summary>
/// 撰寫區的 AI 撰寫助手（撰寫工具列的「AI」選單與撰寫區側邊的面板）：依指示起草、改寫選取的文字（潤飾、精簡、擴寫、語氣、翻譯、修正文法）、
/// 主旨建議與適用於草稿的自訂動作。建議以差異比較呈現，可以採用、重新產生或放棄。
/// </summary>
/// <remarks>
/// <para>
/// <b>採用時再次核對</b>：起草與改寫綁定請求當時編輯器讀出的範圍與文字，採用以編輯器的命令取代，編輯器只在範圍內的文字沒有改動、
/// 而且仍與當時的文字相同時取代（取代是編輯器中可以復原的一步）；否則不取代，說明「草稿在產生建議之後改變了」並提供插入到游標位置與重新產生。
/// 主旨建議只在主旨仍然是請求當時的主旨時取代。自訂動作與改寫一樣綁定範圍並以同樣的方式採用；建議回覆輸出的每一則回覆都是可以選擇的建議。
/// </para>
/// <para>
/// 輸入法組字期間不能採用，也不能插入；寄送中（編輯器唯讀）同樣不能。採用與插入是使用者的修改，草稿因此不再是未修改並且保存。
/// </para>
/// <para>
/// 撰寫助手<b>不會變更收件者與寄件身分，也沒有任何寄送的路徑</b>：它只讀取編輯器的選取與內容、主旨，並以取代、插入的命令與設定主旨修改草稿。
/// 只能在介面執行緒上使用。
/// </para>
/// </remarks>
public sealed class AiComposeAssistantViewModel : ObservableObject, IDisposable
{
    private static readonly string[] TranslateTags = ["zh-TW", "en", "ja", "ko", "zh-CN", "fr", "de", "es"];

    private readonly ComposeViewModel _compose;
    private readonly AiComposeServices _services;
    private readonly TimeProvider _time;
    private readonly SynchronizationContext _ui;
    private readonly Action<Exception> _reportFailure;
    private readonly Func<AiOutputLanguage> _language;
    private readonly StringTable _text = AiComposeStrings.Table;
    private IComposeEditor? _editor;
    private bool _isOpen;
    private AiComposeMode _mode = AiComposeMode.Rewrite;
    private string _instruction = string.Empty;
    private AiRewriteStyleOption _style;
    private AiLanguageOption _translateLanguage;
    private AiComposePhase _phase;
    private string? _problem;
    private string? _notice;
    private string? _staleText;
    private AiCustomAction? _custom;
    private IReadOnlyList<AiCustomAction> _customActions = [];
    private AiComposeSuggestionViewModel? _suggestion;
    private List<AiComposeSuggestionViewModel> _choices = [];
    private string? _footer;
    private bool _isPreviewVisible;
    private AiRequestPreview? _preview;
    private string? _previewProblem;
    private CancellationTokenSource? _cancellation;
    private long _generation;
    private long _previewGeneration;
    private bool _disposed;

    /// <param name="compose">撰寫檢視。</param>
    /// <param name="services">撰寫助手的服務。</param>
    /// <param name="time">把失敗的可以再試的時間轉成當地時間。</param>
    /// <param name="ui">介面執行緒的同步內容；設定改變的通知轉到這裡。</param>
    /// <param name="reportFailure">非預期的失敗（記錄用）。</param>
    internal AiComposeAssistantViewModel(ComposeViewModel compose, AiComposeServices services, TimeProvider time, SynchronizationContext ui, Action<Exception>? reportFailure)
    {
        _compose = compose;
        _services = services;
        _time = time;
        _ui = ui;
        _reportFailure = reportFailure ?? (_ => { });
        _language = services.Language ?? InterfaceLanguage;
        Styles = [.. Enum.GetValues<AiRewriteStyle>().Select(style => new AiRewriteStyleOption(style, AiComposeStrings.Get("Style." + style)))];
        _style = Styles[0];
        TranslateLanguages = [.. TranslateTags.Select(tag => new AiLanguageOption(new AiOutputLanguage(tag), LanguageName(tag)))];
        _translateLanguage = TranslateLanguages.First(option => option.Language != _language() && option.Language.Tag is "en" or "zh-TW");
        GenerateCommand = new RelayCommand(() => Observe(GenerateAsync()), () => CanGenerate);
        StopCommand = new RelayCommand(Stop, () => IsBusy);
        AdoptCommand = new RelayCommand(() => Observe(AdoptAsync()), () => CanAdopt);
        InsertAtCursorCommand = new RelayCommand(() => Observe(InsertAtCursorAsync()), () => CanInsertAtCursor);
        RegenerateCommand = new RelayCommand(() => Observe(RegenerateAsync()), () => CanGenerate);
        DiscardCommand = new RelayCommand(Discard, () => _suggestion is not null);
        TogglePreviewCommand = new RelayCommand(() => IsPreviewVisible = !IsPreviewVisible);
        SetUpCommand = new RelayCommand(_services.Availability.OpenSettings);
        CloseCommand = new RelayCommand(Close);
        _services.Availability.Changed += OnAvailabilityChanged;
        _compose.PropertyChanged += OnComposeChanged;
        if (_services.CustomActions is not null && _services.Settings is { } settings)
        {
            _customActions = settings.Current.CustomActionsFor(AiCustomActionScopes.Draft);
            settings.Changed += OnSettingsChanged;
        }

        AttachEditor(_compose.Editor);
    }

    /// <summary>面板要求取得焦點（開啟起草時把焦點放在指示）。</summary>
    public event EventHandler? FocusRequested;

    public string Title => _text["Title"];

    /// <summary>面板開啟中。</summary>
    public bool IsOpen
    {
        get => _isOpen;
        set => SetProperty(ref _isOpen, value);
    }

    /// <summary>面板目前的動作。只有執行自訂動作（<see cref="RunCustomAsync"/>）才會切換到 <see cref="AiComposeMode.Custom"/>，直接設定時忽略。</summary>
    public AiComposeMode Mode
    {
        get => _mode;
        set
        {
            if (value == AiComposeMode.Custom && _custom is null)
            {
                return;
            }

            if (SetProperty(ref _mode, value))
            {
                OnPropertyChanged(nameof(IsDraftMode));
                OnPropertyChanged(nameof(IsRewriteMode));
                OnPropertyChanged(nameof(IsSubjectMode));
                OnPropertyChanged(nameof(IsCustomMode));
                OnPropertyChanged(nameof(CustomAction));
                OnPropertyChanged(nameof(Hint));
                OnPropertyChanged(nameof(Sharing));
                RefreshCommands();
                RefreshPreview();
            }
        }
    }

    public bool IsDraftMode
    {
        get => _mode == AiComposeMode.Draft;
        set
        {
            if (value)
            {
                Mode = AiComposeMode.Draft;
            }
        }
    }

    public bool IsRewriteMode
    {
        get => _mode == AiComposeMode.Rewrite;
        set
        {
            if (value)
            {
                Mode = AiComposeMode.Rewrite;
            }
        }
    }

    public bool IsSubjectMode
    {
        get => _mode == AiComposeMode.Subject;
        set
        {
            if (value)
            {
                Mode = AiComposeMode.Subject;
            }
        }
    }

    /// <summary>面板目前的動作是自訂動作（<see cref="CustomAction"/>）。</summary>
    public bool IsCustomMode => _mode == AiComposeMode.Custom;

    /// <summary>面板目前的自訂動作；動作不是自訂動作時為 <see langword="null"/>。</summary>
    public AiCustomAction? CustomAction => _mode == AiComposeMode.Custom ? _custom : null;

    /// <summary>
    /// AI 選單列出的自訂動作：適用於草稿的自訂動作，依設定中的順序；設定改變時重新列出並引發屬性變更。
    /// 沒有自訂動作的服務或 AI 的設定時是空的。
    /// </summary>
    public IReadOnlyList<AiCustomAction> CustomActions => _customActions;

    /// <summary>起草的指示。</summary>
    public string Instruction
    {
        get => _instruction;
        set
        {
            if (SetProperty(ref _instruction, value ?? string.Empty))
            {
                RefreshCommands();
                RefreshPreview();
            }
        }
    }

    public IReadOnlyList<AiRewriteStyleOption> Styles { get; }

    public AiRewriteStyleOption Style
    {
        get => _style;
        set
        {
            if (value is not null && SetProperty(ref _style, value))
            {
                OnPropertyChanged(nameof(IsTranslate));
                RefreshPreview();
            }
        }
    }

    /// <summary>改寫方式是翻譯：顯示目標語言的選擇。</summary>
    public bool IsTranslate => _style.Style == AiRewriteStyle.Translate;

    public IReadOnlyList<AiLanguageOption> TranslateLanguages { get; }

    public AiLanguageOption TranslateLanguage
    {
        get => _translateLanguage;
        set
        {
            if (value is not null && SetProperty(ref _translateLanguage, value))
            {
                RefreshPreview();
            }
        }
    }

    /// <summary>動作的說明：改寫說明作用在選取的文字或整份內文，主旨建議說明只在主旨沒有改變時取代。</summary>
    public string Hint => AiComposeStrings.Get(_mode == AiComposeMode.Subject ? "Subject.Hint" : "Scope.Hint");

    /// <summary>會送出什麼。</summary>
    public string Sharing => AiComposeStrings.Get("Sharing." + _mode);

    /// <summary>不可用的原因（「尚未設定 AI」）；可用時為 <see langword="null"/>。</summary>
    public string? UnavailableReason => _services.Assistant is null
        ? _services.Availability.UnavailableReason ?? AiStrings.Get("NotConfigured")
        : _services.Availability.UnavailableReason;

    /// <summary>提供「設定 AI」。</summary>
    public bool CanSetUp => UnavailableReason is not null && _services.Availability.CanOpenSettings;

    public string SetUpText => _services.Availability.SetUpLabel;

    public AiComposePhase Phase
    {
        get => _phase;
        private set
        {
            if (SetProperty(ref _phase, value))
            {
                OnPropertyChanged(nameof(IsBusy));
                OnPropertyChanged(nameof(StatusText));
                RefreshCommands();
            }
        }
    }

    /// <summary>正在準備或產生。</summary>
    public bool IsBusy => _phase is AiComposePhase.Preparing or AiComposePhase.Running;

    /// <summary>進行中的狀態文字；沒有進行中的工作時為 <see langword="null"/>。</summary>
    public string? StatusText => _phase switch
    {
        AiComposePhase.Preparing => AiComposeStrings.Get("Preparing"),
        AiComposePhase.Running => AiComposeStrings.Get("Generating"),
        _ => null,
    };

    /// <summary>問題的說明（失敗的原因、無法採用、組字中）；沒有時為 <see langword="null"/>。</summary>
    public string? Problem
    {
        get => _problem;
        private set => SetProperty(ref _problem, value);
    }

    /// <summary>完成的說明（已採用、已插入）；沒有時為 <see langword="null"/>。</summary>
    public string? Notice
    {
        get => _notice;
        private set => SetProperty(ref _notice, value);
    }

    /// <summary>目前的建議；沒有時為 <see langword="null"/>。</summary>
    public AiComposeSuggestionViewModel? Suggestion
    {
        get => _suggestion;
        private set
        {
            if (SetProperty(ref _suggestion, value))
            {
                if (value is null || !_choices.Contains(value))
                {
                    _choices = [];
                }

                OnPropertyChanged(nameof(Choices));
                OnPropertyChanged(nameof(HasChoices));
                OnPropertyChanged(nameof(SelectedChoice));
                OnPropertyChanged(nameof(HasSuggestion));
                StaleText = null;
                RefreshCommands();
            }
        }
    }

    public bool HasSuggestion => _suggestion is not null;

    /// <summary>建議回覆輸出的自訂動作產生多則回覆時，可以選擇的各則建議；其他時候是空的。</summary>
    public IReadOnlyList<AiComposeSuggestionViewModel> Choices => _choices;

    public bool HasChoices => _choices.Count > 0;

    /// <summary>
    /// 選擇的回覆：設定為 <see cref="Choices"/> 中的一則時，它成為目前的建議，以同樣的方式採用（由編輯器核對綁定的範圍）。
    /// 其他的值忽略。
    /// </summary>
    public AiComposeSuggestionViewModel? SelectedChoice
    {
        get => _suggestion;
        set
        {
            if (value is not null && _choices.Contains(value))
            {
                Suggestion = value;
            }
        }
    }

    /// <summary>
    /// 採用時發現草稿（或主旨）在產生建議之後改變了，所以沒有取代：說明的文字。沒有時為 <see langword="null"/>。
    /// 起草與改寫這時提供插入到游標位置。
    /// </summary>
    public string? StaleText
    {
        get => _staleText;
        private set
        {
            if (SetProperty(ref _staleText, value))
            {
                OnPropertyChanged(nameof(IsStale));
                RefreshCommands();
            }
        }
    }

    public bool IsStale => _staleText is not null;

    /// <summary>輸入法正在組字：不能採用與插入。</summary>
    public bool IsComposing => _editor?.IsComposing == true;

    /// <summary>組字中的說明；不是組字中或沒有建議時為 <see langword="null"/>。</summary>
    public string? ComposingNotice => IsComposing && _suggestion is not null ? AiComposeStrings.Get("ComposingNotice") : null;

    /// <summary>可以採用：有建議、還沒發現改變、不是組字中、不是寄送中（主旨建議不受編輯器影響）。</summary>
    public bool CanAdopt => _suggestion is { } suggestion && !IsStale && !IsBusy
        && (suggestion.Mode == AiComposeMode.Subject || (!IsComposing && !_compose.IsEditorLocked));

    /// <summary>可以插入到游標位置：起草或改寫的建議被發現草稿已改變之後，而且不是組字中、不是寄送中。</summary>
    public bool CanInsertAtCursor => _suggestion is { Mode: not AiComposeMode.Subject } && IsStale && !IsBusy && !IsComposing && !_compose.IsEditorLocked;

    /// <summary>可以產生：AI 可用、沒有進行中的工作，起草要有指示。</summary>
    public bool CanGenerate => UnavailableReason is null && !IsBusy && (_mode != AiComposeMode.Draft || _instruction.Trim().Length > 0);

    /// <summary>頁尾：模型、用量與費用；沒有結果時為 <see langword="null"/>。</summary>
    public string? Footer
    {
        get => _footer;
        private set => SetProperty(ref _footer, value);
    }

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

    public string PreviewToggleText => AiComposeStrings.Get(_isPreviewVisible ? "Preview.Hide" : "Preview.Show");

    /// <summary>將送出的內容；產生建議之後是實際交給閘道的請求的檢視。</summary>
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

    /// <summary>無法顯示將送出的內容的原因；有內容或不顯示時為 <see langword="null"/>。</summary>
    public string? PreviewProblem
    {
        get => _previewProblem;
        private set => SetProperty(ref _previewProblem, value);
    }

    public string PreviewEndpoint => _preview?.Endpoint is { } endpoint
        ? AiComposeStrings.Format("Preview.Endpoint", endpoint.Origin + endpoint.Path, AiText.Location(endpoint.IsLocal))
        : string.Empty;

    public string PreviewModel => _preview?.Endpoint is { } endpoint
        ? AiComposeStrings.Format("Preview.Model", endpoint.ModelDisplayName, endpoint.ModelId)
        : string.Empty;

    public string PreviewSize => _preview is { } preview
        ? AiComposeStrings.Format("Preview.Size", AiText.Tokens(preview.EstimatedInputTokens))
        : string.Empty;

    public string PreviewText => _preview is { Segments: [{ } segment, ..] } ? segment.Text : string.Empty;

    public IRelayCommand GenerateCommand { get; }

    public IRelayCommand StopCommand { get; }

    public IRelayCommand AdoptCommand { get; }

    public IRelayCommand InsertAtCursorCommand { get; }

    public IRelayCommand RegenerateCommand { get; }

    public IRelayCommand DiscardCommand { get; }

    public IRelayCommand TogglePreviewCommand { get; }

    public IRelayCommand SetUpCommand { get; }

    public IRelayCommand CloseCommand { get; }

    /// <summary>最近一次的工作（產生、採用、插入、預覽）；供呼叫端等待。</summary>
    public Task CurrentWork { get; private set; } = Task.CompletedTask;

    /// <summary>開啟面板並切換到 <paramref name="mode"/>；起草時要求把焦點放在指示。</summary>
    public void Open(AiComposeMode mode)
    {
        Mode = mode;
        IsOpen = true;
        if (mode == AiComposeMode.Draft)
        {
            FocusRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>開啟或關閉面板。</summary>
    public void Toggle()
    {
        if (IsOpen)
        {
            Close();
        }
        else
        {
            Open(_mode);
        }
    }

    /// <summary>關閉面板；進行中的工作繼續，建議保留到放棄或重新產生。</summary>
    public void Close() => IsOpen = false;

    /// <summary>以面板目前的動作與參數產生建議（「產生建議」）。不可用或進行中時不做任何事。</summary>
    public Task GenerateAsync()
    {
        if (!CanGenerate)
        {
            return Task.CompletedTask;
        }

        return Start(_mode, _style.Style, _style.Style == AiRewriteStyle.Translate ? _translateLanguage.Language : null, _instruction, CustomAction);
    }

    /// <summary>以指定的方式改寫（AI 選單的項目）：開啟面板、切換到改寫並立即產生。</summary>
    /// <param name="style">改寫的方式。</param>
    /// <param name="translateTo">翻譯的目標語言；只有翻譯需要，沒有時使用面板目前選的語言。</param>
    public Task RewriteAsync(AiRewriteStyle style, AiOutputLanguage? translateTo = null)
    {
        Style = Styles.First(option => option.Style == style);
        if (translateTo is not null)
        {
            TranslateLanguage = TranslateLanguages.FirstOrDefault(option => option.Language == translateTo) ?? TranslateLanguage;
        }

        Open(AiComposeMode.Rewrite);
        return GenerateAsync();
    }

    /// <summary>建議主旨（AI 選單的項目）：開啟面板、切換到主旨建議並立即產生。</summary>
    public Task SuggestSubjectAsync()
    {
        Open(AiComposeMode.Subject);
        return GenerateAsync();
    }

    /// <summary>
    /// 執行自訂動作（AI 選單的項目）：開啟面板、切換到這個自訂動作並立即產生。自訂動作作用在選取的文字（沒有選取時是整份內文），
    /// 建議與改寫一樣以差異比較呈現，採用時由編輯器核對綁定的範圍與文字之後取代；建議回覆輸出的每一則回覆都列在 <see cref="Choices"/>。
    /// 沒有自訂動作的服務時不做任何事；不可用或進行中時只切換、不產生。
    /// </summary>
    /// <param name="action">適用於草稿的自訂動作（<see cref="CustomActions"/> 的一項）。</param>
    public Task RunCustomAsync(AiCustomAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_services.CustomActions is null || _services.Settings is null)
        {
            return Task.CompletedTask;
        }

        UseCustom(action);
        Open(AiComposeMode.Custom);
        return GenerateAsync();
    }

    /// <summary>停止進行中的工作；沒有時不做任何事。</summary>
    public void Stop()
    {
        if (IsBusy)
        {
            _cancellation?.Cancel();
        }
    }

    /// <summary>
    /// 採用建議。起草與改寫以編輯器的命令取代綁定的範圍：草稿在產生建議之後改變了（範圍內的文字被改動、頁面重新載入或換了草稿）時不取代，
    /// 說明原因並提供插入到游標位置；主旨建議只在主旨仍然是請求當時的主旨時取代。組字中、寄送中或沒有建議時不做任何事。
    /// </summary>
    public Task AdoptAsync()
    {
        if (_suggestion is not { } suggestion || IsStale || IsBusy)
        {
            return Task.CompletedTask;
        }

        if (suggestion.Mode == AiComposeMode.Subject)
        {
            AdoptSubject(suggestion);
            return Task.CompletedTask;
        }

        if (IsComposing || _compose.IsEditorLocked)
        {
            Problem = AiComposeStrings.Get(IsComposing ? "Problem.Composing" : "Problem.Locked");
            return Task.CompletedTask;
        }

        ComposeEditorTextRange range = suggestion.Range!;
        return Track(ApplyAsync(suggestion, ComposeEditorCommand.ReplaceRange(range.RangeId, range.Text, suggestion.Text), "Adopted"));
    }

    /// <summary>把建議插入到游標位置（草稿已改變、不能取代之後）。組字中、寄送中或不能插入時不做任何事。</summary>
    public Task InsertAtCursorAsync()
    {
        if (!CanInsertAtCursor || _suggestion is not { } suggestion)
        {
            return Task.CompletedTask;
        }

        return Track(ApplyAsync(suggestion, ComposeEditorCommand.InsertText(suggestion.Text), "Inserted"));
    }

    /// <summary>
    /// 以建議原本的動作與參數，針對目前的草稿重新產生。自訂動作的建議以同一個自訂動作重新產生（設定中仍然列出它時使用最新的內容），
    /// 改寫的建議以原本的改寫方式（翻譯時連同目標語言）重新產生，都不受面板目前的選擇影響。
    /// </summary>
    public Task RegenerateAsync()
    {
        if (_suggestion is { } suggestion)
        {
            if (suggestion.CustomRequest is { } custom)
            {
                UseCustom(_customActions.FirstOrDefault(action => action.Id == custom.Action.Id) ?? custom.Action);
            }

            if (suggestion.Request is { Style: { } style } request)
            {
                Style = Styles.First(option => option.Style == style);
                if (request.TranslateTo is { } language)
                {
                    TranslateLanguage = TranslateLanguages.FirstOrDefault(option => option.Language == language) ?? TranslateLanguage;
                }
            }

            Mode = suggestion.Mode;
        }

        return GenerateAsync();
    }

    /// <summary>放棄建議。</summary>
    public void Discard()
    {
        Suggestion = null;
        Problem = null;
        Phase = AiComposePhase.Idle;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _generation++;
        _previewGeneration++;
        _cancellation?.Cancel();
        _services.Availability.Changed -= OnAvailabilityChanged;
        _compose.PropertyChanged -= OnComposeChanged;
        if (_services.Settings is { } settings)
        {
            settings.Changed -= OnSettingsChanged;
        }

        AttachEditor(null);
    }

    private static AiOutputLanguage InterfaceLanguage() =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? AiOutputLanguage.TraditionalChinese : AiOutputLanguage.English;

    private static string LanguageName(string tag)
    {
        try
        {
            return CultureInfo.GetCultureInfo(tag).NativeName;
        }
        catch (CultureNotFoundException)
        {
            return tag;
        }
    }

    private Task Track(Task work)
    {
        CurrentWork = work;
        return work;
    }

    private Task Start(AiComposeMode mode, AiRewriteStyle style, AiOutputLanguage? translateTo, string instruction, AiCustomAction? custom)
    {
        // 上一次的權杖可能還在已過期的工作中使用，所以只取消不釋放；沒有計時器的取消來源不需要釋放
        _cancellation?.Cancel();
        _cancellation = new CancellationTokenSource();
        long generation = ++_generation;
        Suggestion = null;
        Problem = null;
        Notice = null;
        Footer = null;
        Phase = AiComposePhase.Preparing;
        return Track(RunAsync(mode, style, translateTo, instruction, custom, generation, _cancellation.Token));
    }

    private async Task RunAsync(
        AiComposeMode mode,
        AiRewriteStyle style,
        AiOutputLanguage? translateTo,
        string instruction,
        AiCustomAction? custom,
        long generation,
        CancellationToken cancellationToken)
    {
        try
        {
            Prepared prepared = await PrepareAsync(mode, style, translateTo, instruction, custom, cancellationToken);
            if (generation != _generation)
            {
                return;
            }

            if (prepared.Preview is not { } preview)
            {
                Finish(prepared.Problem);
                return;
            }

            if (_isPreviewVisible)
            {
                _previewGeneration++;
                Preview = preview;
                PreviewProblem = null;
            }

            Phase = AiComposePhase.Running;
            IAiTask task = prepared.Custom is { } customRequest
                ? await _services.CustomActions!.StartAsync(customRequest, cancellationToken)
                : await _services.Assistant!.StartAsync(prepared.Request!, cancellationToken);
            AiTaskSnapshot final;
            using (cancellationToken.Register(task.Cancel))
            {
                final = await task.Completion;
            }

            if (generation != _generation)
            {
                return;
            }

            Footer = FooterFor(final);
            switch (final.State)
            {
                case AiTaskState.Cancelled:
                    Finish(AiComposeStrings.Get("Stopped"));
                    return;
                case AiTaskState.Failed:
                    Finish(final.Failures.Count > 0 ? AiText.Failure(final.Failures[0], _time) : AiComposeStrings.Get("Problem.NoSuggestion"));
                    return;
            }

            List<AiComposeSuggestionViewModel> suggestions = prepared.Custom is { } done
                ? CustomSuggestions(done, final, prepared.Range!)
                : _services.Assistant!.ParseSuggestion(prepared.Request!, final) is { } suggestion
                    ? [new AiComposeSuggestionViewModel(prepared.Request!, suggestion, prepared.Range)]
                    : [];
            if (suggestions.Count == 0)
            {
                bool truncated = final.Gaps.Any(gap => gap.Kind == AiGapKind.OutputTruncated);
                AiFailure? interrupted = final.Gaps.Select(gap => gap.Failure).OfType<AiFailure>().FirstOrDefault();
                Finish(interrupted is not null ? AiText.Failure(interrupted, _time) : AiComposeStrings.Get(truncated ? "Problem.Truncated" : "Problem.NoSuggestion"));
                return;
            }

            _choices = suggestions.Count > 1 ? suggestions : [];
            Suggestion = suggestions[0];
            Phase = AiComposePhase.Ready;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (generation == _generation)
            {
                Finish(AiComposeStrings.Get("Stopped"));
            }
        }
        catch (AiGatewayException exception)
        {
            if (generation == _generation)
            {
                Finish(AiText.Failure(exception.Failure, _time));
            }
        }
        catch (AiComposeException exception)
        {
            if (generation == _generation)
            {
                Finish(ProblemText(exception.Problem, mode));
            }
        }
#pragma warning disable CA1031 // 面板不得因為非預期的失敗而讓應用程式結束；以文字說明，失敗交給呼叫端記錄
        catch (Exception exception)
#pragma warning restore CA1031
        {
            if (generation == _generation)
            {
                Finish(AiComposeStrings.Get("Problem.Unexpected"));
            }

            _reportFailure(exception);
        }
    }

    /// <summary>
    /// 建構請求：起草、改寫與自訂動作先向編輯器讀出選取（沒有可用的選取時是整份內文），主旨建議讀出內文（不含簽名與引文）與目前的主旨。
    /// <paramref name="custom"/> 有值時由自訂動作的服務建構。不能建構時傳回問題的說明。
    /// </summary>
    private async Task<Prepared> PrepareAsync(
        AiComposeMode mode,
        AiRewriteStyle style,
        AiOutputLanguage? translateTo,
        string instruction,
        AiCustomAction? custom,
        CancellationToken cancellationToken)
    {
        if (_services.Assistant is not { } assistant || UnavailableReason is not null)
        {
            return new Prepared(null, null, UnavailableReason ?? AiStrings.Get("NotConfigured"));
        }

        if (!_compose.HasEditorDocument || _editor is not { } editor)
        {
            return new Prepared(null, null, AiComposeStrings.Get("Problem.EditorNotReady"));
        }

        var options = new AiComposeOptions(_language());
        AiComposeDraft draft = _compose.AssistantDraft();
        if (mode == AiComposeMode.Subject)
        {
            ComposeEditorContentResult content = await editor.RequestContentAsync(cancellationToken);
            if (content is not { Status: ComposeEditorStatus.Applied, Content: { } body })
            {
                return new Prepared(null, null, AiComposeStrings.Get(content.Status == ComposeEditorStatus.Composing ? "Problem.Composing" : "Problem.EditorNotReady"));
            }

            AiComposeRequest subject = await assistant.PrepareSubjectAsync(draft, body.UserText, _compose.Subject, options, cancellationToken);
            return new Prepared(subject, null, null);
        }

        ComposeEditorTextRangeResult selection = await editor.RequestSelectionAsync(cancellationToken);
        if (selection is not { Status: ComposeEditorStatus.Applied, Range: { } range })
        {
            return new Prepared(null, null, AiComposeStrings.Get(selection.Status == ComposeEditorStatus.Composing ? "Problem.Composing" : "Problem.EditorNotReady"));
        }

        if (custom is not null)
        {
            if (range.Text.Trim().Length == 0)
            {
                return new Prepared(null, null, AiComposeStrings.Get("Problem.NothingToRewrite"));
            }

            var input = new AiCustomDraftInput(draft.Draft, draft.Revision, range.Text) { IsSelection = !range.IsWholeBody, Account = draft.Account };
            return new Prepared(null, range, null) { Custom = _services.CustomActions!.PrepareForDraft(custom, input, _language()) };
        }

        var target = new AiComposeTarget(range.Text, !range.IsWholeBody);
        AiComposeRequest request = mode == AiComposeMode.Draft
            ? await assistant.PrepareDraftAsync(draft, instruction, target, options, cancellationToken)
            : await assistant.PrepareRewriteAsync(draft, style, target, options, translateTo, cancellationToken);
        return new Prepared(request, range, null);
    }

    private void Finish(string? problem)
    {
        Problem = problem;
        Phase = AiComposePhase.Idle;
    }

    private void AdoptSubject(AiComposeSuggestionViewModel suggestion)
    {
        if (!string.Equals(_compose.Subject, suggestion.Original, StringComparison.Ordinal))
        {
            StaleText = AiComposeStrings.Get("Stale.Subject");
            return;
        }

        _compose.Subject = suggestion.Text;
        if (!_compose.IsSubjectVisible)
        {
            _compose.ShowSubjectCommand.Execute(null);
        }

        Suggestion = null;
        Problem = null;
        Notice = AiComposeStrings.Get("Adopted.Subject");
        Phase = AiComposePhase.Idle;
    }

    /// <summary>
    /// 以編輯器的命令取代或插入：套用時建議完成；編輯器拒絕（範圍內的文字改變了、範圍已作廢、頁面不在）時標示草稿已改變。
    /// </summary>
    private async Task ApplyAsync(AiComposeSuggestionViewModel suggestion, ComposeEditorCommand command, string doneKey)
    {
        ComposeEditorStatus status = await _compose.RunAssistantEditAsync(command);
        if (!ReferenceEquals(suggestion, _suggestion))
        {
            return;
        }

        switch (status)
        {
            case ComposeEditorStatus.Applied:
                Suggestion = null;
                Problem = null;
                Notice = AiComposeStrings.Get(doneKey);
                Phase = AiComposePhase.Idle;
                _compose.Editor?.Focus(ComposeEditorFocusPosition.Restore);
                break;
            case ComposeEditorStatus.Rejected or ComposeEditorStatus.PageLost or ComposeEditorStatus.NotStarted when command.Name == "replaceRange":
                StaleText = AiComposeStrings.Get("Stale.Draft");
                Problem = null;
                break;
            case ComposeEditorStatus.Composing:
                Problem = AiComposeStrings.Get("Problem.Composing");
                break;
            default:
                Problem = AiComposeStrings.Get("Problem.AdoptFailed");
                break;
        }
    }

    /// <summary>
    /// 自訂動作的結果轉成撰寫助手的建議，綁定請求當時讀出的範圍。只有完成的結果才成為建議（被截斷或中斷的輸出不會取代草稿）；
    /// 文字輸出是一則建議，建議回覆輸出的每一則回覆各是一則建議。
    /// </summary>
    private List<AiComposeSuggestionViewModel> CustomSuggestions(AiCustomDraftRequest request, AiTaskSnapshot final, ComposeEditorTextRange range)
    {
        if (final.State != AiTaskState.Completed)
        {
            return [];
        }

        IAiCustomActionService service = _services.CustomActions!;
        if (request.Action.Output == AiCustomActionOutput.ReplySuggestions)
        {
            IReadOnlyList<AiReplySuggestion> replies = service.ParseReplies(final)?.Replies ?? [];
            return
            [
                .. replies
                    .Select(reply => (reply.Tone, Text: SuggestionText(range.Text, reply.Body)))
                    .Where(reply => reply.Text is not null)
                    .Select((reply, index) => new AiComposeSuggestionViewModel(
                        request,
                        reply.Text!,
                        range,
                        AiComposeStrings.Format("Reply.Choice", index + 1, AiComposeStrings.Get("Reply.Tone." + reply.Tone)))),
            ];
        }

        return SuggestionText(range.Text, service.ParseDraftText(final)) is { } text ? [new AiComposeSuggestionViewModel(request, text, range, null)] : [];
    }

    /// <summary>
    /// 整理自訂動作的文字，與撰寫助手的建議相同：LF 換行、去掉換行與 Tab 以外的控制字元、去掉前後的空白，再保留原文開頭與結尾的空白
    /// （例如選取結尾的空行），所以取代之後段落之間的間隔不變。整理之後是空白時為 <see langword="null"/>。原文一定不是空白（空白時不會建構請求）。
    /// </summary>
    private static string? SuggestionText(string original, string? text)
    {
        string cleaned = string.Concat((text ?? string.Empty).ReplaceLineEndings("\n").Where(c => !char.IsControl(c) || c is '\n' or '\t')).Trim();
        if (cleaned.Length == 0)
        {
            return null;
        }

        string leading = original[..(original.Length - original.TrimStart().Length)];
        string trailing = original[original.TrimEnd().Length..];
        return leading + cleaned + trailing;
    }

    private static string ProblemText(AiComposeProblem problem, AiComposeMode mode) => problem switch
    {
        AiComposeProblem.TooLong => AiComposeStrings.Get("Problem.TooLong"),
        _ when mode == AiComposeMode.Subject => AiComposeStrings.Get("Problem.NothingForSubject"),
        _ => AiComposeStrings.Get("Problem.NothingToRewrite"),
    };

    private static string? FooterFor(AiTaskSnapshot snapshot)
    {
        if (snapshot.Model is not { } model)
        {
            return null;
        }

        string name = model.ResponseModel ?? model.DisplayName;
        AiUsageTotals usage = snapshot.Usage;
        if (usage.InputTokens is not { } input || usage.OutputTokens is not { } output)
        {
            return AiComposeStrings.Format("Footer.UsageUnknown", name);
        }

        string cost = usage.CostUsd is { } usd ? AiText.Cost(usd) : AiStrings.Get("CostUnknown");
        return AiComposeStrings.Format("Footer", name, AiText.Tokens(input), AiText.Tokens(output), cost);
    }

    /// <summary>顯示中的預覽跟著參數更新：以目前的選取或內文建構一次請求（不送出）。</summary>
    private void RefreshPreview()
    {
        long generation = ++_previewGeneration;
        if (!_isPreviewVisible)
        {
            Preview = null;
            PreviewProblem = null;
            return;
        }

        if (_mode == AiComposeMode.Draft && _instruction.Trim().Length == 0)
        {
            Preview = null;
            PreviewProblem = AiComposeStrings.Get("Problem.InstructionRequired");
            return;
        }

        PreviewProblem = AiComposeStrings.Get("Preview.Preparing");
        Track(LoadPreviewAsync(generation));
    }

    private async Task LoadPreviewAsync(long generation)
    {
        Prepared prepared;
        try
        {
            prepared = await PrepareAsync(_mode, _style.Style, IsTranslate ? _translateLanguage.Language : null, _instruction, CustomAction, CancellationToken.None);
        }
        catch (AiGatewayException exception)
        {
            prepared = new Prepared(null, null, AiText.Failure(exception.Failure, _time));
        }
        catch (AiComposeException exception)
        {
            prepared = new Prepared(null, null, ProblemText(exception.Problem, _mode));
        }
#pragma warning disable CA1031 // 預覽的非預期失敗只說明並記錄，不影響撰寫
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _reportFailure(exception);
            prepared = new Prepared(null, null, AiComposeStrings.Get("Problem.Unexpected"));
        }

        if (generation != _previewGeneration)
        {
            return;
        }

        Preview = prepared.Preview;
        PreviewProblem = prepared.Problem;
    }

    private void RefreshCommands()
    {
        OnPropertyChanged(nameof(CanGenerate));
        OnPropertyChanged(nameof(CanAdopt));
        OnPropertyChanged(nameof(CanInsertAtCursor));
        OnPropertyChanged(nameof(IsComposing));
        OnPropertyChanged(nameof(ComposingNotice));
        GenerateCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        AdoptCommand.NotifyCanExecuteChanged();
        InsertAtCursorCommand.NotifyCanExecuteChanged();
        RegenerateCommand.NotifyCanExecuteChanged();
        DiscardCommand.NotifyCanExecuteChanged();
    }

    private void AttachEditor(IComposeEditor? editor)
    {
        if (ReferenceEquals(editor, _editor))
        {
            return;
        }

        if (_editor is not null)
        {
            _editor.CompositionChanged -= OnCompositionChanged;
        }

        _editor = editor;
        if (_editor is not null)
        {
            _editor.CompositionChanged += OnCompositionChanged;
        }

        RefreshCommands();
    }

    private void OnCompositionChanged(object? sender, EventArgs e) => RefreshCommands();

    private void OnComposeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ComposeViewModel.Editor) or null or "")
        {
            AttachEditor(_compose.Editor);
        }

        if (e.PropertyName is nameof(ComposeViewModel.IsEditorLocked) or null or "")
        {
            RefreshCommands();
        }
    }

    private void OnAvailabilityChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(UnavailableReason));
        OnPropertyChanged(nameof(CanSetUp));
        RefreshCommands();
        RefreshPreview();
    }

    /// <summary>切換面板目前的自訂動作（動作不是自訂動作時只記住，切換過去時使用）。</summary>
    private void UseCustom(AiCustomAction action)
    {
        _custom = action;
        OnPropertyChanged(nameof(CustomAction));
        if (_mode == AiComposeMode.Custom)
        {
            RefreshPreview();
        }
    }

    private void OnSettingsChanged(object? sender, AiSettingsChangedEventArgs e) => _ui.Post(_ => RefreshCustomActions(), null);

    /// <summary>
    /// 重新列出自訂動作。面板目前的自訂動作仍然列出時換成最新的內容；不再列出（刪除了或不再適用於草稿）時面板回到改寫。
    /// 已經產生的建議不受影響。
    /// </summary>
    private void RefreshCustomActions()
    {
        if (_disposed)
        {
            return;
        }

        IReadOnlyList<AiCustomAction> actions = _services.Settings!.Current.CustomActionsFor(AiCustomActionScopes.Draft);
        if (actions.SequenceEqual(_customActions))
        {
            return;
        }

        _customActions = actions;
        OnPropertyChanged(nameof(CustomActions));
        if (_custom is not { } current || actions.Contains(current))
        {
            return;
        }

        if (actions.FirstOrDefault(action => action.Id == current.Id) is { } latest)
        {
            UseCustom(latest);
            return;
        }

        if (_mode == AiComposeMode.Custom)
        {
            Mode = AiComposeMode.Rewrite;
        }

        _custom = null;
    }

    private void Observe(Task work) => _ = ObserveAsync(work);

    private async Task ObserveAsync(Task work)
    {
        try
        {
            await work;
        }
        catch (OperationCanceledException)
        {
            // 撰寫檢視已經結束
        }
#pragma warning disable CA1031 // 背景工作的失敗不得讓應用程式結束；交給記錄
        catch (Exception exception)
        {
            _reportFailure(exception);
        }
#pragma warning restore CA1031
    }

    /// <summary>建構的結果：撰寫助手或自訂動作的請求與綁定的範圍，或不能建構的原因。</summary>
    private sealed record Prepared(AiComposeRequest? Request, ComposeEditorTextRange? Range, string? Problem)
    {
        /// <summary>自訂動作的請求；有值時 <see cref="Request"/> 為 <see langword="null"/>。</summary>
        public AiCustomDraftRequest? Custom { get; init; }

        /// <summary>將送出的內容（也就是實際交給閘道的請求的檢視）；不能建構時為 <see langword="null"/>。</summary>
        public AiRequestPreview? Preview => Request?.Preview ?? Custom?.Preview;
    }
}
