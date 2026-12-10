using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Search;
using MailDesk.Core.Settings;
using MailDesk.DesignSystem.Theming;
using MailDesk.DesignSystem.Web;
using MailDesk.Desktop.Accounts;
using MailDesk.Desktop.ActivityDetails;
using MailDesk.Desktop.Ai.Proposals;
using MailDesk.Desktop.Ai.Reading;
using MailDesk.Desktop.Ai.Triage;
using MailDesk.Desktop.Compose;
using MailDesk.Desktop.Conversion;
using MailDesk.Desktop.Folders;
using MailDesk.Desktop.Operations;
using MailDesk.Desktop.Reading;
using MailDesk.Desktop.Reminders;
using MailDesk.Desktop.Search;
using MailDesk.Desktop.Snooze;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Ai.Ask;
using MailDesk.Presentation.Ai.Proposals;
using MailDesk.Presentation.Ai.Reading;
using MailDesk.Presentation.Ai.Triage;
using MailDesk.Presentation.Calendar;
using MailDesk.Presentation.CommandPalette;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Contacts;
using MailDesk.Presentation.Drafts;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.LocalArchive;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Outbox;
using MailDesk.Presentation.Preview;
using MailDesk.Presentation.Printing;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Rules;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Shell;
using MailDesk.Presentation.ShortcutHelp;
using MailDesk.Presentation.Startup;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Workspace;
using Microsoft.Extensions.Logging;
using AppearanceMapping = MailDesk.Desktop.Startup.Appearance;

namespace MailDesk.Desktop.Shell;

/// <summary>
/// 主視窗繫結的根物件：把各模組的 ViewModel 與服務集合在一起，並在啟動時把命令、外觀與回饋接起來。
/// </summary>
internal sealed class ShellContext : ObservableObject, IDisposable
{
    private readonly ISettingsStore _settings;
    private readonly ThemeService _theme;
    private readonly ShortcutResolver _resolver;
    private readonly AccountWizardEntry _accountWizard;
    private readonly AccountCommands _accountCommands;
    private readonly ReaderHost _readerHost;
    private readonly LinkConfirmation _links;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ReadingCommandBindings _readingCommands;
    private readonly ReadingPrinting? _printing;
    private readonly IAttachmentPreviews? _previews;
    private readonly StandaloneReaderWindows _readerWindows;
    private readonly ILogger<ShellContext> _logger;
    private readonly CancellationTokenSource _closing = new();
    private readonly TaskWatcher _folderLoad;
    private readonly TaskWatcher _listLoad;
    private readonly TaskWatcher _readingLoad;
    private readonly DispatcherTimer _clock;
    private readonly IDraftService? _drafts;
    private readonly IComposeLauncher? _composeLauncher;
    private WebRegion? _readingRegion;
    private string _statusCounts = string.Empty;
    private bool _disposed;

    // 自動停用的規則以通知列說明；由容器建立、與外殼同生命週期
    private readonly RuleDisabledNotice? _ruleDisabledNotice;

    // 規則的管理介面；以範例資料啟動時沒有
    private readonly IRulesLauncher? _rulesLauncher;

    // AI 提案的清單、自動採用與通知；沒有註冊提案的介面時（例如以範例資料啟動）沒有
    private readonly AiProposalsShell? _aiProposals;

    // AI 管理視窗；以範例資料啟動時沒有
    private readonly IAiSettingsLauncher? _aiSettings;

    // 設定中心；外殼的組合一律登錄它
    private readonly ISettingsCenterLauncher? _settingsCenter;

