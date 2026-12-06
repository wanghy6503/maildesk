using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Conversion;

/// <summary>全域模式的一個選項。</summary>
/// <param name="Mode">模式。</param>
/// <param name="Name">名稱，例如「台灣字形」。</param>
/// <param name="Description">一句說明與例子。</param>
public sealed record ConversionModeOption(ChineseConversionMode Mode, string Name, string Description)
{
    /// <summary>名稱；選擇器項目的輔助介面名稱取自它，所以不能是紀錄型別預設的欄位列舉。</summary>
    public override string ToString() => Name;
}

/// <summary>帳號覆寫的一個選項。</summary>
/// <param name="Mode">覆寫的模式；沿用全域為 <see langword="null"/>。</param>
/// <param name="Name">選單上的文字；沿用全域時附上目前的全域模式。</param>
/// <param name="IsCurrent">是這個帳號目前的設定。</param>
public sealed record AccountConversionChoice(ChineseConversionMode? Mode, string Name, bool IsCurrent);

/// <summary>
/// 設定中的「閱讀與中文顯示」：全域模式、保護詞清單（新增、刪除、搜尋）、轉換引擎的狀態與重試，以及帳號覆寫的選項。
/// 每一項變更立即經由 <see cref="IDisplayConversion"/> 保存並通知清單、閱讀區與搜尋；其他地方改變設定或引擎的狀態時，
/// 這裡在介面執行緒上跟著更新。除了建構式，所有成員只能在介面執行緒上使用。
/// </summary>
/// <remarks>
/// 保存設定檔失敗時，設定的例外交給呼叫端（與外觀設定相同），快照與這裡顯示的內容維持原狀。
/// 這個物件不會載入轉換引擎：只讀取引擎的狀態，只有使用者按下重試才會要求重新載入。
/// </remarks>
public sealed class ChineseDisplaySettingsViewModel : ObservableObject, IDisposable
{
    private static readonly ChineseConversionMode[] Modes =
        [ChineseConversionMode.Off, ChineseConversionMode.TaiwanCharacters, ChineseConversionMode.TaiwanPhrases];

    private readonly IDisplayConversion _display;
    private readonly IChineseConverter _converter;
    private readonly SynchronizationContext _uiContext;
    private DisplayConversionSnapshot _snapshot;
    private ChineseConverterStatus _engine;
    private IReadOnlyList<string> _visibleTerms = [];
    private string _searchText = string.Empty;
    private string _newTerm = string.Empty;
    private string? _termMessage;
    private bool _disposed;

    /// <param name="display">台灣繁體顯示的設定服務。</param>
    /// <param name="converter">轉換引擎；只讀取狀態與重試。</param>
    /// <param name="uiContext">介面執行緒的同步內容；設定與引擎的變更通知轉到這裡處理。</param>
    /// <param name="canOverrideAccounts">有郵件資料庫、可以保存帳號覆寫（以範例資料執行時為 <see langword="false"/>）。</param>
    public ChineseDisplaySettingsViewModel(IDisplayConversion display, IChineseConverter converter, SynchronizationContext uiContext, bool canOverrideAccounts)
    {
        ArgumentNullException.ThrowIfNull(display);
        ArgumentNullException.ThrowIfNull(converter);
        ArgumentNullException.ThrowIfNull(uiContext);
        _display = display;
        _converter = converter;
        _uiContext = uiContext;
        CanOverrideAccounts = canOverrideAccounts;
        _snapshot = display.Current;
        _engine = converter.Status;
        ModeOptions = [.. Modes.Select(mode => new ConversionModeOption(mode, ChineseDisplayStrings.ModeName(mode), ChineseDisplayStrings.ModeDescription(mode)))];
        AddTermCommand = new RelayCommand(() => AddTerm(), () => NewTerm.Trim().Length > 0);
        RemoveTermCommand = new RelayCommand<string>(term =>
        {
            if (term is not null)
            {
                RemoveTerm(term);
            }
        });
        RetryCommand = new AsyncRelayCommand(RetryAsync, () => _engine.State == ChineseConverterState.Unavailable);
        _visibleTerms = Filter();
        display.Changed += OnDisplayChanged;
        converter.StatusChanged += OnEngineChanged;
    }

    /// <summary>全域模式的選項，依「不轉換、台灣字形、台灣字形與常用詞彙」的順序。</summary>
    public IReadOnlyList<ConversionModeOption> ModeOptions { get; }

