using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Compose;
using MailDesk.Core.Content;
using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Presentation.Drafts;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Reading.Safety;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Reading;

/// <summary>閱讀區要顯示的版面。</summary>
public enum ReadingState
{
    Empty,
    Thread,
    Batch,
}

/// <summary>附件可以執行的動作。</summary>
public enum ReadingAttachmentAction
{
    Open,
    Save,
    Cancel,

    /// <summary>在預覽視窗中預覽（同一封郵件的附件之間可以切換）。</summary>
    Preview,
}

/// <summary>與一張卡片有關的事件。</summary>
public sealed class ReadingCardEventArgs(MessageId message) : EventArgs
{
    public MessageId Message { get; } = message;
}

/// <summary>
/// 閱讀區：內容是工作脈絡中選取的函式。沒有選取時是空狀態；只選取一個時是該討論串；
/// 選取兩個以上時是批次面板；顯示中的討論串被其他來源移出檢視時保留內容並標示。
/// 建立時指定討論串（獨立閱讀視窗）則一直顯示那個討論串，不跟隨選取。
/// </summary>
/// <remarks>
/// <para>
/// 討論串的郵件依 5.3 的規則排列、隱藏與展開；展開的郵件以內容管線產生框架內容。
/// 這一層不寫入任何郵件狀態（開啟討論串不把郵件標為已讀）。
/// </para>
/// <para>
/// 外觀層訂閱 <see cref="ThreadShown"/>、<see cref="CardChanged"/>、<see cref="CardRemoved"/> 與 <see cref="Cleared"/>，
/// 把 <see cref="Items"/> 與 <see cref="HiddenNotice"/> 送給閱讀頁；使用者在頁面上的動作呼叫這裡的方法。
/// </para>
/// <para>所有成員都必須在介面執行緒上呼叫；觀察器的通知會先回到介面執行緒。</para>
/// </remarks>
public sealed partial class ReadingViewModel : ObservableObject, IDisposable
{
    /// <summary>資料變動之後重新讀取的延遲：同一輪同步的多次寫入合併成一次重新讀取。</summary>
    public static readonly TimeSpan RefreshDelay = TimeSpan.FromMilliseconds(400);

    /// <summary>第一封之後連續這麼多封摺疊的郵件合成一個群組。</summary>
    private const int GroupThreshold = 3;

    private readonly WorkspaceContext _workspace;
    private readonly ThreadListViewModel _list;
    private readonly IThreadReader _reader;
    private readonly IMailboxDirectory _directory;
    private readonly IMessageBodySource _bodies;
    private readonly IMessageRenderer _renderer;
    private readonly IThreadContentWatcher _watcher;
    private readonly IRemoteContentAllowList _remoteContent;
    private readonly ConfirmationService _confirmations;
    private readonly IAttachmentFiles _files;
    private readonly IMessageContentService? _content;
    private readonly TimeProvider _timeProvider;
    private readonly SynchronizationContext _ui;
    private readonly StringTable _text = StringTable.For<ReadingStrings>();
    private readonly ReadingCardBuilder _cards;
    private readonly List<ReadingMessageState> _messages = [];
    private readonly Dictionary<string, List<MessageId>> _groups = new(StringComparer.Ordinal);
    private readonly HashSet<MessageId> _fullContent = [];
    private readonly ThreadId? _fixedThread;
    private readonly MailboxView _fixedView;
    private readonly IDisplayConversion? _display;
    private readonly IMessageTextSource? _textSource;
    private readonly ITextClipboard? _clipboard;
    private readonly UnsubscribeActions? _unsubscribe;
    private readonly Status.SyncStatusViewModel? _accountStatus;

    private CancellationTokenSource _loadCancellation = new();
    // 內文因帳號問題無法下載的卡片目前顯示的帳號狀態（說明的資源鍵）；狀態改變而說明不同時才重新產生那些卡片
    private string? _accountNoticeKey;
    private IDisposable? _watch;
    private ITimer? _refresh;
    private ThreadId? _thread;
    private AccountId _account;
    private ReadingState _state;
    private string? _subject;
    private bool _hasSubject;
    private IReadOnlyList<string> _headerLabels = [];
    private bool _isLoading;
    private bool _isRetained;
    private bool _showHidden;
    private bool _viewingDiscarded;
    private bool _showOriginalColors;
    private ReaderColorScheme _colorScheme = ReaderColorScheme.Light;
    private string _rawSubject = string.Empty;
    private int _batchCount;
    private int _batchAccountCount;
    private bool _batchIsSelectAll;
    private bool _isThreadGone;
    private bool _disposed;
    private IReadingMessageCommands? _messageCommands;
    private DraftActions? _draftActions;
    private MessageId? _focusedMessage;

    /// <summary>
    /// 建立閱讀區。<c>thread</c> 指定時一直顯示那個討論串，不跟隨工作脈絡的選取（獨立閱讀視窗），
    /// 垃圾郵件與垃圾桶的隱藏規則以建立當時的檢視為準；<see langword="null"/> 時是閱讀窗格。
    /// </summary>
    /// <remarks>
    /// <c>displayConversion</c> 指定時，主旨（閱讀窗格與獨立閱讀視窗的標題）、卡片的摘要與內文依有效模式轉換為台灣繁體（在背景轉換），
    /// 卡片顯示「已轉換為台灣繁體」的標示與切換，設定改變時重新取得；沒有指定或模式是不轉換時與沒有這項功能時相同。
    /// <c>textSource</c> 與 <c>clipboard</c> 都指定時，標示另外提供複製原文與複製顯示的文字。
    /// <c>unsubscribe</c> 指定時，有退訂方式的郵件卡片提供「退訂」（不需要逐封命令的執行者）；沒有指定時不提供。
    /// <c>invites</c> 指定時，有會議邀請的郵件在卡片中、內文的上方顯示邀請卡片（回覆、匯出、較新版本的提示）；沒有指定時（以範例資料啟動）不顯示。
    /// <c>calendarNavigator</c> 指定時，邀請卡片的「在行事曆中檢視」與衝突的標題以它前往行事曆；沒有指定時不提供「在行事曆中檢視」。
    /// <c>inviteActions</c> 指定時，卡片提供接受與拒絕提議、從行事曆移除；再有 <c>proposalDialog</c> 時另有「提議新時間」。
    /// <c>accountStatus</c> 指定時，內文因帳號問題無法下載的卡片顯示那個帳號目前狀態的說明與動作（與資料夾窗格的帳號節點相同），
    /// 狀態改變時跟著更新；沒有指定時只說明帳號目前無法下載。
    /// </remarks>
    public ReadingViewModel(
        WorkspaceContext workspace,
        ThreadListViewModel list,
        IThreadReader reader,
        IMailboxDirectory directory,
        IMessageBodySource bodies,
        IMessageRenderer renderer,
        IThreadContentWatcher watcher,
        IRemoteContentAllowList remoteContent,
        ConfirmationService confirmations,
        IAttachmentFiles files,
        TimeProvider timeProvider,
        SynchronizationContext synchronizationContext,
        IMessageContentService? content = null,
        ThreadId? thread = null,
        IDisplayConversion? displayConversion = null,
        IMessageTextSource? textSource = null,
        ITextClipboard? clipboard = null,
        UnsubscribeActions? unsubscribe = null,
        Core.Invites.IMessageInvites? invites = null,
        Calendar.ICalendarOccurrenceNavigator? calendarNavigator = null,
        Core.Invites.IInviteCalendarActions? inviteActions = null,
        Calendar.Editing.ICalendarProposalDialog? proposalDialog = null,
        Status.SyncStatusViewModel? accountStatus = null)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(bodies);
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentNullException.ThrowIfNull(watcher);
        ArgumentNullException.ThrowIfNull(remoteContent);
        ArgumentNullException.ThrowIfNull(confirmations);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(synchronizationContext);
        _workspace = workspace;
        _list = list;
        _reader = reader;
        _directory = directory;
        _bodies = bodies;
        _renderer = renderer;
        _watcher = watcher;
        _remoteContent = remoteContent;
        _confirmations = confirmations;
        _files = files;
        _content = content;
        _timeProvider = timeProvider;
        _ui = synchronizationContext;
        _display = displayConversion;
        _textSource = textSource;
        _clipboard = clipboard;
        _unsubscribe = unsubscribe;
        _invites = invites;
        _calendarNavigator = calendarNavigator;
        _inviteActions = inviteActions;
        _proposalDialog = proposalDialog;
        _accountStatus = accountStatus;
        if (_invites is not null)
        {
            _invites.CalendarChanged += OnInviteCalendarChanged;
        }

