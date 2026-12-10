using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Ai.Compose;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Compose.Recipients;
using MailDesk.Core.Compose.Signatures;
using MailDesk.Core.Compose.Templates;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Presentation.Ai.Compose;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Compose.Editor;
using MailDesk.Presentation.Compose.Management;
using MailDesk.Presentation.Compose.Recipients;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Reading.Safety;
using MailDesk.Presentation.Reminders;

namespace MailDesk.Presentation.Compose;

/// <summary>撰寫檢視需要的服務。</summary>
/// <param name="Drafts">草稿服務。</param>
/// <param name="Identities">寄件身分。</param>
/// <param name="Suggestions">收件者的自動完成來源。</param>
/// <param name="Time">時間來源（自動儲存的計時與保存時間的顯示）。</param>
/// <param name="Ui">介面執行緒的同步內容；草稿服務的通知與計時器轉到這裡。</param>
public sealed record ComposeServices(
    IDraftService Drafts,
    IIdentityDirectory Identities,
    IRecipientSuggestions Suggestions,
    TimeProvider Time,
    SynchronizationContext Ui)
{
    /// <summary>簽名內容；沒有時切換身分不插入簽名。</summary>
    public ISignatureSource? Signatures { get; init; }

    /// <summary>簽名的清單與圖片的複製；沒有時簽名選單不可用，插入的簽名不帶圖片。</summary>
    public ISignatureLibrary? SignatureLibrary { get; init; }

    /// <summary>範本；沒有時插入範本不可用。</summary>
    public ITemplateLibrary? Templates { get; init; }

    /// <summary>身分的管理；有時身分改變（例如在管理視窗刪除了別名）後重新讀取寄件者選擇器的項目。</summary>
    public IIdentityManager? IdentityManager { get; init; }

    /// <summary>短暫通知（附件被拒絕、貼上的內容被移除）；沒有時不顯示。</summary>
    public ToastService? Toasts { get; init; }

    /// <summary>背景工作的非預期失敗（記錄用）；預設忽略。</summary>
    public Action<Exception>? ReportFailure { get; init; }

    /// <summary>
    /// 討論串的內容；有時回覆與全部回覆的撰寫檢視讀取來源郵件，回覆地址與寄件者的可註冊網域不同時在收件者旁顯示警示。
    /// 沒有時不顯示這個警示。
    /// </summary>
    public IThreadReader? Threads { get; init; }

    /// <summary>通訊錄的群組；有時收件者的自動完成列出群組，選擇時展開為成員。</summary>
    public IContactGroupDirectory? Groups { get; init; }

    /// <summary>AI 撰寫助手；沒有時（以範例資料啟動）撰寫檢視沒有 AI 選單與面板（<see cref="ComposeViewModel.Assistant"/> 為 <see langword="null"/>）。</summary>
    public AiComposeServices? Ai { get; init; }
}

/// <summary>撰寫檢視要求把鍵盤焦點移到的位置。</summary>
public enum ComposeFocusTarget
{
    To,
    Subject,
    Body,

    /// <summary>寄件者的選擇器（寄送被沒有寄件者或寄件者無法使用擋下時）。</summary>
    Identity,

    /// <summary>附件清單（寄送被失敗的附件或附件的總和擋下時）。</summary>
    Attachments,

    /// <summary>「傳送」按鈕（寄送要求：由使用者自己按下傳送）。</summary>
    Send,
}

/// <summary>
/// 撰寫檢視（閱讀區內嵌與獨立視窗共用）：寄件者、收件者、主旨、格式工具列、編輯器、附件、保存狀態，以及自動儲存與關閉。
/// </summary>
/// <remarks>
/// <para>
/// <b>生命週期</b>：以 <see cref="LoadAsync"/> 讀取並開啟草稿，以 <see cref="AttachEditor"/> 接上承載檢視中的編輯器
/// （彈出為獨立視窗時先 <see cref="DetachEditor"/> 再接上新的編輯器，內容不經過關閉與重新開啟）。
/// 關閉一律經由 <see cref="CloseAsync"/>（保存後清除開啟中，未修改的草稿被刪除）或 <see cref="DiscardAsync"/>；
/// 草稿在別處被捨棄、寄出或刪除時檢視自己結束。三者最後都引發 <see cref="Closed"/>，承載者據此移除檢視。
/// </para>
/// <para>
/// <b>未修改</b>：編輯器回報的使用者編輯、收件者、主旨、身分的改變與使用者下的編輯器命令（格式、連結、插入圖片）使草稿成為已修改；
/// 主機造成的改變（載入文件、簽名的自動替換、匯入）與引文的展開摺疊不算。
/// </para>
/// <para>所有成員只能在介面執行緒上使用。</para>
/// </remarks>
public sealed class ComposeViewModel : ObservableObject, IDisposable
{
    private const string EmptyHtmlDocument = """{"type":"doc","content":[{"type":"paragraph"}]}""";
    private const int StaleRetries = 3;

    private readonly ComposeServices _services;
    private readonly StringTable _text = ComposeStrings.Table;
    private readonly StringTable _safetyText = MailSafetyStrings.Table;
    private readonly ComposeAutoSave _autoSave;
    private readonly Dictionary<long, (string ContentId, ComposeEditorImage Image)> _images = [];
    private IReadOnlyList<SendingIdentity> _identities = [];
    private IReadOnlyList<ComposeIdentityOption> _identityOptions = [];
    private ComposeIdentityOption? _selectedIdentity;
    private IComposeEditor? _editor;
    private IDisposable? _watch;
    private DraftServerStatus _server = new(DraftServerState.Pending);
    private DraftKind _kind;
    private AccountId _account;
    private ThreadId? _thread;
    private MessageId? _source;
    private DraftFormat _format;
    private string? _document;
    private string? _bodyHtml;
    private string? _bodyText;
    private string? _pendingImport;
    private string _subject = string.Empty;
    private string? _notice;
    private string? _replyAddressWarning;
    private string? _replyAddressDetail;
    private IReadOnlyList<EmailAddress> _replyOutside = [];
    private EmailAddress? _replySender;
    private DateTimeOffset? _savedAt;
    private long _revision;
    private bool _showSubjectByDefault = true;
    private bool _subjectExpanded;
    private bool _userModified;
    private bool _pristineAtLoad;
    private bool _editorHasDocument;
    private bool _sessionPrepared;
    private bool _focusBodyWhenReady;
    private ComposeOpenOptions _openOptions = new();
    private bool _isSaving;
    private bool _isInline;
    private bool _locked;
    private bool _loading;
    private bool _closing;
    private bool _closed;

    /// <param name="draft">要開啟的草稿。</param>
    /// <param name="services">服務。</param>
    public ComposeViewModel(DraftId draft, ComposeServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        Draft = draft;
        _services = services;
        _autoSave = new ComposeAutoSave(services.Time, services.Ui, SaveAsync);
        Recipients = new RecipientFieldsViewModel(services.Suggestions, services.ReportFailure) { Groups = services.Groups };
        Recipients.Changed += OnRecipientsChanged;
        Recipients.GroupAdded += OnGroupAdded;
        ShowSubjectCommand = new RelayCommand(ShowSubject);
        Reminder = new ComposeReminderOption(services.Time);
        Assistant = services.Ai is { } ai ? new AiComposeAssistantViewModel(this, ai, services.Time, services.Ui, services.ReportFailure) : null;
    }

    /// <summary>撰寫檢視要求把鍵盤焦點移到某個欄位（初始焦點、<c>compose.focusTo</c>、展開主旨）。</summary>
    public event EventHandler<ComposeFocusTarget>? FocusRequested;

    /// <summary>使用者要求設定連結（<c>format.link</c>）：承載檢視取得網址後呼叫 <see cref="SetLinkAsync"/>。</summary>
    public event EventHandler? LinkRequested;