    /// <summary>目前的全域模式；設定時立即保存（與目前相同時不做任何事）。</summary>
    /// <exception cref="ArgumentNullException">設定為 <see langword="null"/>。</exception>
    public ConversionModeOption SelectedMode
    {
        get => OptionFor(_snapshot.GlobalMode);
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Mode != _snapshot.GlobalMode)
            {
                _display.SetGlobalMode(value.Mode);
                Refresh();
            }
        }
    }

    /// <summary>全部的保護詞，依加入的順序。</summary>
    public IReadOnlyList<string> Terms => _snapshot.Settings.ProtectedTerms;

    /// <summary>符合 <see cref="SearchText"/> 的保護詞（不分大小寫的部分比對）；搜尋文字是空白時是全部。</summary>
    public IReadOnlyList<string> VisibleTerms
    {
        get => _visibleTerms;
        private set => SetProperty(ref _visibleTerms, value);
    }

    /// <summary>搜尋保護詞的文字；前後的空白不算。</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                VisibleTerms = Filter();
                OnPropertyChanged(nameof(TermsEmptyText));
            }
        }
    }

    /// <summary>要新增的保護詞（輸入中的文字）。</summary>
    public string NewTerm
    {
        get => _newTerm;
        set
        {
            if (SetProperty(ref _newTerm, value ?? string.Empty))
            {
                TermMessage = null;
                AddTermCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>新增保護詞的就地說明（例如已在清單中）；沒有時為 <see langword="null"/>。</summary>
    public string? TermMessage
    {
        get => _termMessage;
        private set => SetProperty(ref _termMessage, value);
    }

    /// <summary>保護詞的數量，例如「3 個保護詞」；沒有時說明沒有保護詞。</summary>
    public string TermsSummary => Terms.Count == 0
        ? ChineseDisplayStrings.Get("Terms.None")
        : ChineseDisplayStrings.Table.Format("Terms.Count", Terms.Count);

    /// <summary>清單是空的時的說明：還沒有保護詞，或沒有符合搜尋的；清單有內容時為 <see langword="null"/>。</summary>
    public string? TermsEmptyText => VisibleTerms.Count > 0 ? null
        : Terms.Count == 0 ? ChineseDisplayStrings.Get("Terms.Empty")
        : ChineseDisplayStrings.Table.Format("Terms.NoMatch", SearchText.Trim());

    /// <summary>新增 <see cref="NewTerm"/>；只在去掉前後空白之後不是空白時可以執行。</summary>
    public IRelayCommand AddTermCommand { get; }

    /// <summary>刪除參數指定的保護詞。</summary>
    public IRelayCommand<string> RemoveTermCommand { get; }

    /// <summary>引擎無法使用時重新載入；其他狀態或重試進行中時不能執行。</summary>
    public IAsyncRelayCommand RetryCommand { get; }

    /// <summary>引擎的狀態：尚未載入、可以使用，或無法使用與原因的類型；知道版本時附上引擎與字典的版本。</summary>
    public string EngineStatusText
    {
        get
        {
            string state = _engine.State switch
            {
                ChineseConverterState.Available => ChineseDisplayStrings.Get("Engine.Available"),
                ChineseConverterState.Unavailable => ChineseDisplayStrings.Table.Format("Engine.Unavailable", ChineseDisplayStrings.FailureName(_engine.Failure)),
                _ => ChineseDisplayStrings.Get("Engine.NotLoaded"),
            };
            return _engine is { EngineVersion: { } engine, DictionaryVersion: { } dictionary }
                ? ChineseDisplayStrings.Table.Format("Engine.WithVersions", state, engine, dictionary)
                : state;
        }
    }

    /// <summary>
    /// 引擎無法使用時引擎自己的錯誤訊息（診斷資訊，只顯示在設定頁）；沒有時為 <see langword="null"/>。
    /// 訊息可能含檔案的完整路徑，不得寫入日誌。
    /// </summary>
    public string? EngineDiagnostics => _engine.State == ChineseConverterState.Unavailable ? _engine.EngineMessage : null;

    /// <summary>引擎無法使用、可以重試。</summary>
    public bool IsEngineUnavailable => _engine.State == ChineseConverterState.Unavailable;

    /// <summary>可以保存帳號覆寫；為 <see langword="false"/> 時不要提供帳號覆寫的選項。</summary>
    public bool CanOverrideAccounts { get; }

    /// <summary>
    /// 新增 <see cref="NewTerm"/>（去掉前後空白）。已在清單中時不加入並以 <see cref="TermMessage"/> 說明；
    /// 加入之後清空輸入。
    /// </summary>
    /// <returns>實際加入時為 <see langword="true"/>。</returns>
    public bool AddTerm()
    {
        string term = NewTerm.Trim();
        if (term.Length == 0)
        {
            return false;
        }

        if (Terms.Contains(term, StringComparer.Ordinal))
        {
            TermMessage = ChineseDisplayStrings.Table.Format("Terms.Duplicate", term);
            return false;
        }

        _display.SetProtectedTerms([.. Terms, term]);
        NewTerm = string.Empty;
        Refresh();
        return true;
    }

    /// <summary>刪除一個保護詞；不在清單中時不做任何事。</summary>
    public void RemoveTerm(string term)
    {
        ArgumentNullException.ThrowIfNull(term);
        if (Terms.Contains(term, StringComparer.Ordinal))
        {
            _display.SetProtectedTerms(Terms.Where(existing => !string.Equals(existing, term, StringComparison.Ordinal)));
            Refresh();
        }
    }

    /// <summary>要求引擎重新載入並等待結果；狀態由引擎的變更通知更新。</summary>
    public async Task RetryAsync(CancellationToken cancellationToken)
    {
        await _converter.RetryAsync(cancellationToken);
        Refresh();
    }

    /// <summary>帳號覆寫的選項：「沿用全域設定」與三個模式，標出這個帳號目前的設定。</summary>
    public IReadOnlyList<AccountConversionChoice> AccountChoices(AccountId account)
    {
        DisplayConversionSnapshot snapshot = _display.Current;
        ChineseConversionMode? current = snapshot.AccountModes.TryGetValue(account, out ChineseConversionMode mode) ? mode : null;
        return
        [
            new AccountConversionChoice(null, ChineseDisplayStrings.Table.Format("Account.Inherit", ChineseDisplayStrings.ModeName(snapshot.GlobalMode)), current is null),
            .. Modes.Select(choice => new AccountConversionChoice(choice, ChineseDisplayStrings.ModeName(choice), current == choice)),
        ];
    }

    /// <summary>保存帳號覆寫；<see langword="null"/> 表示沿用全域。</summary>
    /// <exception cref="InvalidOperationException"><see cref="CanOverrideAccounts"/> 是 <see langword="false"/>。</exception>
    public Task SetAccountModeAsync(AccountId account, ChineseConversionMode? mode, CancellationToken cancellationToken)
    {
        if (!CanOverrideAccounts)
        {
            throw new InvalidOperationException("Account overrides need the mail database.");
        }

        return _display.SetAccountModeAsync(account, mode, cancellationToken);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _display.Changed -= OnDisplayChanged;
        _converter.StatusChanged -= OnEngineChanged;
    }

    private ConversionModeOption OptionFor(ChineseConversionMode mode) => ModeOptions.First(option => option.Mode == mode);

    private string[] Filter()
    {
        string search = _searchText.Trim();
        return search.Length == 0
            ? [.. Terms]
            : [.. Terms.Where(term => term.Contains(search, StringComparison.OrdinalIgnoreCase))];
    }

    private void OnDisplayChanged(object? sender, DisplayConversionChangedEventArgs e) => _uiContext.Post(_ => Refresh(), null);

    private void OnEngineChanged(object? sender, EventArgs e) => _uiContext.Post(_ => Refresh(), null);

    /// <summary>以目前的設定與引擎狀態更新所有顯示的內容；沒有改變的部分不引發通知。</summary>
    private void Refresh()
    {
        if (_disposed)
        {
            return;
        }

        DisplayConversionSnapshot snapshot = _display.Current;
        ChineseConverterStatus engine = _converter.Status;
        if (!ReferenceEquals(snapshot, _snapshot))
        {
            DisplayConversionSnapshot previous = _snapshot;
            _snapshot = snapshot;
            if (previous.GlobalMode != snapshot.GlobalMode)
            {
                OnPropertyChanged(nameof(SelectedMode));
            }

            if (!previous.Settings.ProtectedTerms.SequenceEqual(snapshot.Settings.ProtectedTerms, StringComparer.Ordinal))
            {
                OnPropertyChanged(nameof(Terms));
                OnPropertyChanged(nameof(TermsSummary));
                VisibleTerms = Filter();
                OnPropertyChanged(nameof(TermsEmptyText));
            }
        }

        if (!ReferenceEquals(engine, _engine))
        {
            _engine = engine;
            OnPropertyChanged(nameof(EngineStatusText));
            OnPropertyChanged(nameof(EngineDiagnostics));
            OnPropertyChanged(nameof(IsEngineUnavailable));
            RetryCommand.NotifyCanExecuteChanged();
        }
    }
}