        if (_accountStatus is not null)
        {
            _accountStatus.StatusChanged += OnAccountStatusChanged;
        }

        _cards = new ReadingCardBuilder(_text, timeProvider) { CanCopyText = textSource is not null && clipboard is not null };
        _fixedThread = thread;
        _fixedView = workspace.CurrentView;
        if (thread is null)
        {
            _workspace.PropertyChanged += OnWorkspacePropertyChanged;
            _workspace.SelectionChanged += OnSelectionChanged;
        }

        _list.PropertyChanged += OnListPropertyChanged;
        if (_display is not null)
        {
            _display.Changed += OnDisplayConversionChanged;
        }

        Refresh();
    }

    /// <summary>討論串的內容整個換掉：呼叫端重送完整的狀態。</summary>
    public event EventHandler? ThreadShown;

    /// <summary>一張卡片的內容改變。</summary>
    public event EventHandler<ReadingCardEventArgs>? CardChanged;

    /// <summary>一封郵件已經不在討論串中，卡片要移除。</summary>
    public event EventHandler<ReadingCardEventArgs>? CardRemoved;

    /// <summary>不再顯示任何討論串。</summary>
    public event EventHandler? Cleared;

    public ReadingState State
    {
        get => _state;
        private set => SetProperty(ref _state, value);
    }

    public string EmptyTitle => _text[HasNoAccounts ? "NoAccountsTitle" : "EmptyTitle"];

    public string EmptyDescription => _text[HasNoAccounts ? "NoAccountsDescription" : "EmptyDescription"];

    /// <summary>目前顯示的討論串；沒有時為 <see langword="null"/>。</summary>
    public ThreadId? Thread => _thread;

    /// <summary>
    /// 目前顯示的討論串中最後一封顯示的郵件；沒有顯示討論串時為 <see langword="null"/>。
    /// 「單一郵件」的命令在沒有任何郵件取得焦點時作用在它身上。
    /// </summary>
    public MessageId? LastMessage => Displayed().LastOrDefault()?.Id;

    /// <summary>目前顯示的討論串中還有未讀的郵件；自動標已讀在時間到時以它再確認一次。</summary>
    public bool HasUnreadMessages => _messages.Exists(state => state.Message.IsUnread);

    /// <summary>
    /// 目前顯示的討論串所屬的帳號；還沒讀到內容或沒有顯示討論串時為 <see langword="null"/>。
    /// 討論串不在清單已載入的範圍時，郵件操作以它判斷作用對象屬於哪個帳號。
    /// </summary>
    public AccountId? Account => _thread is not null && _messages.Count > 0 ? _account : null;

    /// <summary>討論串的主旨；沒有主旨時是「（沒有主旨）」。</summary>
    public string? Subject
    {
        get => _subject;
        private set => SetProperty(ref _subject, value);
    }

    public bool HasSubject
    {
        get => _hasSubject;
        private set => SetProperty(ref _hasSubject, value);
    }

    /// <summary>討論串標頭的標籤名稱（排除規則見 <see cref="ThreadHeaderLabels"/>）；沒有時是空的。</summary>
    public IReadOnlyList<string> HeaderLabels
    {
        get => _headerLabels;
        private set
        {
            if (SetProperty(ref _headerLabels, value))
            {
                OnPropertyChanged(nameof(HasHeaderLabels));
                OnPropertyChanged(nameof(HeaderLabelsName));
            }
        }
    }

    public bool HasHeaderLabels => _headerLabels.Count > 0;

    /// <summary>標頭標籤區的輔助名稱，例如「標籤：工作、旅行」；沒有標籤時為 <see langword="null"/>。</summary>
    public string? HeaderLabelsName => _headerLabels.Count > 0
        ? _text.Format("HeaderLabels", string.Join(_text["LabelSeparator"], _headerLabels))
        : null;

    /// <summary>閱讀頁上的卡片與摺疊群組，依顯示順序。</summary>
    public IReadOnlyList<ReadingItem> Items { get; private set; } = [];

    /// <summary>被隱藏的郵件的提示；沒有隱藏任何郵件時為 <see langword="null"/>。</summary>
    public string? HiddenNotice { get; private set; }

    /// <summary>討論串中有郵件在垃圾郵件中；決定連結確認是否提供「這個網域不再詢問」。</summary>
    public bool ShowsJunkMail { get; private set; }

    /// <summary>這個討論串的郵件一律以原色顯示（這次執行有效）。</summary>
    public bool ShowOriginalColors
    {
        get => _showOriginalColors;
        private set => SetProperty(ref _showOriginalColors, value);
    }

    /// <summary>閱讀區目前的配色；外觀層在主題改變時設定，設定後重新產生所有框架。</summary>
    public ReaderColorScheme ColorScheme
    {
        get => _colorScheme;
        set
        {
            if (_colorScheme != value)
            {
                _colorScheme = value;
                RerenderAll();
            }
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    /// <summary>顯示中的討論串已不在目前的檢視；內容保留到選取再次改變。</summary>
    public bool IsRetained
    {
        get => _isRetained;
        private set
        {
            if (SetProperty(ref _isRetained, value))
            {
                OnPropertyChanged(nameof(RetainedNotice));
            }
        }
    }

    public string? RetainedNotice => IsRetained ? _text["RetainedNotice"] : null;

    /// <summary>顯示中的討論串已經沒有任何郵件（全部被移除，或討論串已不存在）。</summary>
    public bool IsThreadGone
    {
        get => _isThreadGone;
        private set => SetProperty(ref _isThreadGone, value);
    }

    /// <summary>討論串已不存在時的說明文字。</summary>
    public string ThreadGoneTitle => _text["ThreadGoneTitle"];

    /// <summary>
    /// 設定之後，「顯示完整內容」改為呼叫它（參數是討論串與郵件），由獨立閱讀視窗以不截斷的方式顯示；
    /// 沒有設定時（獨立閱讀視窗自己）就地以不截斷的方式重新產生那封郵件。
    /// </summary>
    public Action<ThreadId, MessageId>? OpenFullContent { get; set; }

    /// <summary>
    /// 這個閱讀區的信內尋找；由承載閱讀區的介面（閱讀窗格、獨立閱讀視窗）建立並設定，尋找命令與搜尋結果的標示經由它進行。
    /// 沒有設定時尋找命令不做任何事。
    /// </summary>
    public ReadingFindViewModel? FindInThread { get; set; }

    /// <summary>
    /// 一般郵件卡片上的回覆、全部回覆、轉寄與「更多」的執行者；設定後重新計算每張卡片的動作。
    /// 沒有設定時（獨立閱讀視窗）一般郵件的卡片不顯示這些按鈕。
    /// </summary>
    public IReadingMessageCommands? MessageCommands
    {
        get => _messageCommands;
        set
        {
            _messageCommands = value;
            RefreshCardActions();
        }
    }

    /// <summary>
    /// 草稿卡片的「繼續編輯」與「捨棄」，以及衝突副本的標示；設定後重新計算每張卡片的動作，衝突的標示在下一次讀取討論串時取得。
    /// 沒有設定時（以範例資料啟動）草稿卡片沒有動作。
    /// </summary>
    public DraftActions? DraftActions
    {
        get => _draftActions;
        set
        {
            _draftActions = value;
            RefreshCardActions();
        }
    }

    /// <summary>
    /// 閱讀頁回報的有焦點的郵件；沒有任何卡片有焦點時為 <see langword="null"/>。
    /// 閱讀窗格同時把它交給工作脈絡，逐封的命令因此作用在它（沒有時是最後一封顯示的郵件）。
    /// </summary>
    public MessageId? FocusedMessage => _focusedMessage;

    public int BatchCount
    {
        get => _batchCount;
        private set => SetProperty(ref _batchCount, value);
    }

    /// <summary>選取的討論串來自幾個帳號。</summary>
    public int BatchAccountCount
    {
        get => _batchAccountCount;
        private set => SetProperty(ref _batchAccountCount, value);
    }

    public string? BatchTitle => State == ReadingState.Batch ? _text.Format("BatchTitle", BatchCount) : null;

    public string? BatchAccountsText => State != ReadingState.Batch ? null
        : BatchAccountCount == 1 ? _text["BatchAccountsOne"]
        : _text.Format("BatchAccountsMany", BatchAccountCount);

    /// <summary>範圍說明：選取是由全選產生時，指出只包含已載入的項目與其數量；其他情況為 <see langword="null"/>。</summary>
    public string? BatchScopeText => State == ReadingState.Batch && _batchIsSelectAll
        ? _text.Format("BatchScopeLoaded", BatchCount)
        : null;

    /// <summary>最近一次的討論串載入；供呼叫端等待或觀察失敗。</summary>
    public Task CurrentLoad { get; private set; } = Task.CompletedTask;

    /// <summary>還有可以展開的郵件。</summary>
    public bool CanExpandAll => Displayed().Any(state => !state.Expanded);

    /// <summary>還有可以摺疊的郵件（最後一封顯示的郵件不能摺疊）。</summary>
    public bool CanCollapseAll => Displayed().SkipLast(1).Any(state => state.Expanded);

    // 帳號讀取完成而且確定沒有任何帳號時，空狀態改為說明尚未新增帳號；讀取完成之前不先下結論
    private bool HasNoAccounts => _list.EmptyKind == ThreadListEmptyKind.NoAccounts;

    /// <summary>展開或摺疊一封郵件；展開時取得尚未取得的內文。</summary>
    public async Task SetExpandedAsync(MessageId message, bool expanded, CancellationToken cancellationToken)
    {
        if (Find(message) is not { } state || state.Expanded == expanded)
        {
            return;
        }

        // 最後一封顯示的郵件不能摺疊
        if (!expanded && Displayed().LastOrDefault() == state)
        {
            return;
        }

        state.Expanded = expanded;
        state.ChosenByUser = true;
        RaiseCardChanged(state);
        if (expanded)
        {
            await EnsureBodyAsync(state, cancellationToken);
        }
    }

    /// <summary>展開一個摺疊群組中的所有郵件。</summary>
    public async Task ExpandGroupAsync(string groupId, CancellationToken cancellationToken)
    {
        if (!_groups.TryGetValue(groupId, out List<MessageId>? members))
        {
            return;
        }

        foreach (MessageId message in members)
        {
            if (Find(message) is { } state)
            {
                state.Expanded = true;
                state.ChosenByUser = true;
            }
        }

        Rebuild();
        await LoadExpandedBodiesAsync(cancellationToken);
    }

    /// <summary>全部展開。</summary>
    public async Task ExpandAllAsync(CancellationToken cancellationToken)
    {
        foreach (ReadingMessageState state in Displayed())
        {
            state.Expanded = true;
            state.ChosenByUser = true;
        }

        Rebuild();
        await LoadExpandedBodiesAsync(cancellationToken);
    }

    /// <summary>全部摺疊；最後一封顯示的郵件保持展開。</summary>
    public void CollapseAll()
    {
        List<ReadingMessageState> displayed = [.. Displayed()];
        for (int index = 0; index < displayed.Count - 1; index++)
        {
            displayed[index].Expanded = false;
            displayed[index].ChosenByUser = true;
        }

        Rebuild();
    }

    /// <summary>切換「以原色顯示」，並重新產生所有框架。</summary>
    public void ToggleOriginalColors()
    {
        ShowOriginalColors = !ShowOriginalColors;
        RerenderAll();
    }

    /// <summary>顯示被隱藏的郵件。</summary>
    public async Task ShowHiddenAsync(CancellationToken cancellationToken)
    {
        if (_showHidden)
        {
            return;
        }

        _showHidden = true;
        Rebuild();
        await LoadExpandedBodiesAsync(cancellationToken);
    }

    /// <summary>執行一則行內通知的動作。</summary>
    public async Task NoticeActionAsync(MessageId message, ReadingNoticeKind kind, string action, CancellationToken cancellationToken)
    {
        if (Find(message) is not { } state)
        {
            return;
        }

        switch (action)
        {
            case ReadingActions.ShowRemoteOnce when kind == ReadingNoticeKind.RemoteContent:
                state.RemoteAllowedOnce = true;
                await RenderAsync(state, cancellationToken);
                break;
            case ReadingActions.ShowRemoteAlways when kind == ReadingNoticeKind.RemoteContent:
                _remoteContent.Allow(state.Message.From.Address);
                foreach (ReadingMessageState other in SameSender(state))
                {
                    await RenderAsync(other, cancellationToken);
                }

                break;
            case ReadingActions.ShowFullContent when kind == ReadingNoticeKind.Truncated:
                if (OpenFullContent is { } open && _thread is { } thread)
                {
                    open(thread, message);
                }
                else
                {
                    await ShowFullContentAsync(message, cancellationToken);
                }

                break;
            case ReadingActions.Retry when kind == ReadingNoticeKind.BodyUnavailable:
                state.Phase = BodyPhase.Idle;
                state.Outcome = null;
                state.RequestedDownload = false;
                await EnsureBodyAsync(state, cancellationToken);
                break;
            case ReadingActions.ShowOriginal or ReadingActions.ShowConverted when kind == ReadingNoticeKind.Converted:
                // 單封的暫時切換保存在轉換服務（這次執行有效）；它的變更通知讓這張卡片與同一封郵件的其他閱讀區重新產生
                _display?.SetShowOriginal(state.Id, action == ReadingActions.ShowOriginal);
                break;
            case ReadingActions.ReadAsPlainText or ReadingActions.ReadFormatted when kind == ReadingNoticeKind.Converted:
                state.PlainTextReading = action == ReadingActions.ReadAsPlainText;
                await RenderAsync(state, cancellationToken);
                break;
            case ReadingActions.CopyOriginal or ReadingActions.CopyDisplayed when kind == ReadingNoticeKind.Converted:
                await CopyTextAsync(state, original: action == ReadingActions.CopyOriginal, cancellationToken);
                break;
            default:
                // 帳號狀態的動作：只執行卡片上顯示的、帳號目前可以執行的動作（重試與立即同步直接交給同步服務，其餘以命令執行）
                if (kind == ReadingNoticeKind.BodyUnavailable
                    && IsAccountProblem(state)
                    && _cards.AccountProblem is { } account
                    && account.Actions.FirstOrDefault(item => ReadingActions.Account(item.Action) == action) is { } chosen)
                {
                    account.Execute(chosen.Action);
                }

                break;
        }
    }

    /// <summary>
    /// 以不截斷的方式顯示一封郵件（其餘上限與政策不變）。郵件還沒有讀到時先記下，讀到之後就以不截斷的方式產生；
    /// 換到另一個討論串時忘掉。
    /// </summary>
    public async Task ShowFullContentAsync(MessageId message, CancellationToken cancellationToken)
    {
        _fullContent.Add(message);
        if (Find(message) is not { } state || state.Untruncated)
        {
            return;
        }

        state.Untruncated = true;
        if (state.Phase == BodyPhase.Ready)
        {
            await RenderAsync(state, cancellationToken);
        }
    }

    /// <summary>執行一個附件的動作。</summary>
    public async Task AttachmentActionAsync(MessageId message, string section, ReadingAttachmentAction action, CancellationToken cancellationToken)
    {
        if (Find(message) is not { } state || _content is null)
        {
            return;
        }

        AttachmentState attachment = state.AttachmentFor(section);
        switch (action)
        {
            case ReadingAttachmentAction.Cancel:
                attachment.Download?.Cancel();
                break;
            case ReadingAttachmentAction.Save:
                await SaveAsync(state, section, cancellationToken);
                break;
            case ReadingAttachmentAction.Open:
                await OpenAsync(state, section, cancellationToken);
                break;
            case ReadingAttachmentAction.Preview:
                Preview(state, section);
                break;
            default:
                break;
        }
    }

    /// <summary>把一封郵件的全部附件存到使用者選擇的資料夾。</summary>
    public async Task SaveAllAttachmentsAsync(MessageId message, CancellationToken cancellationToken)
    {
        if (Find(message) is not { } state || _content is null || _files.ChooseSaveFolder() is not { } folder)
        {
            return;
        }

        foreach (string section in Sections(state))
        {
            await DownloadAsync(
                state,
                section,
                (stream, progress, token) => _content.DownloadPartAsync(state.Id, section, stream, progress, token),
                (write, token) => _files.WriteAsync(folder, FileNameFor(state, section), write, token),
                cancellationToken);
        }
    }

    /// <summary>
    /// 閱讀頁回報鍵盤焦點所在的卡片（點擊卡片內的按鈕也會先移動焦點）；焦點離開所有卡片時傳入 <see langword="null"/>。
    /// 不在目前討論串中的郵件視為沒有焦點。
    /// </summary>
    public void SetFocusedMessage(MessageId? message)
    {
        MessageId? focused = message is { } id && Find(id) is not null ? id : null;
        _focusedMessage = focused;
        if (_fixedThread is null)
        {
            _workspace.SetFocusedMessage(focused);
        }
    }

    /// <summary>
    /// 閱讀頁回報使用者切換了一封郵件的末端引文：記下切換之後是否展開，列印與之後重送的卡片都依它處理引文
    /// （頁面重新載入或卡片重建時因此與畫面相同）。頁面已經是這個狀態，更新的卡片不會讓它重建框架。
    /// 不在目前討論串中的郵件，或狀態沒有改變時不做任何事。
    /// </summary>
    public void SetQuoteExpanded(MessageId message, bool expanded)
    {
        if (Find(message) is not { } state || state.QuoteExpanded == expanded)
        {
            return;
        }

        state.QuoteExpanded = expanded;
        RaiseCardChanged(state);
    }

    /// <summary>
    /// 重新計算每張卡片的動作與可用性，只通知有改變的卡片。命令的可用性改變時（選取、帳號、檢視、復原堆疊等）由外殼呼叫。
    /// </summary>
    public void RefreshCardActions()
    {
        foreach (ReadingMessageState state in Displayed().ToList())
        {
            IReadOnlyList<ReadingCardActionState> actions = ActionsFor(state);
            if (!actions.SequenceEqual(state.Actions))
            {
                state.Actions = actions;
                RaiseCardChanged(state);
            }
        }
    }

    /// <summary>
    /// 執行卡片上的一個動作。一般郵件的回覆、全部回覆、轉寄與「更多」以那張卡片的郵件為作用對象經由命令系統執行；
    /// 草稿卡片的「繼續編輯」開啟本機草稿（伺服器上其他用戶端的草稿先採用），「捨棄」之後 10 秒內可以復原。
    /// 「退訂」依那封郵件的退訂方式執行（郵件所屬的帳號開成新信）。
    /// 動作不適用於這張卡片（例如對草稿按回覆）或沒有對應的執行者時不做任何事。
    /// </summary>
    public async Task CardActionAsync(MessageId message, ReadingCardAction action, CancellationToken cancellationToken)
    {
        if (Find(message) is not { } state || _thread is not { } thread)
        {
            return;
        }

        SetFocusedMessage(message);
        if (state.Message.IsDraft)
        {
            await DraftActionAsync(state, action, cancellationToken);
            return;
        }

        switch (action)
        {
            case ReadingCardAction.Reply:
                _messageCommands?.Execute(ReadingMessageCommandIds.Reply, thread, message);
                break;
            case ReadingCardAction.ReplyAll:
                _messageCommands?.Execute(ReadingMessageCommandIds.ReplyAll, thread, message);
                break;
            case ReadingCardAction.Forward:
                _messageCommands?.Execute(ReadingMessageCommandIds.Forward, thread, message);
                break;
            case ReadingCardAction.More:
                _messageCommands?.ShowMenu(thread, message);
                break;
            case ReadingCardAction.Unsubscribe when _unsubscribe is { } unsubscribe:
                await unsubscribe.UnsubscribeAsync(_account, state.Message, cancellationToken);
                break;
            default:
                break;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _workspace.PropertyChanged -= OnWorkspacePropertyChanged;
        _workspace.SelectionChanged -= OnSelectionChanged;
        _list.PropertyChanged -= OnListPropertyChanged;
        if (_display is not null)
        {
            _display.Changed -= OnDisplayConversionChanged;
        }

        if (_invites is not null)
        {
            _invites.CalendarChanged -= OnInviteCalendarChanged;
        }

        if (_accountStatus is not null)
        {
            _accountStatus.StatusChanged -= OnAccountStatusChanged;
        }

        StopWatching();
        _loadCancellation.Cancel();
        _loadCancellation.Dispose();
    }

    private static int CompareByDate(ReadingMessageState first, ReadingMessageState second)
    {
        int byDate = first.Message.Date.CompareTo(second.Message.Date);
        return byDate != 0 ? byDate : first.Id.Value.CompareTo(second.Id.Value);
    }

    private IEnumerable<ReadingMessageState> Displayed() => _messages.Where(state => _showHidden || !state.Hidden);

    private async Task DraftActionAsync(ReadingMessageState state, ReadingCardAction action, CancellationToken cancellationToken)
    {
        if (_draftActions is not { } drafts)
        {
            return;
        }

        DraftId? local = state.Message.Draft;
        switch (action)
        {
            case ReadingCardAction.ContinueDraft when local is { } draft:
                await drafts.OpenAsync(draft, cancellationToken);
                break;
            case ReadingCardAction.ContinueDraft:
                await drafts.ContinueServerDraftAsync(state.Id, cancellationToken);
                break;
            case ReadingCardAction.DiscardDraft when local is { } draft:
                await drafts.DiscardAsync(draft, cancellationToken);
                break;
            case ReadingCardAction.DiscardDraft:
                await drafts.DiscardServerDraftAsync(state.Id, cancellationToken);
                break;
            default:
                break;
        }
    }

    /// <summary>
    /// 一張卡片的動作：草稿卡片是繼續編輯與捨棄；一般郵件是退訂（有退訂方式時）、回覆、全部回覆、轉寄（可用性取自命令系統）與「更多」。
    /// 沒有對應的執行者時沒有那些動作。
    /// </summary>
    private List<ReadingCardActionState> ActionsFor(ReadingMessageState state)
    {
        if (state.Message.IsDraft)
        {
            return _draftActions is { } drafts
                ? [new(ReadingCardAction.ContinueDraft, drafts.OpenUnavailableReason), new(ReadingCardAction.DiscardDraft, null)]
                : [];
        }

        var actions = new List<ReadingCardActionState>(5);
        if (_unsubscribe is { } unsubscribe && unsubscribe.MethodFor(state.Message).Kind != UnsubscribeMethodKind.None)
        {
            actions.Add(new(ReadingCardAction.Unsubscribe, null));
        }

        if (_messageCommands is { } commands && _thread is { } thread)
        {
            actions.Add(new(ReadingCardAction.Reply, commands.FindUnavailableReason(ReadingMessageCommandIds.Reply, thread, state.Id)));
            actions.Add(new(ReadingCardAction.ReplyAll, commands.FindUnavailableReason(ReadingMessageCommandIds.ReplyAll, thread, state.Id)));
            actions.Add(new(ReadingCardAction.Forward, commands.FindUnavailableReason(ReadingMessageCommandIds.Forward, thread, state.Id)));
            actions.Add(new(ReadingCardAction.More, null));
        }

        return actions;
    }

    /// <summary>本機草稿是衝突副本時的標示：「衝突的版本」加上原本的草稿的主旨（原本的草稿已不存在時只有前者）。</summary>
    private async Task LoadConflictsAsync(CancellationToken cancellationToken)
    {
        foreach (ReadingMessageState state in _messages)
        {
            if (state.Message.Draft is not { } draft || _draftActions is not { } drafts)
            {
                state.Conflict = null;
                continue;
            }

            DraftConflict? conflict = await drafts.FindConflictAsync(draft, cancellationToken);
            state.Conflict = conflict switch
            {
                null => null,
                { OriginalSubject: { } subject } => _text.Format("ConflictVersionOf", subject.Length > 0 ? subject : _text["NoSubject"]),
                _ => _text["ConflictVersion"],
            };
        }
    }

    private IEnumerable<ReadingMessageState> SameSender(ReadingMessageState state) =>
        _messages.Where(other => string.Equals(other.Message.From.Address, state.Message.From.Address, StringComparison.OrdinalIgnoreCase));

    private ReadingMessageState? Find(MessageId message) => _messages.FirstOrDefault(state => state.Id == message);

    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WorkspaceContext.ReadingTarget))
        {
            Refresh();
        }
    }

    private void OnSelectionChanged(object? sender, EventArgs e)
    {
        if (State == ReadingState.Batch)
        {
            UpdateBatch();
        }
    }

    private void OnListPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ThreadListViewModel.EmptyKind))
        {
            OnPropertyChanged(nameof(EmptyTitle));
            OnPropertyChanged(nameof(EmptyDescription));
        }
    }

    private void Refresh()
    {
        if (_fixedThread is { } fixedThread)
        {
            ShowThread(fixedThread, retained: false);
            return;
        }

        ReadingTarget target = _workspace.ReadingTarget;
        switch (target.Kind)
        {
            case ReadingTargetKind.Thread or ReadingTargetKind.Retained:
                ShowThread(target.Thread!.Value, retained: target.Kind == ReadingTargetKind.Retained);
                break;
            case ReadingTargetKind.Batch:
                ClearThread();
                State = ReadingState.Batch;
                UpdateBatch();
                break;
            default:
                ClearThread();
                State = ReadingState.Empty;
                break;
        }

        OnPropertyChanged(nameof(BatchTitle));
        OnPropertyChanged(nameof(BatchAccountsText));
        OnPropertyChanged(nameof(BatchScopeText));
    }

    private void ShowThread(ThreadId thread, bool retained)
    {
        State = ReadingState.Thread;
        if (_thread != thread)
        {
            ClearThread();
            _thread = thread;
            IsLoading = true;
            CurrentLoad = LoadThreadAsync(thread, reload: false, _loadCancellation.Token);
        }

        IsRetained = retained;
    }

    private void ClearThread()
    {
        StopWatching();
        _loadCancellation.Cancel();
        _loadCancellation.Dispose();
        _loadCancellation = new CancellationTokenSource();
        foreach (ReadingMessageState state in _messages)
        {
            foreach (AttachmentState attachment in state.Attachments.Values)
            {
                attachment.Download?.Cancel();
            }
        }

        bool had = _thread is not null;
        _thread = null;
        _messages.Clear();
        SetFocusedMessage(null);
        _groups.Clear();
        _fullContent.Clear();
        Items = [];
        HiddenNotice = null;
        IsThreadGone = false;
        ShowsJunkMail = false;
        ShowOriginalColors = false;
        _showHidden = false;
        _rawSubject = string.Empty;
        Subject = null;
        HasSubject = false;
        HeaderLabels = [];
        IsLoading = false;
        IsRetained = false;
        if (had)
        {
            Cleared?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task LoadThreadAsync(ThreadId thread, bool reload, CancellationToken cancellationToken)
    {
        try
        {
            ThreadContent? content = await _reader.GetThreadAsync(thread, cancellationToken);
            if (_thread != thread)
            {
                return;
            }

            if (content is null)
            {
                // 討論串已經消失：保留空白的閱讀區，清單的選取由工作脈絡處理
                _messages.Clear();
                Rebuild();
                return;
            }

            _account = content.Account;
            _cards.AccountStatus = _accountStatus?.For(content.Account);
            _accountNoticeKey = AccountNoticeKey();
            _rawSubject = content.Subject;
            string subject = await DisplayTextAsync(content.Subject, AccountMode(), cancellationToken);
            if (_thread != thread)
            {
                return;
            }

            HasSubject = content.Subject.Length > 0;
            Subject = HasSubject ? subject : _text["NoSubject"];
            _cards.SelfAddress = await SelfAddressAsync(content.Account, cancellationToken);
            _viewingDiscarded = await ViewingDiscardedAsync(cancellationToken);
            IReadOnlyList<string> labels = await HeaderLabelsAsync(content, cancellationToken);
            if (_thread != thread)
            {
                return;
            }

            HeaderLabels = labels;

            MergeMessages(content.Messages, reload);
            await LoadConflictsAsync(cancellationToken);
            await ConvertSnippetsAsync([.. _messages], cancellationToken);
            Rebuild();
            StartWatching(thread);
            await RequestBodiesAsync(cancellationToken);
            await LoadExpandedBodiesAsync(cancellationToken);
            await LoadInvitesAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 選取已經改變，舊討論串的內容不再需要
        }
        finally
        {
            if (_thread == thread)
            {
                IsLoading = false;
            }
        }
    }

    /// <summary>
    /// 把讀到的郵件併進目前的狀態：重新讀取時保留使用者對每封郵件的展開選擇，新出現的郵件依預設規則決定。
    /// </summary>
    private void MergeMessages(IReadOnlyList<ThreadMessage> messages, bool reload)
    {
        var byId = _messages.ToDictionary(state => state.Id);
        var current = new List<ReadingMessageState>(messages.Count);
        foreach (ThreadMessage message in messages)
        {
            if (byId.TryGetValue(message.Id, out ReadingMessageState? existing))
            {
                existing.Message = message;
                current.Add(existing);
                byId.Remove(message.Id);
            }
            else
            {
                current.Add(new ReadingMessageState(message) { Untruncated = _fullContent.Contains(message.Id) });
            }
        }

        foreach (MessageId removed in byId.Keys)
        {
            CardRemoved?.Invoke(this, new ReadingCardEventArgs(removed));
        }

        _messages.Clear();
        _messages.AddRange(Order(current));
        if (_focusedMessage is { } focused && byId.ContainsKey(focused))
        {
            SetFocusedMessage(null);
        }

        ApplyHiding();
        ApplyDefaultExpansion(reload);
    }

    /// <summary>郵件的順序：依日期由舊到新，草稿回覆排在它所回覆的郵件之後。</summary>
    private static List<ReadingMessageState> Order(List<ReadingMessageState> messages)
    {
        var byDate = new List<ReadingMessageState>(messages);
        byDate.Sort(CompareByDate);

        var drafts = new List<ReadingMessageState>();
        var rest = new List<ReadingMessageState>(byDate.Count);
        foreach (ReadingMessageState state in byDate)
        {
            (state.Message.IsDraft && state.Message.InReplyTo is { Length: > 0 } ? drafts : rest).Add(state);
        }

        foreach (ReadingMessageState draft in drafts)
        {
            int target = rest.FindIndex(state => state.Message.MessageIdHeader == draft.Message.InReplyTo);
            if (target < 0)
            {
                // 回覆的對象不在這個討論串中：依日期排入
                target = rest.FindLastIndex(state => CompareByDate(state, draft) <= 0);
            }

            rest.Insert(target + 1, draft);
        }

        return rest;
    }

    /// <summary>
    /// 所有副本都在垃圾郵件或垃圾桶的郵件預設不顯示；目前的檢視是垃圾郵件或垃圾桶時反過來。
    /// </summary>
    private void ApplyHiding()
    {
        foreach (ReadingMessageState state in _messages)
        {
            state.Hidden = _viewingDiscarded ? !state.Message.OnlyInJunkOrTrash : state.Message.OnlyInJunkOrTrash;
        }

        // 全部都會被隱藏時不隱藏任何一封：空白的閱讀區比「全部隱藏」更難理解
        if (_messages.Count > 0 && _messages.All(state => state.Hidden))
        {
            foreach (ReadingMessageState state in _messages)
            {
                state.Hidden = false;
            }
        }
    }

    /// <summary>預設展開的郵件：未讀的郵件、最後一封顯示的郵件與最後一封草稿。</summary>
    private void ApplyDefaultExpansion(bool reload)
    {
        List<ReadingMessageState> displayed = [.. Displayed()];
        ReadingMessageState? lastDraft = displayed.LastOrDefault(state => state.Message.IsDraft);
        for (int index = 0; index < displayed.Count; index++)
        {
            ReadingMessageState state = displayed[index];
            if (reload && state.ChosenByUser)
            {
                continue;
            }

            state.Expanded = state.Message.IsUnread || index == displayed.Count - 1 || state == lastDraft;
        }

        // 最後一封顯示的郵件不能摺疊
        if (displayed.Count > 0)
        {
            displayed[^1].Expanded = true;
        }
    }

    /// <summary>以目前的狀態產生整份卡片清單，並通知呼叫端重送。</summary>
    private void Rebuild()
    {
        List<ReadingMessageState> displayed = [.. Displayed()];
        int hidden = _messages.Count - displayed.Count;
        HiddenNotice = hidden > 0 ? _cards.HiddenNotice(hidden, _viewingDiscarded) : null;
        ShowsJunkMail = displayed.Any(state => state.Message.HasJunkPlacement);

        _groups.Clear();
        foreach (ReadingMessageState state in displayed)
        {
            state.Actions = ActionsFor(state);
        }

        var items = new List<ReadingItem>(displayed.Count);
        var pending = new List<ReadingMessageState>();
        for (int index = 0; index < displayed.Count; index++)
        {
            ReadingMessageState state = displayed[index];
            bool last = index == displayed.Count - 1;

            // 第一封之後連續 3 封以上摺疊的郵件合成一列
            if (!state.Expanded && index > 0 && !last)
            {
                pending.Add(state);
                continue;
            }

            Flush(items, pending, displayed);
            items.Add(new ReadingCardItem(_cards.Build(state, collapsible: true, lastDisplayed: last)));
        }

        Flush(items, pending, displayed);
        Items = items;
        IsThreadGone = _messages.Count == 0;
        ThreadShown?.Invoke(this, EventArgs.Empty);
        OnPropertyChanged(nameof(CanExpandAll));
        OnPropertyChanged(nameof(CanCollapseAll));
    }

    private void Flush(List<ReadingItem> items, List<ReadingMessageState> pending, List<ReadingMessageState> displayed)
    {
        if (pending.Count == 0)
        {
            return;
        }

        if (pending.Count >= GroupThreshold)
        {
            string groupId = string.Create(CultureInfo.InvariantCulture, $"g{pending[0].Id.Value}");
            _groups[groupId] = [.. pending.Select(state => state.Id)];
            items.Add(new ReadingGroupItem(groupId, _cards.GroupLabel(pending.Count)));
        }
        else
        {
            foreach (ReadingMessageState state in pending)
            {
                items.Add(new ReadingCardItem(_cards.Build(state, collapsible: true, lastDisplayed: state == displayed[^1])));
            }
        }

        pending.Clear();
    }

    private void RaiseCardChanged(ReadingMessageState state)
    {
        List<ReadingMessageState> displayed = [.. Displayed()];
        int index = displayed.IndexOf(state);
        if (index < 0)
        {
            return;
        }

        ReadingCard card = _cards.Build(state, collapsible: true, lastDisplayed: index == displayed.Count - 1);
        Items = [.. Items.Select(item => item is ReadingCardItem existing && existing.Card.Message == state.Id ? new ReadingCardItem(card) : item)];
        CardChanged?.Invoke(this, new ReadingCardEventArgs(state.Id));
        OnPropertyChanged(nameof(CanExpandAll));
        OnPropertyChanged(nameof(CanCollapseAll));
    }

    /// <summary>內文因帳號層級的問題（帳號沒有在同步、帳號的錯誤）而無法下載。</summary>
    private static bool IsAccountProblem(ReadingMessageState state) =>
        state.Phase == BodyPhase.Unavailable && state.Outcome is ContentOutcome.AccountNotSyncing or ContentOutcome.AccountError;

    private string? AccountNoticeKey() => _cards.AccountProblem?.Status?.MessageKey;

    /// <summary>
    /// 帳號的狀態改變（已在介面執行緒上）：內文因帳號問題無法下載的卡片改顯示目前的說明與動作。
    /// 任何帳號的同步進度都會引發這個事件，顯示的說明沒有改變時不重新產生卡片。
    /// </summary>
    private void OnAccountStatusChanged(object? sender, EventArgs e)
    {
        string? key = AccountNoticeKey();
        if (_disposed || key == _accountNoticeKey)
        {
            return;
        }

        _accountNoticeKey = key;
        foreach (ReadingMessageState state in _messages.Where(IsAccountProblem).ToList())
        {
            RaiseCardChanged(state);
        }
    }

    private async Task<string> SelfAddressAsync(AccountId account, CancellationToken cancellationToken)
    {
        MailboxDirectory directory = await _directory.GetAsync(cancellationToken);
        return directory.Accounts.FirstOrDefault(entry => entry.Account.Id == account)?.Account.Address ?? string.Empty;
    }

    /// <summary>目前的檢視是垃圾郵件或垃圾桶：隱藏的規則反過來。</summary>
    private async Task<bool> ViewingDiscardedAsync(CancellationToken cancellationToken)
    {
        // 獨立閱讀視窗以開啟當時的檢視為準，不隨主視窗切換檢視而改變
        MailboxView view = _fixedThread is null ? _workspace.CurrentView : _fixedView;
        if (view.Kind is not (MailboxViewKind.Folder or MailboxViewKind.Label) || view.Folder is not { } folder)
        {
            return false;
        }

        MailboxDirectory directory = await _directory.GetAsync(cancellationToken);
        return directory.Accounts
            .SelectMany(account => Flatten(account.Folders))
            .FirstOrDefault(entry => entry.Id == folder)?.Role is FolderRole.Junk or FolderRole.Trash;
    }

    private static IEnumerable<MailFolder> Flatten(IEnumerable<MailFolder> folders) =>
        folders.SelectMany(folder => Flatten(folder.Children).Prepend(folder));

    /// <summary>
    /// 標頭的標籤：目前檢視的標籤依 <see cref="ViewingDiscardedAsync"/> 同樣的檢視（獨立閱讀視窗以開啟當時的檢視為準）。
    /// 討論串沒有標籤時不讀取帳號目錄。
    /// </summary>
    private async Task<IReadOnlyList<string>> HeaderLabelsAsync(ThreadContent content, CancellationToken cancellationToken)
    {
        if (content.Labels.Count == 0)
        {
            return [];
        }

        MailboxView view = _fixedThread is null ? _workspace.CurrentView : _fixedView;
        MailboxDirectory directory = await _directory.GetAsync(cancellationToken);
        IReadOnlyList<MailFolder> folders = directory.Accounts.FirstOrDefault(entry => entry.Account.Id == content.Account)?.Folders ?? [];
        return ThreadHeaderLabels.Visible(content.Labels, view, folders);
    }

    /// <summary>對展開而只有標頭的郵件請求內文與內嵌部分；最後一封展開的是被顯示的那一封。</summary>
    private async Task RequestBodiesAsync(CancellationToken cancellationToken)
    {
        if (_content is null)
        {
            return;
        }

        List<ReadingMessageState> wanted =
        [
            .. Displayed().Where(state => state.Expanded
                && !state.Message.IsDraft
                && state.Message.Body == BodyAvailability.HeadersOnly
                && state.Phase == BodyPhase.Idle),
        ];
        if (wanted.Count == 0)
        {
            return;
        }

        foreach (ReadingMessageState state in wanted)
        {
            state.RequestedDownload = true;
            state.Phase = BodyPhase.Loading;
            state.LoadingSince = _timeProvider.GetUtcNow();
            RaiseCardChanged(state);
        }

        await RequestAsync([.. wanted.Select(state => state.Id)], wanted[^1].Id, cancellationToken);
    }

    private async Task RequestAsync(IReadOnlyList<MessageId> messages, MessageId displayed, CancellationToken cancellationToken)
    {
        if (_content is null)
        {
            return;
        }

        IReadOnlyList<MessageContentResult> results = await _content.RequestBodiesAsync(new BodyRequest(messages, displayed), cancellationToken);
        foreach (MessageContentResult result in results)
        {
            if (Find(result.Message) is not { } state)
            {
                continue;
            }

            if (result.Outcome == ContentOutcome.Completed)
            {
                state.Phase = BodyPhase.Idle;
                state.Outcome = null;
            }
            else
            {
                state.Phase = BodyPhase.Unavailable;
                state.Outcome = result.Outcome;
                RaiseCardChanged(state);
            }
        }
    }

    private async Task LoadExpandedBodiesAsync(CancellationToken cancellationToken)
    {
        foreach (ReadingMessageState state in Displayed().Where(state => state.Expanded).ToList())
        {
            await EnsureBodyAsync(state, cancellationToken);
        }
    }

    private async Task EnsureBodyAsync(ReadingMessageState state, CancellationToken cancellationToken)
    {
        // 草稿以草稿卡片顯示：不下載也不顯示內文（本機草稿郵件本來就沒有 MIME 部分）
        if (state.Message.IsDraft || state.Phase is BodyPhase.Ready or BodyPhase.Unavailable or BodyPhase.Loading)
        {
            return;
        }

        await ReadAndRenderAsync(state, cancellationToken);
    }

    private async Task ReadAndRenderAsync(ReadingMessageState state, CancellationToken cancellationToken)
    {
        BodyReadResult result = await _bodies.ReadBodiesAsync(state.Id, cancellationToken);
        state.InlineParts = result.InlineParts;
        switch (result.State)
        {
            case BodyReadState.Available:
                state.HasNoText = result.Bodies.Count == 0;
                state.Phase = BodyPhase.Ready;
                state.Outcome = null;
                await RenderAsync(state, result.Bodies, cancellationToken);
                break;

            case BodyReadState.NotDownloaded when !state.RequestedDownload:
                state.RequestedDownload = true;
                state.Phase = BodyPhase.Loading;
                state.LoadingSince ??= _timeProvider.GetUtcNow();
                RaiseCardChanged(state);
                await RequestAsync([state.Id], state.Id, cancellationToken);
                if (state.Phase == BodyPhase.Idle)
                {
                    await ReadAndRenderAsync(state, cancellationToken);
                }

                break;

            case BodyReadState.NotDownloaded:
                // 下載回報完成，內文卻還是讀不到：不再請求，由使用者按「重試」
                state.Phase = BodyPhase.Unavailable;
                state.Outcome = ContentOutcome.Failed;
                state.LoadingSince = null;
                RaiseCardChanged(state);
                break;

            case BodyReadState.Missing when !state.RetriedAfterMissing:
                // 參照已由讀取端修正；重新請求一次下載
                state.RetriedAfterMissing = true;
                state.Phase = BodyPhase.Idle;
                await ReadAndRenderAsync(state, cancellationToken);
                break;

            case BodyReadState.Missing:
                state.Phase = BodyPhase.Unavailable;
                state.Outcome = ContentOutcome.Failed;
                RaiseCardChanged(state);
                break;

            default:
                _messages.Remove(state);
                CardRemoved?.Invoke(this, new ReadingCardEventArgs(state.Id));
                Rebuild();
                break;
        }
    }

    private Task RenderAsync(ReadingMessageState state, CancellationToken cancellationToken) =>
        RenderAsync(state, null, cancellationToken);

    private async Task RenderAsync(ReadingMessageState state, IReadOnlyList<BodyText>? bodies, CancellationToken cancellationToken)
    {
        if (bodies is null)
        {
            BodyReadResult result = await _bodies.ReadBodiesAsync(state.Id, cancellationToken);
            if (result.State != BodyReadState.Available)
            {
                return;
            }

            state.InlineParts = result.InlineParts;
            bodies = result.Bodies;
        }

        state.Rendered = await _renderer.RenderAsync(Request(state, bodies), cancellationToken);
        state.Phase = BodyPhase.Ready;
        state.LoadingSince = null;
        RaiseCardChanged(state);
    }

    /// <summary>
    /// 內容管線的請求：帳號的有效模式（不含單封的切換，管線據此判斷轉換會不會改變文字）、是否顯示原文與是否以純文字閱讀。
    /// 帳號的模式是不轉換時純文字閱讀也一併結束：沒有轉換就沒有標示，使用者無法切換回來。
    /// </summary>
    private MessageRenderRequest Request(ReadingMessageState state, IReadOnlyList<BodyText> bodies)
    {
        ChineseConversionMode mode = AccountMode();
        if (mode == ChineseConversionMode.Off)
        {
            state.PlainTextReading = false;
        }

        var context = new MessageRenderContext(
            _account,
            state.Message.From.Address.ToLowerInvariant(),
            state.Message.HasJunkPlacement,
            state.RemoteAllowedOnce || _remoteContent.Allows(state.Message.From.Address),
            ShowOriginalColors,
            _colorScheme);
        return new MessageRenderRequest(state.Id, bodies, state.InlineParts, context, state.Untruncated)
        {
            Conversion = mode,
            ShowOriginal = _display?.IsShowingOriginal(state.Id) ?? false,
            PlainTextReading = state.PlainTextReading,
        };
    }

    /// <summary>顯示中的討論串所屬帳號的有效模式；沒有轉換服務時是不轉換。</summary>
    private ChineseConversionMode AccountMode() => _display?.ModeFor(_account) ?? ChineseConversionMode.Off;

    /// <summary>在背景轉換一段要顯示的文字；不轉換時直接傳回原文，不經過背景執行緒也不載入引擎。</summary>
    private async Task<string> DisplayTextAsync(string text, ChineseConversionMode mode, CancellationToken cancellationToken)
    {
        if (_display is not { } display || mode == ChineseConversionMode.Off || text.Length == 0)
        {
            return text;
        }

        return await Task.Run(() => display.ConvertText(text, mode), cancellationToken);
    }

    /// <summary>依每封郵件的有效模式（含單封的切換）在背景轉換卡片的摘要。</summary>
    private async Task ConvertSnippetsAsync(IReadOnlyList<ReadingMessageState> states, CancellationToken cancellationToken)
    {
        if (_display is not { } display)
        {
            return;
        }

        (ReadingMessageState State, string Snippet, ChineseConversionMode Mode)[] items =
            [.. states.Select(state => (state, state.Message.Snippet, display.ModeFor(_account, state.Id)))];
        if (items.All(item => item.Mode == ChineseConversionMode.Off))
        {
            foreach ((ReadingMessageState state, _, _) in items)
            {
                state.DisplaySnippet = null;
            }

            return;
        }

        string[] converted = await Task.Run(() => items.Select(item => display.ConvertText(item.Snippet, item.Mode)).ToArray(), cancellationToken);
        for (int index = 0; index < items.Length; index++)
        {
            items[index].State.DisplaySnippet = converted[index];
        }
    }

    /// <summary>把整封郵件的內文文字（原文或畫面上顯示的文字）放進剪貼簿；內文讀不到時不做任何事。</summary>
    private async Task CopyTextAsync(ReadingMessageState state, bool original, CancellationToken cancellationToken)
    {
        if (_textSource is null || _clipboard is null)
        {
            return;
        }

        BodyReadResult result = await _bodies.ReadBodiesAsync(state.Id, cancellationToken);
        if (result.State != BodyReadState.Available)
        {
            return;
        }

        MessageText text = await _textSource.GetTextAsync(Request(state, result.Bodies), cancellationToken);
        _clipboard.TrySetText(original ? text.Original : text.Displayed);
    }

    /// <summary>台灣繁體顯示的設定改變（可能在任何執行緒上通知）：影響閱讀區時回到介面執行緒重新取得。</summary>
    private void OnDisplayConversionChanged(object? sender, DisplayConversionChangedEventArgs e)
    {
        if (e.AffectsReading)
        {
            _ui.Post(_ => ApplyDisplayChange(e), null);
        }
    }

    /// <summary>
    /// 只有單封的切換改變時，只重新產生切換了的郵件；其他設定改變時重新轉換主旨、所有卡片的摘要並重新產生所有已顯示的內文。
    /// </summary>
    private void ApplyDisplayChange(DisplayConversionChangedEventArgs e)
    {
        if (_disposed || _thread is null || _messages.Count == 0)
        {
            return;
        }

        bool onlyToggles = e.Changes == DisplayConversionChanges.ShowingOriginal;
        HashSet<MessageId> toggled = [.. e.Previous.ShowingOriginal];
        toggled.SymmetricExceptWith(e.Current.ShowingOriginal);
        List<ReadingMessageState> targets = [.. Displayed().Where(state => !onlyToggles || toggled.Contains(state.Id))];
        if (targets.Count == 0)
        {
            return;
        }

        CurrentLoad = RefreshDisplayAsync(targets, refreshSubject: !onlyToggles, _loadCancellation.Token);
    }

    private async Task RefreshDisplayAsync(List<ReadingMessageState> targets, bool refreshSubject, CancellationToken cancellationToken)
    {
        try
        {
            ThreadId? thread = _thread;
            if (refreshSubject && HasSubject)
            {
                string subject = await DisplayTextAsync(_rawSubject, AccountMode(), cancellationToken);
                if (_thread != thread)
                {
                    return;
                }

                Subject = subject;
            }

            await ConvertSnippetsAsync(targets, cancellationToken);
            foreach (ReadingMessageState state in targets)
            {
                if (state.Phase == BodyPhase.Ready && !state.HasNoText)
                {
                    await RenderAsync(state, cancellationToken);
                }
                else
                {
                    RaiseCardChanged(state);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 討論串已經換掉
        }
    }

    /// <summary>配色或「以原色顯示」改變時，重新產生每一封已展開的郵件的框架。</summary>
    private void RerenderAll()
    {
        if (_thread is null)
        {
            return;
        }

        CurrentLoad = RerenderAsync(_loadCancellation.Token);
    }

    private async Task RerenderAsync(CancellationToken cancellationToken)
    {
        try
        {
            foreach (ReadingMessageState state in Displayed().Where(state => state.Phase == BodyPhase.Ready && !state.HasNoText).ToList())
            {
                await RenderAsync(state, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 討論串已經換掉
        }
    }

    private void StartWatching(ThreadId thread)
    {
        _watch ??= _watcher.Watch(thread, OnContentChanged);
        _refresh ??= _timeProvider.CreateTimer(_ => _ui.Post(_ => ReloadAsync(), null), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    private void StopWatching()
    {
        _watch?.Dispose();
        _watch = null;
        _refresh?.Dispose();
        _refresh = null;
    }

    /// <summary>變更可能在任何執行緒上通知；合併為一次延遲的重新讀取。</summary>
    private void OnContentChanged() => _refresh?.Change(RefreshDelay, Timeout.InfiniteTimeSpan);

    private void ReloadAsync()
    {
        if (_disposed || _thread is not { } thread)
        {
            return;
        }

        CurrentLoad = LoadThreadAsync(thread, reload: true, _loadCancellation.Token);
    }

    private static IEnumerable<string> Sections(ReadingMessageState state) =>
        state.Message.Attachments.Select(attachment => attachment.Section)
            .Concat(state.Rendered?.InlineSectionsForAttachments ?? [])
            .Where(section => section.Length > 0)
            .Distinct(StringComparer.Ordinal);

    private string FileNameFor(ReadingMessageState state, string section)
    {
        AttachmentInfo? attachment = state.Message.Attachments.FirstOrDefault(item => item.Section == section);
        string contentType = attachment?.ContentType
            ?? state.InlineParts.FirstOrDefault(part => part.Section == section)?.ContentType
            ?? string.Empty;
        return AttachmentFileNames.ForDisk(attachment?.FileName, AttachmentFileNames.DefaultName(_text["AttachmentDefaultName"], contentType));
    }

    private async Task SaveAsync(ReadingMessageState state, string section, CancellationToken cancellationToken)
    {
        if (_content is null || _files.ChooseSaveFile(FileNameFor(state, section)) is not { } path)
        {
            return;
        }

        await DownloadAsync(
            state,
            section,
            (stream, progress, token) => _content.DownloadPartAsync(state.Id, section, stream, progress, token),
            async (write, token) =>
            {
                await _files.WriteToAsync(path, write, token);
                return path;
            },
            cancellationToken);
    }

    private async Task OpenAsync(ReadingMessageState state, string section, CancellationToken cancellationToken)
    {
        if (_content is null)
        {
            return;
        }

        string fileName = FileNameFor(state, section);
        if (AttachmentFileNames.IsDangerous(fileName) && !await ConfirmDangerousAsync(fileName))
        {
            return;
        }

        string folder = _files.CreateOpenFolder();
        string? written = await DownloadAsync(
            state,
            section,
            (stream, progress, token) => _content.DownloadPartAsync(state.Id, section, stream, progress, token),
            (write, token) => _files.WriteAsync(folder, fileName, write, token),
            cancellationToken);
        if (written is not null)
        {
            _files.Open(written);
        }
    }

    /// <summary>危險類型開啟前一律確認，確認畫面顯示真正的副檔名，不提供「不再詢問」。</summary>
    private async Task<bool> ConfirmDangerousAsync(string fileName)
    {
        ConfirmationResult result = await _confirmations.ConfirmAsync(new ConfirmationRequest(
            _text["DangerousTitle"],
            _text.Format("DangerousMessage", fileName, AttachmentFileNames.ActualExtension(fileName)),
            _text["DangerousOpen"])
        {
            IsDestructive = true,
        });
        return result.Choice == ConfirmationChoice.Primary;
    }

    /// <summary>下載一個部分並寫到磁碟，一路更新附件的狀態與進度。</summary>
    private async Task<string?> DownloadAsync(
        ReadingMessageState state,
        string section,
        Func<Stream, IProgress<ContentDownloadProgress>, CancellationToken, Task<ContentOutcome>> download,
        Func<Func<Stream, CancellationToken, Task>, CancellationToken, Task<string>> write,
        CancellationToken cancellationToken)
    {
        AttachmentState attachment = state.AttachmentFor(section);
        attachment.Download?.Cancel();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        attachment.Download = cancellation;
        attachment.State = ReadingAttachmentState.Downloading;
        attachment.Progress = null;
        RaiseCardChanged(state);

        var reporter = new Progress<ContentDownloadProgress>(value =>
        {
            attachment.Progress = value.EstimatedTotal is > 0 ? Math.Min(100, 100.0 * value.BytesReceived / value.EstimatedTotal.Value) : null;
            RaiseCardChanged(state);
        });

        try
        {
            ContentOutcome outcome = ContentOutcome.Failed;
            string path = await write(
                async (stream, token) => outcome = await download(stream, reporter, token),
                cancellation.Token);
            attachment.State = outcome == ContentOutcome.Completed ? ReadingAttachmentState.Downloaded : ReadingAttachmentState.Failed;
            return outcome == ContentOutcome.Completed ? path : null;
        }
        catch (OperationCanceledException)
        {
            attachment.State = ReadingAttachmentState.NotDownloaded;
            return null;
        }
        catch (IOException)
        {
            attachment.State = ReadingAttachmentState.Failed;
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            attachment.State = ReadingAttachmentState.Failed;
            return null;
        }
        finally
        {
            attachment.Download = null;
            attachment.Progress = null;
            RaiseCardChanged(state);
        }
    }

    private void UpdateBatch()
    {
        IReadOnlyList<ThreadId> selected = _workspace.SelectedThreads;
        BatchCount = selected.Count;
        BatchAccountCount = selected
            .Select(thread => _list.FindThread(thread)?.Account)
            .OfType<AccountId>()
            .Distinct()
            .Count();
        _batchIsSelectAll = _workspace.IsSelectAllSelection;
        OnPropertyChanged(nameof(BatchTitle));
        OnPropertyChanged(nameof(BatchAccountsText));
        OnPropertyChanged(nameof(BatchScopeText));
    }
}
