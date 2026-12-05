using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Compose.Recipients;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Compose.Editor;
using MailDesk.Presentation.Compose.Recipients;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;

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

    /// <summary>短暫通知（附件被拒絕、貼上的內容被移除）；沒有時不顯示。</summary>
    public ToastService? Toasts { get; init; }

    /// <summary>背景工作的非預期失敗（記錄用）；預設忽略。</summary>
    public Action<Exception>? ReportFailure { get; init; }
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
    private DraftFormat _format;
    private string? _document;
    private string? _bodyHtml;
    private string? _bodyText;
    private string? _pendingImport;
    private string _subject = string.Empty;
    private string? _notice;
    private DateTimeOffset? _savedAt;
    private long _revision;
    private bool _showSubjectByDefault = true;
    private bool _subjectExpanded;
    private bool _userModified;
    private bool _editorHasDocument;
    private bool _sessionPrepared;
    private bool _focusBodyWhenReady;
    private bool _isSaving;
    private bool _isInline;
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
        Recipients = new RecipientFieldsViewModel(services.Suggestions, services.ReportFailure);
        Recipients.Changed += OnRecipientsChanged;
        ShowSubjectCommand = new RelayCommand(ShowSubject);
    }

    /// <summary>撰寫檢視要求把鍵盤焦點移到某個欄位（初始焦點、<c>compose.focusTo</c>、展開主旨）。</summary>
    public event EventHandler<ComposeFocusTarget>? FocusRequested;

    /// <summary>使用者要求設定連結（<c>format.link</c>）：承載檢視取得網址後呼叫 <see cref="SetLinkAsync"/>。</summary>
    public event EventHandler? LinkRequested;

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

    /// <summary>已經結束，不能再使用。</summary>
    public bool IsClosed => _closed;

    /// <summary>目前接上的編輯器；沒有時為 <see langword="null"/>。</summary>
    public IComposeEditor? Editor => _editor;

    public RecipientFieldsViewModel Recipients { get; }

    public ComposeToolbarViewModel Toolbar { get; } = new();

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
        IsLoaded = true;
        Observe(RefreshImageSourcesAsync(state.Attachments));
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
        _focusBodyWhenReady = InitialFocus == ComposeFocus.Body;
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
    public void SetLocked(bool locked) => _editor?.SetLocked(locked);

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

    public void Dispose()
    {
        _closed = true;
        _autoSave.Dispose();
        _watch?.Dispose();
        _watch = null;
        DetachEditor();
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
            _format = state.Format;
            _kind = state.Kind;
            _account = state.Account;
            _thread = state.Thread;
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

    private void SetFormat(DraftFormat format)
    {
        _format = format;
        Toolbar.IsVisible = format == DraftFormat.Html;
        OnPropertyChanged(nameof(IsPlainText));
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

    private void OnRecipientsChanged(object? sender, RecipientsChangedEventArgs e)
    {
        if (e.Source == RecipientChangeSource.User && !_loading)
        {
            MarkUserModified();
        }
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

        if (_services.Signatures is { } signatures && await signatures.GetAsync(newSignature).ConfigureAwait(true) is { } signature)
        {
            await RunHostCommandAsync(ComposeEditorCommand.SetSignature(newSignature.Value.ToString(CultureInfo.InvariantCulture), signature.Html, signature.Text)).ConfigureAwait(true);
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
        _autoSave.Dispose();
        _watch?.Dispose();
        _watch = null;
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