    public ShellContext(
        StartupOptions options,
        ISettingsStore settings,
        ThemeService theme,
        ShellViewModel shell,
        WorkspaceContext workspace,
        FolderTreeViewModel folders,
        ThreadListViewModel list,
        ReadingViewModel reading,
        AppearanceController appearance,
        ShortcutService shortcuts,
        CommandDispatcher commands,
        ShortcutResolver resolver,
        CommandPaletteViewModel palette,
        ShortcutHelpViewModel shortcutHelp,
        ToastService toasts,
        NotificationBarService notifications,
        StatusBarService status,
        AttentionService attention,
        ConfirmationService confirmations,
        WebRegionEnvironmentOptions webEnvironment,
        AccountWizardEntry accountWizard,
        SyncStatusViewModel sync,
        AccountCommands accountCommands,
        ReaderHost readerHost,
        LinkConfirmation links,
        StandaloneReaderWindows readerWindows,
        MailOperationsShell mailOperations,
        ActivityShell activity,
        FolderManagementShell folderManagement,
        ComposeShell compose,
        SearchShell search,
        ChineseDisplayShell chineseDisplay,
        SnoozeShell snooze,
        ReminderShell reminders,
        ILoggerFactory loggerFactory,
        ILogger<ShellContext> logger,
        IDraftService? drafts = null,
        IComposeLauncher? composeLauncher = null,
        OutboxViewModel? outbox = null,
        ISearchTextNormalizer? searchTextNormalizer = null,
        RuleDisabledNotice? ruleDisabledNotice = null,
        ContactsViewModel? contacts = null,
        IRulesLauncher? rulesLauncher = null,
        AiProposalsShell? aiProposals = null,
        IAiAvailability? ai = null,
        IAiSettingsLauncher? aiSettings = null,
        AskMailboxViewModel? askMailbox = null,
        AiReadingShell? aiReading = null,
        SmartTriageShell? smartTriage = null,
        LocalArchiveCommands? localArchive = null,
        ReadingPrinting? printing = null,
        IAttachmentPreviews? previews = null,
        ISettingsCenterLauncher? settingsCenter = null,
        CalendarViewModel? calendar = null)
    {
        _settingsCenter = settingsCenter;
        Calendar = calendar;
        LocalArchive = localArchive;
        _printing = printing;
        _previews = previews;
        AskMailbox = askMailbox;
        AiReading = aiReading;
        SmartTriage = smartTriage;
        _rulesLauncher = rulesLauncher;
        _aiProposals = aiProposals;
        _aiSettings = aiSettings;
        Ai = ai;
        Outbox = outbox;
        Contacts = contacts;
        _ruleDisabledNotice = ruleDisabledNotice;
        FindQueryValues = searchTextNormalizer is null ? null : text => searchTextNormalizer.QueryValues(text);
        _drafts = drafts;
        _composeLauncher = composeLauncher;
        MailOperations = mailOperations;
        Activity = activity;
        FolderManagement = folderManagement;
        Compose = compose;
        Search = search;
        ChineseDisplay = chineseDisplay;
        Snooze = snooze;
        Reminders = reminders;
        _readerWindows = readerWindows;
        Sync = sync;
        _accountCommands = accountCommands;
        Options = options;
        WebEnvironment = webEnvironment;
        _readerHost = readerHost;
        _links = links;
        _loggerFactory = loggerFactory;
        _readingCommands = new ReadingCommandBindings(reading, ReportLoadFailure);
        _settings = settings;
        _theme = theme;
        _resolver = resolver;
        _accountWizard = accountWizard;
        _logger = logger;
        Shell = shell;
        Workspace = workspace;
        Folders = folders;
        List = list;
        Reading = reading;
        Appearance = appearance;
        Shortcuts = shortcuts;
        Commands = commands;
        Palette = palette;
        ShortcutHelp = shortcutHelp;
        Toasts = toasts;
        Notifications = notifications;
        Status = status;
        Attention = attention;
        Confirmations = confirmations;

        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        _folderLoad = new TaskWatcher(dispatcher, ReportLoadFailure);
        _listLoad = new TaskWatcher(dispatcher, ReportLoadFailure);
        _readingLoad = new TaskWatcher(dispatcher, ReportLoadFailure);

        // 郵件列的時間是相對的（今天顯示時刻、昨天以前顯示日期），每分鐘重算一次才不會停在開啟當下
        _clock = new DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Background, (_, _) => List.RefreshTimes(), dispatcher);
    }

    public StartupOptions Options { get; }

    /// <summary>網頁區的瀏覽器環境。</summary>
    public WebRegionEnvironmentOptions WebEnvironment { get; }

    /// <summary>設定的讀寫；視窗位置也保存在其中。</summary>
    public ISettingsStore Settings => _settings;

    /// <summary>主題服務；網頁區以它取得目前的 CSS 變數。</summary>
    public ThemeService Theme => _theme;

    public ShellViewModel Shell { get; }

    public WorkspaceContext Workspace { get; }

    public FolderTreeViewModel Folders { get; }

    public ThreadListViewModel List { get; }

    public ReadingViewModel Reading { get; }

    public AppearanceController Appearance { get; }

    public ShortcutService Shortcuts { get; }

    public CommandDispatcher Commands { get; }

    public CommandPaletteViewModel Palette { get; }

    public ShortcutHelpViewModel ShortcutHelp { get; }

    public ToastService Toasts { get; }

    public NotificationBarService Notifications { get; }

    public StatusBarService Status { get; }

    public AttentionService Attention { get; }

    public ConfirmationService Confirmations { get; }

    /// <summary>郵件操作的介面：可用性、執行者、選擇器、快速動作、拖放與自動標已讀。</summary>
    public MailOperationsShell MailOperations { get; }

    /// <summary>活動明細、需要處理、狀態列的等待送出與閱讀區的行內通知。</summary>
    public ActivityShell Activity { get; }

    /// <summary>資料夾與標籤管理的介面：作用對象、可用性、執行者、名稱輸入、指定用途與資料夾窗格的右鍵選單。</summary>
    public FolderManagementShell FolderManagement { get; }

    /// <summary>撰寫介面：內嵌的撰寫區與獨立撰寫視窗、撰寫命令的執行者與可用性、開啟撰寫檢視的入口。</summary>
    public ComposeShell Compose { get; }

    /// <summary>搜尋介面：搜尋欄、說明列、已儲存的搜尋、閱讀區的標示與「儲存這個搜尋」。</summary>
    public SearchShell Search { get; }

    /// <summary>台灣繁體顯示的介面：設定中的「閱讀與中文顯示」、帳號覆寫、第一次的詢問與引擎無法使用的說明。</summary>
    public ChineseDisplayShell ChineseDisplay { get; }

    /// <summary>稍後處理的介面：命令的執行者與可用性、時間選擇器與閱讀區的通知。</summary>
    public SnoozeShell Snooze { get; }

    /// <summary>未回覆提醒的介面：命令的執行者與可用性、選擇器、需要處理與閱讀區的通知。</summary>
    public ReminderShell Reminders { get; }

    /// <summary>本機封存、EML 檔與原始郵件的命令；外殼的組合沒有登錄介面時為 <see langword="null"/>。</summary>
    public LocalArchiveCommands? LocalArchive { get; }

    /// <summary>待寄匣；以範例資料啟動、沒有寄送的服務時為 <see langword="null"/>。</summary>
    public OutboxViewModel? Outbox { get; }

    /// <summary>聯絡人；以範例資料啟動、沒有郵件資料庫時為 <see langword="null"/>。</summary>
    public ContactsViewModel? Contacts { get; }

    /// <summary>行事曆；以範例資料啟動、沒有郵件資料庫時為 <see langword="null"/>。</summary>
    public CalendarViewModel? Calendar { get; }

    /// <summary>AI 的可用性（「尚未設定 AI」與「設定 AI」）；容器沒有登錄時為 <see langword="null"/>。</summary>
    public IAiAvailability? Ai { get; }

    /// <summary>「詢問信箱」助手；以範例資料啟動、沒有 AI 閘道與信箱工具時為 <see langword="null"/>。</summary>
    public AskMailboxViewModel? AskMailbox { get; }

    /// <summary>閱讀助手（側邊面板、精簡卡片與翻譯的提示）；以範例資料啟動時為 <see langword="null"/>。</summary>
    public AiReadingShell? AiReading { get; }

    /// <summary>智慧整理（清單列的重點、閱讀區的卡片與每日簡報）；以範例資料啟動或沒有註冊時為 <see langword="null"/>。</summary>
    public SmartTriageShell? SmartTriage { get; }

    /// <summary>
    /// 信內尋找由尋找列的文字產生查詢的值：原文，簡繁通用開啟時再加上正規化值；沒有簡繁通用（例如以範例資料啟動）時為
    /// <see langword="null"/>，只尋找原文。
    /// </summary>
    public Func<string, IReadOnlyList<string>>? FindQueryValues { get; }

    /// <summary>
    /// 命令的可用性可能已經改變（選取、檢視、最近的內容區域、復原堆疊、帳號），命令列與標頭的按鈕要重新取得；
    /// 一律在介面執行緒上引發。
    /// </summary>
    public event EventHandler? CommandAvailabilityChanged;

    /// <summary>所有帳號的同步狀態；資料夾窗格的帳號節點與狀態列的摘要都取自它。</summary>
    public SyncStatusViewModel Sync { get; }

    public ShortcutResolver Resolver => _resolver;

    /// <summary>目前檢視的名稱：導覽中所在的項目，搜尋結果則是搜尋文字；顯示待寄匣、聯絡人或助手時是它們的名稱。</summary>
    public string ViewTitle => !Workspace.IsListReplaced && Workspace.CurrentView.IsSearch
        ? ShellStrings.Table.Format("SearchResultsTitle", Workspace.CurrentView.SearchText)
        : LocationName;

    /// <summary>搜尋的範圍：目前所在的位置，與是否已經在搜尋結果中無關。</summary>
    public string LocationName => (Workspace.IsOutboxShown ? Outbox?.Title
        : Workspace.IsContactsShown ? Contacts?.Title
        : Workspace.IsAssistantShown ? AskMailbox?.Title
        : Workspace.IsCalendarShown ? Calendar?.Title
        : CurrentItemName())
        ?? ShellStrings.Table["WorkspaceMail"];

    public string SearchText => Workspace.CurrentView.SearchText;

    /// <summary>多選時郵件列固定顯示勾選方塊。</summary>
    public bool IsMultiSelect => Workspace.SelectionCount > 1;

    /// <summary>狀態列右側：目前檢視已載入的項目數與選取數。</summary>
    public string StatusCounts
    {
        get => _statusCounts;
        private set => SetProperty(ref _statusCounts, value);
    }

    public CancellationToken Closing => _closing.Token;

    /// <summary>
    /// 第一次載入帳號與資料夾；<see cref="Start"/> 之前是已完成的工作。啟動路由在它完成（成功或失敗）之後才處理排隊的要求。
    /// </summary>
    public Task InitialLoad { get; private set; } = Task.CompletedTask;

    /// <summary>綁定命令、接上外觀與回饋，並開始載入。只呼叫一次。</summary>
    public void Start()
    {
        Shell.BindCommands(Commands.Registry);
        Appearance.BindCommands(Commands.Registry);
        WorkspaceCommandBindings.Bind(Commands.Registry, Workspace, Shell);
        Palette.BindCommand();
        ShortcutHelp.BindCommand();
        SettingsCenterCommands.Bind(Commands.Registry, _settingsCenter);
        _accountWizard.Bind(Commands.Registry);
        _accountCommands.Bind(Commands.Registry);
        ContactsCommands.Bind(Commands.Registry, Contacts, ShowUnavailableReason);
        CalendarCommands.Bind(Commands.Registry, Calendar, ShowUnavailableReason);
        RulesCommands.Bind(Commands.Registry, _rulesLauncher, () => Workspace.CurrentView.Account, ShowUnavailableReason);
        AiProposalCommands.Bind(Commands.Registry, _aiProposals, ShowUnavailableReason);
        _aiProposals?.Start();
        AiCommands.Bind(Commands.Registry, _aiSettings, ShowUnavailableReason);
        AiReadingAssistantCommands.Bind(Commands.Registry, AiReading is { } reading ? reading.Panel.Toggle : null, ShowUnavailableReason);
        SmartTriageCommands.Bind(Commands.Registry, SmartTriage is { } triage ? triage.OpenBriefing : null, ShowUnavailableReason);
        if (Ai is not null)
        {
            // 使用者在 AI 設定中設定或移除預設模型：需要 AI 的命令的可用性跟著改變
            Ai.Changed += (_, _) => RaiseCommandAvailabilityChanged();
        }
        AskMailboxCommands.Bind(Commands.Registry, AskMailbox, ShowUnavailableReason);
        AskMailbox?.Activate();
        Sync.CommandRequested += (_, commandId) => Execute(commandId);
        _readingCommands.Bind(Commands.Registry);
        ReadingPrinting.Bind(Commands.Registry, Reading, _printing, ShowUnavailableReason, ReportLoadFailure);
        _readingCommands.OpenInNewWindow = thread => _readerWindows.Open(thread);
        Reading.OpenThread = thread => _readerWindows.Open(thread);
        Reading.OpenFullContent = (thread, message) => _readerWindows.Open(thread, message);
        AttachReadingCards();
        _folderLoad.Watch(MailOperations.StartAsync(Commands.Registry, Closing));

        // 復原依工作區分派：行事曆顯示中時復原行事曆，否則是上一行綁定的郵件的復原
        CalendarCommands.BindUndo(Commands.Registry, Calendar);
        MailOperations.Availability.Changed += (_, _) => RaiseCommandAvailabilityChanged();
        MailOperations.Facts.Changed += (_, _) => RaiseCommandAvailabilityChanged();
        FolderManagement.Start(Commands.Registry);
        FolderManagement.Status.Changed += (_, _) => RaiseCommandAvailabilityChanged();
        FolderManagement.Targets.Changed += (_, _) => RaiseCommandAvailabilityChanged();
        Compose.Start(Commands, Shortcuts, _resolver);
        Compose.Commands.Changed += (_, _) => RaiseCommandAvailabilityChanged();
        _folderLoad.Watch(Search.StartAsync(Commands.Registry, Closing));
        _folderLoad.Watch(ChineseDisplay.StartAsync(Closing));
        Snooze.Start(Commands.Registry, MailOperations.Bindings);
        Snooze.Changed += (_, _) => RaiseCommandAvailabilityChanged();
        Reminders.Start(Commands.Registry);
        Reminders.Changed += (_, _) => RaiseCommandAvailabilityChanged();
        if (LocalArchive is not null)
        {
            _folderLoad.Watch(LocalArchive.StartAsync(Commands.Registry, Closing));
            LocalArchive.Changed += (_, _) => RaiseCommandAvailabilityChanged();
        }

        Workspace.Focus.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FocusRegions.LastContentRegion))
            {
                RaiseCommandAvailabilityChanged();
            }
        };

        VerifyCommandsAreComplete();
        LogIgnoredShortcuts();

        Shell.TextScale = Appearance.TextScale;
        Appearance.Changed += (_, _) =>
        {
            _theme.Apply(AppearanceMapping.ToSettings(Appearance.Preferences, Appearance.ThemeOverride));
            Shell.TextScale = Appearance.TextScale;
        };

        UpdateIdleText();
        Folders.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FolderTreeViewModel.HasAccounts))
            {
                UpdateIdleText();
            }
        };
        Workspace.ViewChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(ViewTitle));
            OnPropertyChanged(nameof(LocationName));
            OnPropertyChanged(nameof(SearchText));
            WatchCurrentLoads();
            RaiseCommandAvailabilityChanged();
        };
        Workspace.SelectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(IsMultiSelect));
            UpdateStatusCounts();
            _readingLoad.Watch(Reading.CurrentLoad);
            RaiseCommandAvailabilityChanged();
        };
        List.Rows.CollectionChanged += (_, _) => UpdateStatusCounts();
        UpdateStatusCounts();

        // 待寄匣、聯絡人或助手取代清單與閱讀區：位置的名稱與討論串命令的作用對象跟著改變
        Workspace.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(WorkspaceContext.IsOutboxShown) or nameof(WorkspaceContext.IsContactsShown) or nameof(WorkspaceContext.IsAssistantShown)
                or nameof(WorkspaceContext.IsCalendarShown))
            {
                OnPropertyChanged(nameof(ViewTitle));
                OnPropertyChanged(nameof(LocationName));
                RaiseCommandAvailabilityChanged();
            }
        };

        ReportSettingsRecovery();

        InitialLoad = Folders.ActivateAsync(Closing);
        _folderLoad.Watch(InitialLoad);
        _ = Activity.StartAsync(Closing);
        if (Outbox is not null)
        {
            _folderLoad.Watch(Outbox.ActivateAsync(Closing));
        }

        if (Contacts is not null)
        {
            _folderLoad.Watch(Contacts.ActivateAsync(Closing));
        }

        if (Calendar is not null)
        {
            _folderLoad.Watch(Calendar.ActivateAsync(Closing));
        }

        _listLoad.Watch(List.ActivateAsync(Closing));
        _clock.Start();
    }

    /// <summary>狀態列沒有活動時的文字：範例資料、沒有帳號，或已有帳號（同步的狀態接上之前只表示就緒）。</summary>
    private void UpdateIdleText() =>
        Status.IdleText = ShellStrings.Table[Options.SampleData ? "StatusSampleData" : Folders.HasAccounts ? "StatusReady" : "StatusNoAccounts"];

    /// <summary>
    /// 把一個網頁區變成閱讀窗格的閱讀頁。每個承載閱讀內容的網頁區一個，網頁區卸載時處置傳回的物件。
    /// </summary>
    public ReadingPaneHost CreateReadingPane(WebRegion region)
    {
        _readingRegion = region;
        return new(Reading, _readerHost, region, _links, ReadingStrings.Get, _loggerFactory.CreateLogger<ReadingPaneHost>());
    }

    /// <summary>
    /// 閱讀窗格卡片上的動作：逐封命令經由命令系統執行，可用性隨命令的可用性更新；草稿卡片的繼續編輯與捨棄，
    /// 以及當機後啟動時列出上次沒有正常關閉的草稿（以範例資料啟動時沒有草稿服務，兩者都不接上）。
    /// </summary>
    private void AttachReadingCards()
    {
        Reading.MessageCommands = new ReadingMessageCommands(Commands, Workspace, () => Shortcuts.Keymap, ShowUnavailableReason, () => _readingRegion);
        Reading.AttachmentPreviews = _previews;
        CommandAvailabilityChanged += (_, _) => Reading.RefreshCardActions();
        if (_drafts is null)
        {
            return;
        }

        Reading.DraftActions = new DraftActions(_drafts, _composeLauncher, Toasts, ReportLoadFailure);
        _readingLoad.Watch(new DraftRecoveryNotice(_drafts, _composeLauncher, Notifications, ReportLoadFailure).CheckAsync(Closing));
    }

    /// <summary>執行命令；不可用時以浮動訊息說明原因。</summary>
    public void Execute(string commandId)
    {
        CommandAvailability result = Commands.Execute(commandId);
        if (!result.IsAvailable)
        {
            ShowUnavailableReason(result.Reason);
        }
    }

    /// <summary>
    /// 閱讀頁右鍵選單的「AI 助手」：與命令 <c>ai.assistant.toggle</c> 相同的可用性（尚未設定 AI 時說明原因並附上「設定 AI」）；
    /// 可用時開啟助手，有選取的文字時以它為範圍。
    /// </summary>
    public void OpenAssistantWithSelection(string? selection)
    {
        CommandAvailability availability = Commands.GetAvailability(CommandIds.AiAssistantToggle);
        if (!availability.IsAvailable || AiReading is not { } reading)
        {
            ShowUnavailableReason(availability.Reason ?? AiStrings.Get("NotConfigured"));
            return;
        }

        reading.Panel.OpenWithSelection(selection);
    }

    /// <summary>以短暫通知說明命令不可用的原因；原因是「尚未設定 AI」時附上「設定 AI」。</summary>
    public void ShowUnavailableReason(string reason) => Toasts.Show(new Toast(reason, Ai?.SetUpActionFor(reason)));

    private void RaiseCommandAvailabilityChanged() => CommandAvailabilityChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>清單接近底部時向後延伸一頁。</summary>
    public void LoadMore() => _listLoad.Watch(List.LoadMoreAsync(Closing));

    /// <summary>清單自己載入更多之後，讓失敗同樣被觀察到。</summary>
    public void WatchCurrentLoads()
    {
        _folderLoad.Watch(Folders.CurrentLoad);
        _listLoad.Watch(List.CurrentLoad);
        _readingLoad.Watch(Reading.CurrentLoad);
    }

    /// <summary>
    /// 停止所有進行中的載入。視窗關閉時呼叫，相依注入容器結束時會再呼叫一次，因此只作用一次；
    /// 各 ViewModel 由容器建立，也由容器處置，這裡不重複處置。
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _ruleDisabledNotice?.Dispose();

        // 主視窗關閉時一併關閉獨立閱讀視窗；否則程式會只剩它們而繼續執行與同步
        _readerWindows.CloseAll();
        _clock.Stop();
        _closing.Cancel();
        _closing.Dispose();
    }

    /// <summary>
    /// 每個命令都要有執行者，或是會自行說明不可用原因的郵件操作。偵錯建置直接失敗，
    /// 讓缺漏在開發與端對端測試中就暴露出來。
    /// </summary>
    private void VerifyCommandsAreComplete()
    {
        IReadOnlyList<CommandDefinition> incomplete = Commands.Registry.FindIncompleteCommands();
        if (incomplete.Count == 0)
        {
            return;
        }

        string ids = string.Join(", ", incomplete.Select(definition => definition.Id));
#if DEBUG
        throw new InvalidOperationException($"These commands have no executor: {ids}.");
#else
        ShellLog.IncompleteCommands(_logger, ids);
#endif
    }

    private void LogIgnoredShortcuts()
    {
        foreach (IgnoredCustomBinding ignored in Shortcuts.IgnoredBindings)
        {
            ShellLog.IgnoredShortcut(_logger, ignored.Shortcut, ignored.CommandId, ignored.Reason);
        }
    }

    private void UpdateStatusCounts() => StatusCounts = Workspace.SelectionCount > 0
        ? ShellStrings.Table.Format("StatusCountsSelected", List.Rows.Count, Workspace.SelectionCount)
        : ShellStrings.Table.Format("StatusCounts", List.Rows.Count);

    private void ReportSettingsRecovery()
    {
        if (_settings.Recovery is not { } recovery)
        {
            return;
        }

        string key = recovery.Reason == SettingsRecoveryReason.NewerVersion
            ? "SettingsRecoveryNewerVersion"
            : "SettingsRecoveryUnreadable";
        Notifications.Publish(new Notification(
            "settings.recovery",
            NotificationSeverity.Warning,
            ShellStrings.Table["SettingsRecoveryTitle"],
            ShellStrings.Table.Format(key, recovery.BackupPath)));
    }

    private void ReportLoadFailure(Exception exception)
    {
        ShellLog.LoadFailed(_logger, exception);
        Notifications.Publish(new Notification(
            "mail.loadFailed",
            NotificationSeverity.Error,
            ShellStrings.Table["LoadFailedTitle"],
            ShellStrings.Table["LoadFailedMessage"])
        {
            Actions =
            [
                new FeedbackAction(
                    ShellStrings.Table["Retry"],
                    () => List.ActivateAsync(Closing),
                    failure => ShellLog.RetryFailed(_logger, failure)),
            ],
        });
    }

    private string? CurrentItemName()
    {
        foreach (CrossAccountItemViewModel item in Folders.CrossAccountItems)
        {
            if (item.IsCurrent)
            {
                return item.Name;
            }
        }

        return Folders.Accounts.SelectMany(account => Flatten(account.Folders)).FirstOrDefault(node => node.IsCurrent)?.Name;
    }

    private static IEnumerable<FolderNodeViewModel> Flatten(IEnumerable<FolderNodeViewModel> nodes) =>
        nodes.SelectMany(node => Flatten(node.Children).Prepend(node));
}