    /// <summary>
    /// 要求顯示範本的選單（<c>compose.insertTemplate</c>）：承載檢視以 <see cref="TemplateChoicesAsync"/> 列出範本，
    /// 使用者選擇後呼叫 <see cref="InsertTemplateAsync"/>。
    /// </summary>
    public event EventHandler? TemplateMenuRequested;

    /// <summary>檢視已經結束（關閉、捨棄，或草稿在別處被捨棄、寄出或刪除）；承載者移除檢視。只引發一次。</summary>
    public event EventHandler? Closed;

    public DraftId Draft { get; }

    public DraftKind Kind
    {
        get => _kind;
        private set => SetProperty(ref _kind, value);
    }

    /// <summary>草稿目前所屬的帳號（新信改用其他帳號的身分並保存後隨之改變）。</summary>
    public AccountId Account
    {
        get => _account;
        private set => SetProperty(ref _account, value);
    }

    /// <summary>本機草稿郵件所屬的討論串；內嵌的撰寫檢視只在閱讀區顯示這個討論串時存在。</summary>
    public ThreadId? Thread
    {
        get => _thread;
        private set => SetProperty(ref _thread, value);
    }

    /// <summary>已載入並開啟草稿。</summary>
    public bool IsLoaded { get; private set; }

    /// <summary>
    /// 初始焦點在「傳送」按鈕（開啟時的 <see cref="ComposeOpenOptions.FocusSend"/>）：承載檢視把焦點放在傳送，
    /// 編輯器載入文件之後也不把焦點移到內文。
    /// </summary>
    public bool StartsAtSend => _openOptions.FocusSend;

    /// <summary>已經結束，不能再使用。</summary>
    public bool IsClosed => _closed;

    /// <summary>目前接上的編輯器；沒有時為 <see langword="null"/>。</summary>
    public IComposeEditor? Editor => _editor;

    public RecipientFieldsViewModel Recipients { get; }

    public ComposeToolbarViewModel Toolbar { get; } = new();

    /// <summary>寄送選項中的「若沒有回覆就提醒我」；寄送時隨凍結記錄。</summary>
    public ComposeReminderOption Reminder { get; }

    /// <summary>AI 撰寫助手（AI 選單與面板）；服務中沒有 AI 時為 <see langword="null"/>。</summary>
    public AiComposeAssistantViewModel? Assistant { get; }

    /// <summary>編輯器已就緒而且載入了文件：撰寫助手可以讀出選取與內容。</summary>
    internal bool HasEditorDocument => _editor is { IsReady: true } && _editorHasDocument;

    /// <summary>編輯器唯讀（寄送等待附件時）：撰寫助手不採用也不插入。</summary>
    internal bool IsEditorLocked => _locked;

    /// <summary>寄件者選擇器的項目：新信列出所有帳號的身分，回覆、轉寄與再次寄送只列出草稿帳號的身分。</summary>
    public IReadOnlyList<ComposeIdentityOption> IdentityOptions
    {
        get => _identityOptions;
        private set => SetProperty(ref _identityOptions, value);
    }

    /// <summary>
    /// 選擇的寄件身分；空的時寄送前必須選擇。使用者選擇其他身分時立即保存，並依舊身分的預設簽名替換草稿中的簽名；
    /// 設為 <see langword="null"/> 不清除已選擇的身分（選擇器的項目改變時會這樣設定）。
    /// </summary>
    public ComposeIdentityOption? SelectedIdentity
    {
        get => _selectedIdentity;
        set
        {
            if (value is null || Equals(value, _selectedIdentity) || _closed)
            {
                return;
            }

            ComposeIdentityOption? previous = _selectedIdentity;
            _selectedIdentity = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsIdentityRequired));
            Recipients.SuggestionAccounts = SuggestionAccountsFor(value);
            if (!_loading)
            {
                Observe(OnIdentityChangedAsync(previous, value));
            }
        }
    }

    /// <summary>還沒有寄件身分：選擇器顯示「選擇寄件者」並標示必填。</summary>
    public bool IsIdentityRequired => _selectedIdentity is null;

    /// <summary>只有一個可選的身分：選擇器顯示為文字。</summary>
    public bool HasSingleIdentity => _identityOptions.Count == 1;

    public string IdentityLabel => _text["Identity.Label"];

    public string IdentityPlaceholder => _text["Identity.Placeholder"];

    public string IdentityRequiredText => _text["Identity.Required"];

    public string Subject
    {
        get => _subject;
        set
        {
            value ??= string.Empty;
            if (value == _subject)
            {
                return;
            }

            _subject = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(WindowTitle));
            if (!_loading)
            {
                MarkUserModified();
            }
        }
    }

    /// <summary>主旨欄顯示中：新信、轉寄與再次寄送預設顯示；回覆與全部回覆預設收起，以「主旨」連結展開。</summary>
    public bool IsSubjectVisible => _showSubjectByDefault || _subjectExpanded || InitialFocus == ComposeFocus.Subject;

    /// <summary>展開主旨欄並把焦點移到它。</summary>
    public IRelayCommand ShowSubjectCommand { get; }

    public string SubjectLabel => _text["Subject.Label"];

    public string ShowSubjectText => _text["Subject.Show"];

    public string ShowSubjectHelp => _text["Subject.Show.Help"];

    /// <summary>獨立視窗的標題：主旨，空白時為「新郵件」。</summary>
    public string WindowTitle => string.IsNullOrWhiteSpace(_subject) ? _text["Title.NewMessage"] : _subject.Trim();

    /// <summary>開啟時的焦點：收件者是空的時在收件者，否則主旨是空的時在主旨，否則在內文的開頭。</summary>
    public ComposeFocus InitialFocus { get; private set; }

    /// <summary>內文是純文字格式：不顯示格式工具列。</summary>
    public bool IsPlainText => _format == DraftFormat.Plain;

    /// <summary>附件（不含內嵌圖片），依加入的順序。</summary>
    public ObservableCollection<ComposeAttachmentItem> Attachments { get; } = [];

    public bool HasAttachments => Attachments.Count > 0;

    public string AttachmentsLabel => _text["Attachments.Label"];

    /// <summary>保存中。</summary>
    public bool IsSaving
    {
        get => _isSaving;
        private set
        {
            if (SetProperty(ref _isSaving, value))
            {
                OnPropertyChanged(nameof(LocalStatusText));
            }
        }
    }

    /// <summary>本機的保存狀態：儲存中，或已儲存與時間。</summary>
    public string LocalStatusText => _isSaving ? _text["Local.Saving"]
        : _savedAt is { } saved ? _text.Format("Local.Saved", TimeZoneInfo.ConvertTime(saved, _services.Time.LocalTimeZone).ToString("t", CultureInfo.CurrentCulture))
        : _text["Local.NotSaved"];

    /// <summary>伺服器的保存狀態：已同步、等待同步、只保存在這台電腦，或無法同步。</summary>
    public string ServerStatusText => _text["Server." + _server.State];

    /// <summary>伺服器的保存狀態是無法同步（以警示樣式顯示）。</summary>
    public bool IsServerFailed => _server.State == DraftServerState.Failed;

    /// <summary>行內訊息：衝突、草稿已不能編輯、保存失敗；沒有時為 <see langword="null"/>。</summary>
    public string? Notice
    {
        get => _notice;
        private set
        {
            if (SetProperty(ref _notice, value))
            {
                OnPropertyChanged(nameof(HasNotice));
            }
        }
    }

    public bool HasNotice => _notice is not null;

    /// <summary>
    /// 回覆與全部回覆的來源郵件的回覆地址，可註冊網域與寄件者不同時是「回覆地址與寄件者不同」（顯示在收件者旁）；
    /// 其他種類、相同、或讀不到來源郵件時為 <see langword="null"/>。開啟之後在背景判斷，結果出來時才改變；
    /// 之後隨收件者改變：那些位址都已不在收件者（含副本與密件副本）中時消失，再加回時再出現。
    /// </summary>
    public string? ReplyAddressWarning
    {
        get => _replyAddressWarning;
        private set
        {
            if (SetProperty(ref _replyAddressWarning, value))
            {
                OnPropertyChanged(nameof(HasReplyAddressWarning));
            }
        }
    }

    /// <summary>警示的說明：回覆會寄到哪些位址、原始郵件的寄件者是誰；沒有警示時為 <see langword="null"/>。</summary>
    public string? ReplyAddressDetail
    {
        get => _replyAddressDetail;
        private set => SetProperty(ref _replyAddressDetail, value);
    }

    public bool HasReplyAddressWarning => _replyAddressWarning is not null;

    /// <summary>自動儲存已停止（另一個視窗修改了草稿，或草稿已不是編輯中）。</summary>
    public bool IsAutoSaveStopped => _autoSave.IsStopped;

    /// <summary>內嵌在閱讀區（由承載者設定）；只有內嵌時可以彈出為獨立視窗。</summary>
    public bool IsInline
    {
        get => _isInline;
        set => SetProperty(ref _isInline, value);
    }

    /// <summary>寄送選單提供「寄送並封存」：回覆與轉寄類的草稿。</summary>
    public bool CanSendAndArchive => _kind is DraftKind.Reply or DraftKind.ReplyAll or DraftKind.Forward or DraftKind.ForwardAsAttachment;

    /// <summary>確認對話框（改為純文字、把引文改為可編輯）；由承載者設定為顯示在它所在視窗上的服務。沒有時這些動作不執行。</summary>
    public ConfirmationService? Confirmations { get; set; }

    /// <summary>
    /// 讀取草稿、設定開啟中並開始監看它的變動。草稿不存在或不是編輯中時傳回 <see langword="false"/>，這時不需要關閉。
    /// </summary>
    public async Task<bool> LoadAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        DraftEditState? state = await _services.Drafts.GetAsync(Draft, cancellationToken).ConfigureAwait(true);
        if (state is not { State: DraftState.Editing } || !await _services.Drafts.OpenAsync(Draft, cancellationToken).ConfigureAwait(true))
        {
            return false;
        }

        IReadOnlyList<SendingIdentity> identities = await _services.Identities.ListAsync(cancellationToken).ConfigureAwait(true);
        Apply(state, identities);
        _watch = _services.Drafts.Watch(Draft, kinds => _services.Ui.Post(_ => Observe(OnDraftChangedAsync(kinds)), null));
        if (_services.IdentityManager is { } manager)
        {
            manager.Changed += OnIdentitiesChanged;
        }
        IsLoaded = true;
        Observe(RefreshImageSourcesAsync(state.Attachments));
        Observe(CheckReplyAddressAsync(state, cancellationToken));
        return true;
    }

    /// <summary>
    /// 重新讀取草稿的種類、收件者與修訂（回覆與全部回覆互轉寫入了新的修訂之後）。呼叫之前必須先以 <see cref="SaveNowAsync"/>
    /// 保存，否則還沒保存的改變會在下一次保存時因衝突而失敗。
    /// </summary>
    public async Task ReloadAfterConversionAsync(CancellationToken cancellationToken = default)
    {
        if (_closed || await _services.Drafts.GetAsync(Draft, cancellationToken).ConfigureAwait(true) is not { State: DraftState.Editing } state)
        {
            return;
        }

        Kind = state.Kind;
        OnPropertyChanged(nameof(CanSendAndArchive));
        _revision = state.Revision;
        _loading = true;
        try
        {
            Recipients.SetAddresses(state.Addresses);
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>
    /// 接上承載檢視中的編輯器並以草稿的格式開始新的工作階段；編輯器就緒時送出文件（或待轉換的匯入 HTML）、引文的顯示與內嵌圖片。
    /// 已經接上其他編輯器時先卸下它。
    /// </summary>
    public void AttachEditor(IComposeEditor editor)
    {
        ArgumentNullException.ThrowIfNull(editor);
        ObjectDisposedException.ThrowIf(_closed, this);
        DetachEditor();
        _editor = editor;
        _editorHasDocument = false;
        _sessionPrepared = false;
        _focusBodyWhenReady = InitialFocus == ComposeFocus.Body && !StartsAtSend;
        editor.Ready += OnEditorReady;
        editor.PageLost += OnEditorPageLost;
        editor.Changed += OnEditorChanged;
        editor.SelectionChanged += OnEditorSelectionChanged;
        editor.ContentReported += OnEditorContentReported;
        editor.ImagePasted += OnEditorImagePasted;
        editor.FilesDropped += OnEditorFilesDropped;
        editor.ConfirmationRequested += OnEditorConfirmationRequested;
        editor.Start(_format == DraftFormat.Plain ? ComposeEditorFormat.Plain : ComposeEditorFormat.Html);
        OnPropertyChanged(nameof(Editor));
    }

    /// <summary>卸下編輯器並結束它的工作階段（還沒保存的編輯會遺失，所以先以 <see cref="SaveNowAsync"/> 保存）。</summary>
    public void DetachEditor()
    {
        if (_editor is not { } editor)
        {
            return;
        }

        editor.Ready -= OnEditorReady;
        editor.PageLost -= OnEditorPageLost;
        editor.Changed -= OnEditorChanged;
        editor.SelectionChanged -= OnEditorSelectionChanged;
        editor.ContentReported -= OnEditorContentReported;
        editor.ImagePasted -= OnEditorImagePasted;
        editor.FilesDropped -= OnEditorFilesDropped;
        editor.ConfirmationRequested -= OnEditorConfirmationRequested;
        editor.EndDraft();
        _editor = null;
        _editorHasDocument = false;
        OnPropertyChanged(nameof(Editor));
    }

    /// <summary>
    /// 立即保存：輸入中的收件者先轉為標記，等待進行中的保存，有還沒保存的改變時再保存。傳回所有改變都已保存；
    /// 保存失敗、輸入法組字中或自動儲存已停止時為 <see langword="false"/>。
    /// </summary>
    public Task<bool> SaveNowAsync()
    {
        Recipients.CommitInput();
        return _autoSave.FlushAsync();
    }

    /// <summary>
    /// 關閉：先保存（輸入中的收件者轉為標記），再結束編輯器並清除開啟中（未修改的草稿在這時刪除）。
    /// 保存失敗時不關閉並以行內訊息說明，傳回 <see langword="false"/>；自動儲存因衝突停止時照常關閉。
    /// </summary>
    public async Task<bool> CloseAsync()
    {
        if (_closed)
        {
            return true;
        }

        if (!IsLoaded)
        {
            Dispose();
            return true;
        }

        if (_closing)
        {
            return false;
        }

        _closing = true;
        try
        {
            if (!await SaveNowAsync().ConfigureAwait(true) && !_autoSave.IsStopped)
            {
                Notice = _text["Notice.CloseFailed"];
                return false;
            }

            await FinishAsync().ConfigureAwait(true);
            return true;
        }
        finally
        {
            _closing = false;
        }
    }

    /// <summary>
    /// 捨棄草稿並結束檢視。草稿立即從清單消失，10 秒內可以由草稿服務復原。傳回草稿服務是否捨棄了它
    /// （草稿已不是編輯中時為 <see langword="false"/>，檢視仍然結束）。
    /// </summary>
    public async Task<bool> DiscardAsync()
    {
        if (_closed)
        {
            return false;
        }

        _autoSave.Stop();
        _closing = true;
        bool discarded = await _services.Drafts.DiscardAsync(Draft).ConfigureAwait(true);
        await FinishAsync().ConfigureAwait(true);
        return discarded;
    }

    /// <summary>設定編輯器唯讀（寄送等待附件時）；保留焦點與選取。</summary>
    public void SetLocked(bool locked)
    {
        _editor?.SetLocked(locked);
        if (_locked != locked)
        {
            _locked = locked;
            OnPropertyChanged(nameof(IsEditorLocked));
        }
    }

    /// <summary>撰寫助手作用的草稿：識別碼、最後保存的修訂、帳號、種類、討論串與回覆或轉寄的來源郵件。</summary>
    internal AiComposeDraft AssistantDraft() => new()
    {
        Draft = Draft,
        Revision = _revision,
        Account = _account,
        Kind = _kind,
        Thread = _thread,
        Source = _source,
    };

    /// <summary>撰寫助手的取代與插入：是使用者的修改（草稿不再是未修改並且保存），使用者的編輯還沒回報時以新的修訂重送。</summary>
    internal Task<ComposeEditorStatus> RunAssistantEditAsync(ComposeEditorCommand command) => RunUserCommandAsync(command);

    /// <summary>設定開啟時的選項；由開啟入口在承載者顯示檢視、接上編輯器之前呼叫。</summary>
    internal void SetOpenOptions(ComposeOpenOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _openOptions = options;
    }

    /// <summary>要求把焦點移到收件者欄位。</summary>
    public void FocusTo() => FocusRequested?.Invoke(this, ComposeFocusTarget.To);

    /// <summary>要求把焦點移到一個欄位（寄送的檢查把焦點帶回有問題的欄位）。</summary>
    public void RequestFocus(ComposeFocusTarget target) => FocusRequested?.Invoke(this, target);

    /// <summary>寄送流程的行內訊息（正在加入附件、無法凍結的原因）；傳入 <see langword="null"/> 清除。</summary>
    public void ShowNotice(string? notice) => Notice = notice;

    /// <summary>
    /// 執行一個 <c>format.*</c> 命令：格式命令下發給編輯器（使草稿成為已修改），連結引發 <see cref="LinkRequested"/>。
    /// 純文字格式與不是格式命令時不做任何事。
    /// </summary>
    public Task RunFormatAsync(string commandId)
    {
        ArgumentNullException.ThrowIfNull(commandId);
        if (IsPlainText)
        {
            return Task.CompletedTask;
        }

        if (commandId == CommandIds.FormatLink)
        {
            LinkRequested?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        return ComposeToolbarViewModel.EditorCommandFor(commandId) is { } command ? RunUserCommandAsync(command) : Task.CompletedTask;
    }

    /// <summary>設定或移除文字色彩（<c>c1</c> ～ <c>c10</c>，<see langword="null"/> 為預設色彩）。</summary>
    public Task SetColorAsync(string? color) => RunUserCommandAsync(ComposeEditorCommand.SetColor(color));

    /// <summary>設定字級（<c>small</c>、<c>large</c>、<c>huge</c>，<see langword="null"/> 為標準字級）。</summary>
    public Task SetFontSizeAsync(string? size) => RunUserCommandAsync(ComposeEditorCommand.SetFontSize(size));

    /// <summary>把選取的文字設為連結。網址不是 <c>http:</c>、<c>https:</c> 或 <c>mailto:</c> 時不執行並傳回 <see langword="false"/>。</summary>
    public async Task<bool> SetLinkAsync(string href)
    {
        ComposeEditorCommand command;
        try
        {
            command = ComposeEditorCommand.SetLink(href?.Trim() ?? string.Empty);
        }
        catch (ArgumentException)
        {
            return false;
        }

        await RunUserCommandAsync(command).ConfigureAwait(true);
        return true;
    }

    /// <summary>移除游標所在的連結。</summary>
    public Task RemoveLinkAsync() => RunUserCommandAsync(ComposeEditorCommand.UnsetLink);

    /// <summary>改為純文字格式；先確認（格式與圖片會遺失），取消或沒有確認服務時不改變。</summary>
    public async Task ConvertToPlainAsync()
    {
        if (IsPlainText || !await ConfirmAsync("ConvertToPlain").ConfigureAwait(true))
        {
            return;
        }

        if (await RunUserCommandAsync(ComposeEditorCommand.ConvertToPlain).ConfigureAwait(true) == ComposeEditorStatus.Applied)
        {
            SetFormat(DraftFormat.Plain);
        }
    }

    /// <summary>改為 HTML 格式：每一行成為一個段落。</summary>
    public async Task ConvertToHtmlAsync()
    {
        if (!IsPlainText)
        {
            return;
        }

        if (await RunUserCommandAsync(ComposeEditorCommand.ConvertToHtml).ConfigureAwait(true) == ComposeEditorStatus.Applied)
        {
            SetFormat(DraftFormat.Html);
        }
    }

    /// <summary>
    /// 從檔案加入附件（附加檔案對話框、拖放、貼上檔案、拖入編輯器）。被拒絕的檔案（資料夾、超過大小上限、無法讀取）以短暫通知說明；
    /// 之後立即保存還沒保存的改變。
    /// </summary>
    public async Task AddFilesAsync(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0 || _closed)
        {
            return;
        }

        IReadOnlyList<AttachmentAddResult> results = await _services.Drafts.AddFilesAsync(Draft, paths).ConfigureAwait(true);
        string? rejected = results
            .Where(result => result.Status is AttachmentAddStatus.Folder or AttachmentAddStatus.TooLarge or AttachmentAddStatus.Unreadable)
            .Select(result => _text.Format("Attachment.Rejected." + result.Status, Path.GetFileName(result.Path)))
            .FirstOrDefault();
        if (rejected is not null)
        {
            ShowToast(rejected);
        }

        await AfterAttachmentsChangedAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// 加入貼上或拖入的圖片：HTML 草稿中成為內嵌圖片並在游標處插入，純文字草稿中成為一般附件。超過大小上限時以短暫通知說明。
    /// </summary>
    public async Task AddPastedImageAsync(string fileName, string contentType, ReadOnlyMemory<byte> content)
    {
        if (_closed)
        {
            return;
        }

        string name = string.IsNullOrWhiteSpace(fileName) ? "image" : fileName;
        PastedImageResult result = await _services.Drafts.AddPastedImageAsync(Draft, name, contentType, content).ConfigureAwait(true);
        if (result.Status == AttachmentAddStatus.TooLarge)
        {
            ShowToast(_text.Format("Attachment.Rejected.TooLarge", name));
            return;
        }

        if (result.Status != AttachmentAddStatus.Added)
        {
            return;
        }

        await RefreshAttachmentsAsync().ConfigureAwait(true);
        if (result.ContentId is { } contentId && !IsPlainText)
        {
            await RunUserCommandAsync(ComposeEditorCommand.InsertImage(contentId, Path.GetFileNameWithoutExtension(name), null, null)).ConfigureAwait(true);
        }

        await _autoSave.FlushAsync().ConfigureAwait(true);
    }

    /// <summary>插入檔案中的圖片（工具列的「插入圖片」）。不是 PNG、JPEG、GIF 或 WebP 時以短暫通知說明。</summary>
    public async Task InsertImageFileAsync(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        byte[] content;
        try
        {
            content = await File.ReadAllBytesAsync(path).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ShowToast(_text.Format("Attachment.Rejected.Unreadable", Path.GetFileName(path)));
            return;
        }

        if (ComposeEditorImage.SniffMimeType(content) is not { } contentType)
        {
            ShowToast(_text.Format("Attachment.UnsupportedImage", Path.GetFileName(path)));
            return;
        }

        await AddPastedImageAsync(Path.GetFileName(path), contentType, content).ConfigureAwait(true);
    }

    /// <summary>移除一個附件，之後立即保存還沒保存的改變。</summary>
    public async Task RemoveAttachmentAsync(long attachment)
    {
        if (_closed)
        {
            return;
        }

        await _services.Drafts.RemoveAttachmentAsync(Draft, attachment).ConfigureAwait(true);
        await AfterAttachmentsChangedAsync().ConfigureAwait(true);
    }

    /// <summary>重新嘗試一個失敗的附件。</summary>
    public async Task RetryAttachmentAsync(long attachment)
    {
        if (_closed)
        {
            return;
        }

        await _services.Drafts.RetryAttachmentAsync(Draft, attachment).ConfigureAwait(true);
        await AfterAttachmentsChangedAsync().ConfigureAwait(true);
    }

    /// <summary>可以選擇簽名：HTML 格式而且有簽名的清單（純文字格式的簽名是一般文字，不以選單替換）。</summary>
    public bool CanChooseSignature => !IsPlainText && _services.SignatureLibrary is not null && _services.Signatures is not null;

    /// <summary>可以插入範本：有範本的來源。</summary>
    public bool CanInsertTemplate => _services.Templates is not null;

    /// <summary>
    /// 簽名選單的項目：每個簽名（目前在草稿中的那一個標示為選取）與「不使用簽名」。不能選擇簽名時是空的清單。
    /// 目前的簽名依最後保存的文件判斷。
    /// </summary>
    public async Task<IReadOnlyList<ComposeSignatureChoice>> SignatureChoicesAsync()
    {
        if (!CanChooseSignature || _services.SignatureLibrary is not { } library)
        {
            return [];
        }

        string? current = ComposeDocument.SignatureId(_document);
        IReadOnlyList<SignatureSummary> signatures = await library.ListAsync().ConfigureAwait(true);
        List<ComposeSignatureChoice> choices =
        [
            .. signatures.Select(signature => new ComposeSignatureChoice(
                signature.Id,
                signature.Name,
                current == signature.Id.Value.ToString(CultureInfo.InvariantCulture))),
        ];
        choices.Add(new ComposeSignatureChoice(null, ComposeManagementStrings.Get("Signature.None"), current is null));
        return choices;
    }

    /// <summary>
    /// 使用者在簽名選單選擇了一個簽名（<see langword="null"/> 是不使用簽名）：取代或移除草稿中的簽名，簽名的圖片複製成草稿的內嵌附件。
    /// 這是使用者的修改，草稿因此不再是未修改。簽名已不存在時以短暫通知說明。
    /// </summary>
    public async Task SelectSignatureAsync(SignatureId? signature)
    {
        if (!CanChooseSignature || _closed)
        {
            return;
        }

        if (signature is not { } chosen)
        {
            await RunUserCommandAsync(ComposeEditorCommand.RemoveSignature).ConfigureAwait(true);
            await _autoSave.FlushAsync().ConfigureAwait(true);
            return;
        }

        if (await _services.Signatures!.GetAsync(chosen).ConfigureAwait(true) is not { } content)
        {
            ShowToast(ComposeManagementStrings.Get("Signature.Missing"));
            return;
        }

        ComposeEditorCommand command = ComposeEditorCommand.SetSignature(chosen.Value.ToString(CultureInfo.InvariantCulture), content.Html, content.Text);
        if (await RunUserCommandAsync(command).ConfigureAwait(true) == ComposeEditorStatus.Applied)
        {
            await CopySignatureImagesAsync(chosen).ConfigureAwait(true);
        }

        await _autoSave.FlushAsync().ConfigureAwait(true);
    }

    /// <summary>範本選單的項目，依名稱；沒有範本的來源時是空的清單。</summary>
    public async Task<IReadOnlyList<TemplateSummary>> TemplateChoicesAsync() =>
        _services.Templates is { } templates ? await templates.ListAsync().ConfigureAwait(true) : [];

    /// <summary>要求承載檢視顯示範本的選單（<c>compose.insertTemplate</c>）。</summary>
    public void RequestTemplateMenu()
    {
        if (CanInsertTemplate && !_closed)
        {
            TemplateMenuRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// 插入範本：範本的內容取代簽名、轉寄標頭與引文以外的所有內容；收件者、身分與附件不變。草稿不是未修改而且有內容將被取代時先確認；
    /// 主旨只在新信而且主旨是空白時取代，不是空白時詢問。內建變數（收件者名稱、我的名稱、今天）在插入時填值，沒有值時保留為空白變數；
    /// 範本的圖片複製成草稿的內嵌附件。傳回範本是否已插入（取消確認、範本已不存在或編輯器沒有接受時為 <see langword="false"/>）。
    /// </summary>
    public async Task<bool> InsertTemplateAsync(TemplateId template)
    {
        if (_services.Templates is not { } templates || _closed || _editor is null || !_editorHasDocument)
        {
            return false;
        }

        if (await templates.GetAsync(template).ConfigureAwait(true) is not { } details)
        {
            ShowToast(ComposeManagementStrings.Get("Template.Missing"));
            return false;
        }

        string? current = await CurrentDocumentAsync().ConfigureAwait(true);
        if (TemplateRules.NeedsConfirmation(_pristineAtLoad && !_userModified, current)
            && !await ConfirmManagementAsync("Template.Replace", isDestructive: true).ConfigureAwait(true))
        {
            return false;
        }

        bool replaceSubject = TemplateRules.Subject(_kind, _subject, details.Subject) switch
        {
            TemplateSubjectAction.Replace => true,
            TemplateSubjectAction.Ask => await ConfirmManagementAsync("Template.Subject", isDestructive: false).ConfigureAwait(true),
            _ => false,
        };

        IReadOnlyDictionary<string, string?> values = TemplateRules.BuiltInValues(
            ComposeManagementStrings.BuiltInVariableNames,
            Recipients.Addresses,
            _selectedIdentity?.Identity,
            DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(_services.Time.GetUtcNow(), _services.Time.LocalTimeZone).DateTime),
            CultureInfo.CurrentCulture);
        string content = IsPlainText ? TemplateDocument.PlainContent(details.Document, values) : TemplateDocument.HtmlContent(details.Document, values);
        if (await RunUserCommandAsync(ComposeEditorCommand.ApplyTemplate(content)).ConfigureAwait(true) != ComposeEditorStatus.Applied)
        {
            return false;
        }

        if (replaceSubject)
        {
            Subject = details.Subject;
        }

        if (!IsPlainText && details.Images.Count > 0)
        {
            ComposeImageCopyResult copied = await templates.CopyImagesToDraftAsync(template, Draft).ConfigureAwait(true);
            if (copied.TooLarge > 0)
            {
                ShowToast(ComposeManagementStrings.Get("Images.TooLarge"));
            }
        }

        await _autoSave.FlushAsync().ConfigureAwait(true);
        return true;
    }

    /// <summary>
    /// 從目前的草稿建立範本的內容：簽名、引文與轉寄標頭去掉；回覆與轉寄類的主旨不保存；文件參照的內嵌圖片一併帶出（內容已讀出）。
    /// 編輯器還沒有文件（或組字中）時以最後保存的文件為準。
    /// </summary>
    public async Task<ComposeTemplateCapture> CaptureTemplateAsync()
    {
        string document = TemplateDocument.FromDraft((await CurrentDocumentAsync().ConfigureAwait(true)) ?? EmptyDocument());
        HashSet<string> referenced = new(TemplateDocument.ImageContentIds(document), StringComparer.OrdinalIgnoreCase);
        var images = new List<ComposeImageInput>();
        if (referenced.Count > 0 && await _services.Drafts.GetAsync(Draft).ConfigureAwait(true) is { } state)
        {
            foreach (DraftAttachment attachment in state.Attachments.Where(a => a is { IsInline: true, State: DraftAttachmentState.Ready } && referenced.Contains(a.ContentId!)))
            {
                if (await _services.Drafts.OpenAttachmentAsync(Draft, attachment.Id).ConfigureAwait(true) is not { } opened)
                {
                    continue;
                }

                await using (opened.Content.ConfigureAwait(true))
                {
                    using var buffer = new MemoryStream();
                    await opened.Content.CopyToAsync(buffer).ConfigureAwait(true);
                    images.Add(new ComposeImageInput(attachment.ContentId!, attachment.FileName, attachment.ContentType, buffer.ToArray()));
                }
            }
        }

        return new ComposeTemplateCapture(TemplateRules.SubjectFromDraft(_kind, _subject), document, images);
    }

    public void Dispose()
    {
        _closed = true;
        Assistant?.Dispose();
        _autoSave.Dispose();
        _watch?.Dispose();
        _watch = null;
        UnsubscribeIdentities();
        DetachEditor();
    }

    /// <summary>編輯器目前的文件；編輯器不在、還沒有文件或組字中時是最後保存的文件。</summary>
    private async Task<string?> CurrentDocumentAsync()
    {
        if (_editor is { IsReady: true } editor && _editorHasDocument)
        {
            ComposeEditorContentResult result = await editor.RequestContentAsync().ConfigureAwait(true);
            if (result is { Status: ComposeEditorStatus.Applied, Content: { } content })
            {
                return content.DocumentJson;
            }
        }

        return _document;
    }

    private async Task CopySignatureImagesAsync(SignatureId signature)
    {
        if (_services.SignatureLibrary is { } library
            && (await library.CopyImagesToDraftAsync(signature, Draft).ConfigureAwait(true)).TooLarge > 0)
        {
            ShowToast(ComposeManagementStrings.Get("Images.TooLarge"));
        }
    }

    private async Task<bool> ConfirmManagementAsync(string key, bool isDestructive)
    {
        if (Confirmations is not { } confirmations)
        {
            return false;
        }

        ConfirmationResult result = await confirmations.ConfirmAsync(new ConfirmationRequest(
            ComposeManagementStrings.Get(key + ".Title"),
            ComposeManagementStrings.Get(key + ".Message"),
            ComposeManagementStrings.Get(key + ".Primary"))
        {
            IsDestructive = isDestructive,
        }).ConfigureAwait(true);
        return result.Choice == ConfirmationChoice.Primary;
    }

    private void OnIdentitiesChanged(object? sender, EventArgs e) => _services.Ui.Post(_ => Observe(ReloadIdentitiesAsync()), null);

    /// <summary>
    /// 身分改變之後重新讀取寄件者選擇器的項目。選擇的身分被刪除時改為草稿帳號的帳號身分（儲存已把草稿改用它），
    /// 這是程式的改變，不使草稿成為已修改。
    /// </summary>
    private async Task ReloadIdentitiesAsync()
    {
        if (_closed)
        {
            return;
        }

        IReadOnlyList<SendingIdentity> identities = await _services.Identities.ListAsync().ConfigureAwait(true);
        if (_closed)
        {
            return;
        }

        _identities = identities;
        IdentityOptions = ComposeIdentityOption.From(_kind == DraftKind.New ? identities : identities.Where(identity => identity.Account == _account));
        ComposeIdentityOption? selected = _selectedIdentity is { } previous
            ? _identityOptions.FirstOrDefault(option => option.Identity.Id == previous.Identity.Id)
                ?? _identityOptions.FirstOrDefault(option => option.Identity.Account == previous.Identity.Account && option.Identity.IsAccountIdentity)
            : null;
        _selectedIdentity = selected;
        OnPropertyChanged(nameof(SelectedIdentity));
        OnPropertyChanged(nameof(IsIdentityRequired));
        OnPropertyChanged(nameof(HasSingleIdentity));
    }

    private void UnsubscribeIdentities()
    {
        if (_services.IdentityManager is { } manager)
        {
            manager.Changed -= OnIdentitiesChanged;
        }
    }

    private static IReadOnlyList<AccountId> AccountsOf(IEnumerable<SendingIdentity> identities) =>
        [.. identities.Select(identity => identity.Account).Distinct()];

    private IReadOnlyList<AccountId> SuggestionAccountsFor(ComposeIdentityOption? identity) =>
        identity is not null ? [identity.Identity.Account]
        : AccountsOf(_identities) is { Count: > 0 } all ? all
        : [_account];

    private void Apply(DraftEditState state, IReadOnlyList<SendingIdentity> identities)
    {
        _loading = true;
        try
        {
            _revision = state.Revision;
            _pristineAtLoad = state.IsPristine;
            _format = state.Format;
            _kind = state.Kind;
            _account = state.Account;
            _thread = state.Thread;
            _source = state.Source;
            _identities = identities;
            _identityOptions = ComposeIdentityOption.From(state.Kind == DraftKind.New ? identities : identities.Where(identity => identity.Account == state.Account));
            _selectedIdentity = _identityOptions.FirstOrDefault(option => option.Identity.Id == state.Identity);
            Recipients.SuggestionAccounts = SuggestionAccountsFor(_selectedIdentity);
            Recipients.SetAddresses(state.Addresses);
            _subject = state.Subject;
            _showSubjectByDefault = state.ShowSubject;
            _document = state.Document;
            _bodyHtml = state.BodyHtml;
            _bodyText = state.BodyText;
            _pendingImport = state.ImportHtml;
            _savedAt = state.SavedAt;
            _server = state.Server;
            InitialFocus = state.InitialFocus;
            Toolbar.IsVisible = _format == DraftFormat.Html;
            ReplaceAttachments(state.Attachments);
        }
        finally
        {
            _loading = false;
        }

        OnPropertyChanged(string.Empty);
    }

    /// <summary>
    /// 回覆與全部回覆：讀取來源郵件所在的討論串，記下回覆地址中可註冊網域與寄件者不同的位址，依目前的收件者顯示警示。
    /// 讀不到來源郵件（已被刪除、不在同一個討論串）時不顯示。
    /// </summary>
    private async Task CheckReplyAddressAsync(DraftEditState state, CancellationToken cancellationToken)
    {
        if (state.Kind is not (DraftKind.Reply or DraftKind.ReplyAll)
            || state.Source is not { } source
            || state.Thread is not { } thread
            || _services.Threads is not { } threads)
        {
            return;
        }

        ThreadContent? content = await threads.GetThreadAsync(thread, cancellationToken).ConfigureAwait(true);
        if (_closed || content?.Messages.FirstOrDefault(message => message.Id == source) is not { } original)
        {
            return;
        }

        _replyOutside = RegistrableDomains.ReplyToOutsideSender(original.From, original.ReplyTo);
        _replySender = original.From;
        UpdateReplyAddressWarning();
    }

    /// <summary>
    /// 回覆地址的警示只針對還在收件者（收件者、副本、密件副本）中的那些位址：都已移除時消失，說明只列出還在的位址。
    /// 位址的比較不分大小寫。
    /// </summary>
    private void UpdateReplyAddressWarning()
    {
        if (_replySender is not { } sender)
        {
            return;
        }

        DraftAddresses addresses = Recipients.Addresses;
        HashSet<string> recipients = new(
            addresses.To.Concat(addresses.Cc).Concat(addresses.Bcc).Select(address => address.Address.Trim()),
            StringComparer.OrdinalIgnoreCase);
        string[] remaining = [.. _replyOutside.Select(address => address.Address).Where(address => recipients.Contains(address.Trim()))];
        ReplyAddressDetail = remaining.Length == 0 ? null : _safetyText.Format("ReplyToDiffersDetail", string.Join(", ", remaining), sender.Address);
        ReplyAddressWarning = remaining.Length == 0 ? null : _safetyText["ReplyToDiffers"];
    }

    private void SetFormat(DraftFormat format)
    {
        _format = format;
        Toolbar.IsVisible = format == DraftFormat.Html;
        OnPropertyChanged(nameof(IsPlainText));
        OnPropertyChanged(nameof(CanChooseSignature));
    }

    private void ShowSubject()
    {
        _subjectExpanded = true;
        OnPropertyChanged(nameof(IsSubjectVisible));
        FocusRequested?.Invoke(this, ComposeFocusTarget.Subject);
    }

    private void MarkUserModified()
    {
        _userModified = true;
        _autoSave.Changed();
    }

    /// <summary>群組整組加入之後以短暫通知說明，並提供一次復原整組。</summary>
    private void OnGroupAdded(object? sender, RecipientGroupAddedEventArgs e)
    {
        StringTable text = RecipientStrings.Table;
        _services.Toasts?.Show(e.Count == 0
            ? new Toast(text.Format("Group.Empty", e.GroupName))
            : new Toast(
                text.Format("Group.Added", e.GroupName, e.Count),
                new FeedbackAction(text["Group.Undo"], () =>
                {
                    e.Undo();
                    return Task.CompletedTask;
                }, exception => _services.ReportFailure?.Invoke(exception))));
    }

    private void OnRecipientsChanged(object? sender, RecipientsChangedEventArgs e)
    {
        if (e.Source == RecipientChangeSource.User && !_loading)
        {
            MarkUserModified();
        }

        // 不論來源（使用者編輯、回覆與全部回覆互轉之後重新讀取）都重算
        UpdateReplyAddressWarning();
    }

    private async Task OnIdentityChangedAsync(ComposeIdentityOption? previous, ComposeIdentityOption current)
    {
        _userModified = true;
        await ReplaceSignatureAsync(previous?.Identity, current.Identity).ConfigureAwait(true);
        _autoSave.Changed();
        bool saved = await _autoSave.FlushAsync().ConfigureAwait(true);
        if (saved && current.Identity.Account != _account
            && await _services.Drafts.GetAsync(Draft).ConfigureAwait(true) is { } state)
        {
            // 新信改用其他帳號的身分：草稿已改屬於那個帳號，本機草稿郵件也移到那個帳號的新討論串
            Account = state.Account;
            Thread = state.Thread;
            _server = state.Server;
            OnPropertyChanged(nameof(ServerStatusText));
            OnPropertyChanged(nameof(IsServerFailed));
        }
    }

    /// <summary>
    /// 草稿中的簽名是舊身分的預設簽名時，換成新身分的預設簽名，新身分沒有預設簽名時移除；
    /// 簽名是使用者另外選擇的或沒有簽名時不變。純文字格式的簽名是一般文字，不替換。
    /// </summary>
    private async Task ReplaceSignatureAsync(SendingIdentity? previous, SendingIdentity current)
    {
        if (previous?.DefaultSignature is not { } oldSignature
            || _editor is not { IsReady: true } editor
            || !_editorHasDocument
            || editor.Format != ComposeEditorFormat.Html)
        {
            return;
        }

        ComposeEditorContentResult content = await editor.RequestContentAsync().ConfigureAwait(true);
        if (content.Content is null
            || ComposeDocument.SignatureId(content.Content.DocumentJson) != oldSignature.Value.ToString(CultureInfo.InvariantCulture))
        {
            return;
        }

        if (current.DefaultSignature is not { } newSignature)
        {
            await RunHostCommandAsync(ComposeEditorCommand.RemoveSignature).ConfigureAwait(true);
            return;
        }

        if (_services.Signatures is { } signatures && await signatures.GetAsync(newSignature).ConfigureAwait(true) is { } signature
            && await RunHostCommandAsync(ComposeEditorCommand.SetSignature(newSignature.Value.ToString(CultureInfo.InvariantCulture), signature.Html, signature.Text)).ConfigureAwait(true) == ComposeEditorStatus.Applied)
        {
            await CopySignatureImagesAsync(newSignature).ConfigureAwait(true);
        }
    }

    private async Task<ComposeSaveOutcome> SaveAsync()
    {
        if (_closed)
        {
            return ComposeSaveOutcome.Stopped;
        }

        (DraftFormat Format, string Document, string Html, string Text)? body = await ReadBodyAsync().ConfigureAwait(true);
        if (body is not { } content)
        {
            return ComposeSaveOutcome.Retry;
        }

        IsSaving = true;
        DraftSaveResult result;
        try
        {
            result = await _services.Drafts.SaveAsync(new DraftSaveRequest(
                Draft,
                _revision,
                _selectedIdentity?.Identity.Id,
                Recipients.Addresses,
                _subject,
                content.Format,
                content.Document,
                content.Html,
                content.Text,
                _userModified)).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _services.ReportFailure?.Invoke(exception);
            Notice = _text["Notice.SaveFailed"];
            return ComposeSaveOutcome.Failed;
        }
        finally
        {
            IsSaving = false;
        }

        switch (result.Status)
        {
            case DraftSaveStatus.Saved:
                _revision = result.Revision;
                _savedAt = result.SavedAt ?? _savedAt;
                _document = content.Document;
                _bodyHtml = content.Html;
                _bodyText = content.Text;
                if (Notice == _text["Notice.SaveFailed"] || Notice == _text["Notice.InvalidIdentity"] || Notice == _text["Notice.CloseFailed"])
                {
                    Notice = null;
                }

                OnPropertyChanged(nameof(LocalStatusText));
                return ComposeSaveOutcome.Saved;
            case DraftSaveStatus.Conflict:
                Notice = _text["Notice.Conflict"];
                OnPropertyChanged(nameof(IsAutoSaveStopped));
                return ComposeSaveOutcome.Stopped;
            case DraftSaveStatus.NotEditable:
                Notice = _text["Notice.NotEditable"];
                OnPropertyChanged(nameof(IsAutoSaveStopped));
                return ComposeSaveOutcome.Stopped;
            default:
                Notice = _text["Notice.InvalidIdentity"];
                return ComposeSaveOutcome.Failed;
        }
    }

    /// <summary>
    /// 要保存的內文：編輯器已載入文件時向它讀取（組字中為 <see langword="null"/>，稍後再試）；編輯器不在或還沒載入文件時用最後已知的內容。
    /// 待轉換的匯入 HTML 還沒交給編輯器時不保存（保存會清除它）。
    /// </summary>
    private async Task<(DraftFormat Format, string Document, string Html, string Text)?> ReadBodyAsync()
    {
        if (_pendingImport is not null)
        {
            return null;
        }

        if (_editor is { IsReady: true } editor && _editorHasDocument)
        {
            ComposeEditorContentResult result = await editor.RequestContentAsync().ConfigureAwait(true);
            if (result is { Status: ComposeEditorStatus.Applied, Content: { } content })
            {
                DraftFormat format = editor.Format == ComposeEditorFormat.Plain ? DraftFormat.Plain : DraftFormat.Html;
                return (format, content.DocumentJson, content.Html, content.Text);
            }

            if (result.Status == ComposeEditorStatus.Composing)
            {
                return null;
            }
        }

        return (_format, _document ?? EmptyDocument(), _bodyHtml ?? string.Empty, _bodyText ?? string.Empty);
    }

    private string EmptyDocument() => _format == DraftFormat.Plain ? """{"type":"doc","content":[{"type":"paragraph"}]}""" : EmptyHtmlDocument;

    private async Task FinishAsync()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        Assistant?.Dispose();
        _autoSave.Dispose();
        _watch?.Dispose();
        _watch = null;
        UnsubscribeIdentities();
        DetachEditor();
        try
        {
            await _services.Drafts.CloseAsync(Draft).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _services.ReportFailure?.Invoke(exception);
        }

        Closed?.Invoke(this, EventArgs.Empty);
    }

    private async Task OnDraftChangedAsync(DraftChangeKinds kinds)
    {
        if (_closed || _closing)
        {
            return;
        }

        DraftEditState? state = await _services.Drafts.GetAsync(Draft).ConfigureAwait(true);
        if (_closed || _closing)
        {
            return;
        }

        if (state is not { State: DraftState.Editing })
        {
            // 草稿在別處被捨棄、寄出或刪除：這個檢視的內容已經沒有意義
            await FinishAsync().ConfigureAwait(true);
            return;
        }

        if (kinds.HasFlag(DraftChangeKinds.Attachments))
        {
            ReplaceAttachments(state.Attachments);
            await RefreshImageSourcesAsync(state.Attachments).ConfigureAwait(true);
        }

        if (kinds.HasFlag(DraftChangeKinds.Server))
        {
            _server = state.Server;
            OnPropertyChanged(nameof(ServerStatusText));
            OnPropertyChanged(nameof(IsServerFailed));
        }
    }

    private async Task AfterAttachmentsChangedAsync()
    {
        await RefreshAttachmentsAsync().ConfigureAwait(true);
        await _autoSave.FlushAsync().ConfigureAwait(true);
    }

    private async Task RefreshAttachmentsAsync()
    {
        if (await _services.Drafts.GetAsync(Draft).ConfigureAwait(true) is { } state && !_closed)
        {
            ReplaceAttachments(state.Attachments);
            await RefreshImageSourcesAsync(state.Attachments).ConfigureAwait(true);
        }
    }

    private void ReplaceAttachments(IReadOnlyList<DraftAttachment> attachments)
    {
        Attachments.Clear();
        foreach (DraftAttachment attachment in attachments.Where(candidate => !candidate.IsInline))
        {
            Attachments.Add(new ComposeAttachmentItem(attachment, RemoveAttachmentAsync, RetryAttachmentAsync));
        }

        OnPropertyChanged(nameof(HasAttachments));
    }

    /// <summary>就緒的內嵌圖片交給編輯器顯示；已讀過的不重複讀取，移除的不再提供。</summary>
    private async Task RefreshImageSourcesAsync(IReadOnlyList<DraftAttachment> attachments)
    {
        List<DraftAttachment> inline = [.. attachments.Where(attachment => attachment is { IsInline: true, State: DraftAttachmentState.Ready })];
        List<long> removed = [.. _images.Keys.Except(inline.Select(attachment => attachment.Id))];
        foreach (long id in removed)
        {
            _images.Remove(id);
        }

        bool changed = removed.Count > 0;
        foreach (DraftAttachment attachment in inline.Where(candidate => !_images.ContainsKey(candidate.Id)))
        {
            if (!ComposeEditorImage.IsValidContentId(attachment.ContentId)
                || await _services.Drafts.OpenAttachmentAsync(Draft, attachment.Id).ConfigureAwait(true) is not { } content)
            {
                continue;
            }

            await using (content.Content.ConfigureAwait(true))
            {
                using var buffer = new MemoryStream();
                await content.Content.CopyToAsync(buffer).ConfigureAwait(true);
                _images[attachment.Id] = (attachment.ContentId!, ComposeEditorImage.FromBytes(buffer.ToArray()));
                changed = true;
            }
        }

        if (changed && _sessionPrepared)
        {
            PushImageSources();
        }
    }

    private void PushImageSources() =>
        _editor?.SetImageSources(_images.Values
            .GroupBy(image => image.ContentId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Image, StringComparer.Ordinal));

    private void OnEditorReady(object? sender, EventArgs e) => Observe(OnEditorReadyAsync((IComposeEditor)sender!));

    private async Task OnEditorReadyAsync(IComposeEditor editor)
    {
        if (!ReferenceEquals(editor, _editor))
        {
            return;
        }

        _editorHasDocument = false;
        if (_pendingImport is { } import)
        {
            if (await editor.ImportHtmlAsync(import).ConfigureAwait(true) == ComposeEditorStatus.Applied && ReferenceEquals(editor, _editor))
            {
                // 匯入的結果由編輯器產生，要保存一次才會清除待轉換的匯入 HTML；這不是使用者的修改
                _pendingImport = null;
                _editorHasDocument = true;
                _autoSave.Changed();
            }
        }
        else if (await editor.SetDocumentAsync(_document ?? EmptyDocument()).ConfigureAwait(true) == ComposeEditorStatus.Applied && ReferenceEquals(editor, _editor))
        {
            _editorHasDocument = true;
            if (_openOptions.SaveWhenLoaded)
            {
                // 文件由程式寫入、還沒有經過編輯器序列化：保存一次讓 HTML 與純文字跟上文件；這不是使用者的修改
                _openOptions = _openOptions with { SaveWhenLoaded = false };
                _autoSave.Changed();
            }
        }

        if (!ReferenceEquals(editor, _editor))
        {
            return;
        }

        if (!_sessionPrepared)
        {
            // 新的工作階段沒有引文的顯示與圖片來源；頁面之後重新初始化時由編輯器的實作重送
            _sessionPrepared = true;
            PushImageSources();
            await ShowQuoteAsync(editor).ConfigureAwait(true);
        }

        if (_focusBodyWhenReady && ReferenceEquals(editor, _editor))
        {
            _focusBodyWhenReady = false;
            editor.Focus(ComposeEditorFocusPosition.Start);
        }
    }

    private async Task ShowQuoteAsync(IComposeEditor editor)
    {
        if (ComposeDocument.Quote(_document) is not { Html.Length: > 0 } quote)
        {
            return;
        }

        string display = await _services.Drafts.RenderQuoteAsync(Draft, quote.Html).ConfigureAwait(true);
        if (ReferenceEquals(editor, _editor))
        {
            editor.SetQuoteDisplay(quote.SourceMessageId, display);
        }
    }

    private void OnEditorPageLost(object? sender, ComposeEditorPageLost e) => _editorHasDocument = false;

    private void OnEditorChanged(object? sender, ComposeEditorChange e)
    {
        if (e.Origin == ComposeEditorChangeOrigin.User)
        {
            MarkUserModified();
        }
    }

    private void OnEditorSelectionChanged(object? sender, ComposeEditorSelection e) => Toolbar.Update(e);

    private void OnEditorContentReported(object? sender, ComposeEditorReport e)
    {
        if (e.FlattenedTables + e.DroppedImages + e.DroppedElements > 0)
        {
            ShowToast(_text.Format("Paste.Report", e.FlattenedTables, e.DroppedImages, e.DroppedElements));
        }
    }

    private void OnEditorImagePasted(object? sender, ComposePastedImage e) => Observe(AddPastedImageAsync(e.Name, e.MimeType, e.Data));

    private void OnEditorFilesDropped(object? sender, ComposeDroppedFiles e) => Observe(AddFilesAsync(e.Paths));

    private void OnEditorConfirmationRequested(object? sender, ComposeEditorConfirmation e) => Observe(ConfirmMakeQuoteEditableAsync());

    private async Task ConfirmMakeQuoteEditableAsync()
    {
        if (await ConfirmAsync("MakeQuoteEditable").ConfigureAwait(true))
        {
            await RunUserCommandAsync(ComposeEditorCommand.MakeQuoteEditable).ConfigureAwait(true);
        }
    }

    private async Task<bool> ConfirmAsync(string key)
    {
        if (Confirmations is not { } confirmations)
        {
            return false;
        }

        ConfirmationResult result = await confirmations.ConfirmAsync(new ConfirmationRequest(
            _text[key + ".Title"],
            _text[key + ".Message"],
            _text[key + ".Primary"])).ConfigureAwait(true);
        return result.Choice == ConfirmationChoice.Primary;
    }

    /// <summary>使用者下的編輯器命令：編輯器把它回報為主機造成的改變，所以在這裡標記為使用者的修改。</summary>
    private async Task<ComposeEditorStatus> RunUserCommandAsync(ComposeEditorCommand command)
    {
        ComposeEditorStatus status = await RunHostCommandAsync(command).ConfigureAwait(true);
        if (status == ComposeEditorStatus.Applied)
        {
            MarkUserModified();
        }

        return status;
    }

    /// <summary>主機自己的編輯器命令（簽名的自動替換）：要保存，但不是使用者的修改。</summary>
    private async Task<ComposeEditorStatus> RunHostCommandAsync(ComposeEditorCommand command)
    {
        if (_editor is not { } editor || !_editorHasDocument)
        {
            return ComposeEditorStatus.NotStarted;
        }

        ComposeEditorStatus status = ComposeEditorStatus.StaleRevision;
        for (int attempt = 0; attempt < StaleRetries && status == ComposeEditorStatus.StaleRevision; attempt++)
        {
            status = await editor.RunCommandAsync(command).ConfigureAwait(true);
        }

        if (status == ComposeEditorStatus.Applied)
        {
            _autoSave.Changed();
        }

        return status;
    }

    private void ShowToast(string message) => _services.Toasts?.Show(new Toast(message));

    private void Observe(Task work) => _ = ObserveAsync(work);

    private async Task ObserveAsync(Task work)
    {
        try
        {
            await work.ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // 檢視已經結束
        }
#pragma warning disable CA1031 // 背景工作的失敗不得讓應用程式結束；交給記錄後繼續
        catch (Exception exception)
        {
            _services.ReportFailure?.Invoke(exception);
        }
#pragma warning restore CA1031
    }
}
