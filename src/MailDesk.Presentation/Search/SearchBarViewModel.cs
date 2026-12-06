using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Search;

/// <summary>
/// 標題列的搜尋欄：範圍 chip、篩選與條件 chip、輸入的文字、建議，以及送出與移除。
/// 搜尋只在送出（Enter）或採用會執行的建議時執行，不邊打邊搜尋；輸入法組字期間不送出也不更新建議。
/// </summary>
/// <remarks>
/// <para>
/// 範圍是開始搜尋時所在的位置。還沒有搜尋時移除範圍的 chip 只改變接下來的搜尋要用的範圍，不切換清單；
/// 已在搜尋結果中時，移除 chip 或送出新的文字只更換搜尋，不在返回堆疊加入紀錄。
/// </para>
/// <para>
/// 執行之後，語法樹最上層 AND 中的條件詞項（欄位、位置、狀態、時間、大小、帳號、附件）顯示為可以移除的 chip，
/// 其餘部分（文字詞項，以及含有 OR 或否定的群組）保持為搜尋欄中的文字。再次送出時，搜尋的是 chip 的條件 AND 搜尋欄的文字。
/// </para>
/// <para>
/// 搜尋欄也可以放一個還沒執行的查詢（<see cref="ShowPending"/>，例如以描述搜尋轉換的結果）：條件同樣是 chip、其餘是文字，
/// 但移除 chip 與範圍只改變搜尋欄，不執行搜尋；按 Enter 才執行，檢視改變或捨棄時恢復為目前檢視的內容。
/// </para>
/// <para>所有成員都必須在介面執行緒上呼叫；導覽的變動通知經由建構時指定的同步內容轉到介面執行緒。</para>
/// </remarks>
public sealed class SearchBarViewModel : ObservableObject, IDisposable
{
    private readonly WorkspaceContext _workspace;
    private readonly IMailboxDirectory _directory;
    private readonly ThreadListViewModel _list;
    private readonly SearchSuggestionEngine _engine;
    private readonly IRecentSearchStore? _recents;
    private readonly SynchronizationContext _ui;
    private readonly Action<Exception> _onFailure;
    private MailboxDirectory? _snapshot;
    private MailboxView _scope;
    private SearchNode? _query;
    private IReadOnlyList<SearchConditionToken> _tokens = [];
    private string _text = string.Empty;
    private bool _isComposing;
    private bool _suggestionsPending;
    private IReadOnlyList<SearchChip> _scopeChips = [];
    private IReadOnlyList<SearchChip> _conditionChips = [];
    private IReadOnlyList<SearchSuggestion> _suggestions = [];
    private IReadOnlyList<SearchCorrection> _corrections = [];
    private MailboxView? _correctionsView;
    private IReadOnlyList<string> _highlightTerms = [];
    private string? _pendingNote;
    private CancellationTokenSource? _suggestionCancellation;
    private long _suggestionGeneration;

    /// <param name="workspace">工作脈絡：目前的檢視與搜尋的進入、更換與離開。</param>
    /// <param name="directory">帳號與資料夾的讀取介面；範圍 chip 的名稱與資料夾的建議取自它。</param>
    /// <param name="list">清單；無效的條件以它目前世代的搜尋狀態標示。</param>
    /// <param name="engine">建議的來源。</param>
    /// <param name="recents">最近的搜尋；沒有時（範例資料）不記錄。</param>
    /// <param name="uiContext">導覽的變動通知要轉送到的同步內容，通常是介面執行緒的同步內容。</param>
    /// <param name="onFailure">背景工作（讀取導覽、記錄最近的搜尋、讀取建議）非預期的失敗。</param>
    public SearchBarViewModel(
        WorkspaceContext workspace,
        IMailboxDirectory directory,
        ThreadListViewModel list,
        SearchSuggestionEngine engine,
        IRecentSearchStore? recents,
        SynchronizationContext uiContext,
        Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(uiContext);
        ArgumentNullException.ThrowIfNull(onFailure);
        _workspace = workspace;
        _directory = directory;
        _list = list;
        _engine = engine;
        _recents = recents;
        _ui = uiContext;
        _onFailure = onFailure;
        _scope = SearchScopes.Of(workspace.CurrentView);
        _workspace.ViewChanged += OnViewChanged;
        _directory.Changed += OnDirectoryChanged;
        _list.PropertyChanged += OnListChanged;
        Synchronize();
    }

    /// <summary>
    /// 搜尋欄中輸入的文字（不含 chip 的條件）。由搜尋欄在組字以外的每次改變時設定，每次設定都更新建議；
    /// 檢視改變時改為新檢視的文字。
    /// </summary>
    public string Text
    {
        get => _text;
        set
        {
            if (SetProperty(ref _text, value ?? string.Empty))
            {
                RefreshSuggestions();
            }
        }
    }

    /// <summary>輸入法正在組字；期間送出不做任何事、建議不更新，組字結束時才以最終的文字更新。</summary>
    public bool IsComposing
    {
        get => _isComposing;
        set
        {
            if (SetProperty(ref _isComposing, value) && !value && _suggestionsPending)
            {
                RefreshSuggestions();
            }
        }
    }

    /// <summary>接下來的搜尋要用的範圍（檢視描述去掉搜尋文字）；搜尋結果中是目前搜尋的範圍。</summary>
    public MailboxView Scope => _scope;

    /// <summary>範圍的 chip：位置、帳號、包含垃圾桶與垃圾郵件。</summary>
    public IReadOnlyList<SearchChip> ScopeChips
    {
        get => _scopeChips;
        private set => SetProperty(ref _scopeChips, value);
    }

    /// <summary>篩選與條件的 chip，依顯示順序；條件只在搜尋結果中出現。</summary>
    public IReadOnlyList<SearchChip> ConditionChips
    {
        get => _conditionChips;
        private set => SetProperty(ref _conditionChips, value);
    }

    /// <summary>目前的建議，最多 <see cref="SearchSuggestionEngine.MaxSuggestions"/> 項；只有最近一次要求的結果會出現在這裡。</summary>
    public IReadOnlyList<SearchSuggestion> Suggestions
    {
        get => _suggestions;
        private set => SetProperty(ref _suggestions, value);
    }

    /// <summary>目前的搜尋送出時，解析器對搜尋欄的文字做的修正；不是由搜尋欄送出的搜尋（例如已儲存的搜尋）是空的。</summary>
    public IReadOnlyList<SearchCorrection> Corrections
    {
        get => _corrections;
        private set => SetProperty(ref _corrections, value);
    }

    /// <summary>
    /// 目前搜尋要在清單列與閱讀區標示的文字：沒有在否定之下的文字、主旨與內文詞項的值，不重複；不是搜尋結果時是空的。
    /// </summary>
    public IReadOnlyList<string> HighlightTerms
    {
        get => _highlightTerms;
        private set => SetProperty(ref _highlightTerms, value);
    }

    /// <summary>
    /// 搜尋欄中的條件與文字是還沒執行的查詢時，說明它的文字（說明列顯示）；其他時候為 <see langword="null"/>。
    /// 送出、捨棄或檢視改變時清除。
    /// </summary>
    public string? PendingNote
    {
        get => _pendingNote;
        private set
        {
            if (SetProperty(ref _pendingNote, value))
            {
                OnPropertyChanged(nameof(HasPendingQuery));
            }
        }
    }

    /// <summary>搜尋欄中有還沒執行的查詢（<see cref="ShowPending"/>）。</summary>
    public bool HasPendingQuery => PendingNote is not null;

    /// <summary>導覽的快照；還沒讀到時為 <see langword="null"/>。</summary>
    public MailboxDirectory? Directory => _snapshot;

    /// <summary>最近一次要求的建議；供呼叫端等待。</summary>
    public Task CurrentSuggestions { get; private set; } = Task.CompletedTask;

    /// <summary>讀取導覽的快照；之後導覽改變時自動更新 chip 的名稱。</summary>
    public async Task ActivateAsync(CancellationToken cancellationToken)
    {
        _snapshot = await _directory.GetAsync(cancellationToken);
        Synchronize();
    }

    /// <summary>搜尋欄取得焦點：以目前的文字要求建議（空白時是最近的搜尋與運算子提示）。</summary>
    public void RequestSuggestions() => RefreshSuggestions();

    /// <summary>關閉建議並取消進行中的讀取。</summary>
    public void DismissSuggestions()
    {
        CancelSuggestions();
        Suggestions = [];
    }

    /// <summary>
    /// 送出（Enter）：在範圍中搜尋 chip 的條件 AND 搜尋欄的文字。組字中不做任何事；沒有任何條件時離開搜尋結果。
    /// </summary>
    public void Submit()
    {
        if (IsComposing)
        {
            return;
        }

        PendingNote = null;
        SearchParseResult parsed = SearchQueryParser.Parse(Text.Trim());
        List<SearchNode> parts = [.. _tokens.Select(token => token.Node)];
        if (parsed.Query is not null)
        {
            parts.Add(parsed.Query);
        }

        DismissSuggestions();
        if (SearchAnd.Combine(parts) is not { } query)
        {
            if (_workspace.CurrentView.IsSearch)
            {
                _workspace.Search(string.Empty);
            }

            return;
        }

        string text = query.ToQueryText();
        MailboxView target = _scope with { SearchText = text };
        _correctionsView = target;
        Corrections = parsed.Corrections;
        _workspace.Search(target);
        Record(text, _scope);
    }

    /// <summary>
    /// 採用一項建議：最近的搜尋在它的範圍（已不存在時在目前的範圍）執行；會執行的建議放進搜尋欄後送出；
    /// 其他的只放進搜尋欄。清除最近的搜尋之後重新整理建議。
    /// </summary>
    public void Choose(SearchSuggestion suggestion)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        switch (suggestion.Kind)
        {
            case SearchSuggestionKind.RecentSearch:
                MailboxView scope = suggestion.Scope is { } recent && (_snapshot is null || SearchScopes.Exists(recent, _snapshot)) ? SearchScopes.Of(recent) : _scope;
                DismissSuggestions();
                _correctionsView = null;
                Corrections = [];
                _workspace.Search(scope with { SearchText = suggestion.Text });
                Record(suggestion.Text, scope);
                break;
            case SearchSuggestionKind.ClearRecentSearches:
                CurrentSuggestions = ClearRecentAsync();
                break;
            default:
                Text = suggestion.Text;
                if (suggestion.Executes)
                {
                    Submit();
                }

                break;
        }
    }

    /// <summary>
    /// 移除一個 chip。條件從語法樹去掉後重新搜尋（沒有剩下任何詞項時離開搜尋結果）；範圍與篩選在搜尋結果中立即以新的範圍搜尋，
    /// 還沒有搜尋時只改變接下來的搜尋要用的範圍。不能移除的 chip 不做任何事。
    /// </summary>
    public void Remove(SearchChip chip)
    {
        ArgumentNullException.ThrowIfNull(chip);
        if (!chip.IsRemovable)
        {
            return;
        }

        MailboxView current = _workspace.CurrentView;
        if (chip.Kind == SearchChipKind.Condition)
        {
            // 還沒執行的查詢：只從搜尋欄去掉這個條件
            if (chip.Token is { } pending && HasPendingQuery)
            {
                _tokens = [.. _tokens.Where(token => !ReferenceEquals(token, pending))];
                UpdateChips();
                return;
            }

            if (chip.Token is not { } token || _query is null || !current.IsSearch)
            {
                return;
            }

            SearchNode? remaining = _query.Remove(token.Node);
            _correctionsView = null;
            _workspace.Search(remaining is null ? string.Empty : remaining.ToQueryText());
            return;
        }

        if (current.IsSearch && !HasPendingQuery)
        {
            _workspace.Search(SearchScopes.Without(current, chip.Kind));
            return;
        }

        _scope = SearchScopes.Without(_scope, chip.Kind);
        UpdateChips();
        OnPropertyChanged(nameof(Scope));
    }

    /// <summary>
    /// 把一個還沒執行的查詢放進搜尋欄：最上層 AND 中的條件成為 chip、其餘成為文字，與執行之後的呈現相同，但不執行搜尋。
    /// 使用者可以移除 chip、修改文字，按 Enter（<see cref="Submit"/>）才在目前的範圍搜尋；說明列以 <paramref name="note"/> 說明這個查詢。
    /// 已有還沒執行的查詢時取代它。
    /// </summary>
    /// <param name="query">查詢的語法樹。</param>
    /// <param name="note">給使用者看的說明（已經是介面文字）。</param>
    public void ShowPending(SearchNode query, string note)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentException.ThrowIfNullOrWhiteSpace(note);
        DismissSuggestions();
        (_tokens, string text) = Split(query);
        _correctionsView = null;
        Corrections = [];

        // 放進來的文字不是使用者的輸入，不要求建議
        if (SetProperty(ref _text, text, nameof(Text)))
        {
            _suggestionsPending = false;
        }

        PendingNote = note;
        UpdateChips();
    }

    /// <summary>捨棄還沒執行的查詢：chip 與文字恢復為目前檢視的內容。沒有還沒執行的查詢時不做任何事。</summary>
    public void DiscardPending()
    {
        if (!HasPendingQuery)
        {
            return;
        }

        PendingNote = null;
        Synchronize();
    }

    public void Dispose()
    {
        _workspace.ViewChanged -= OnViewChanged;
        _directory.Changed -= OnDirectoryChanged;
        _list.PropertyChanged -= OnListChanged;
        CancelSuggestions();
    }

    /// <summary>最上層 AND 中的條件詞項成為 chip，其餘的運算元轉回文字（再次解析得到同樣的語法樹）。</summary>
    internal static (IReadOnlyList<SearchConditionToken> Tokens, string Text) Split(SearchNode? query)
    {
        if (query is null)
        {
            return ([], string.Empty);
        }

        IReadOnlyList<SearchNode> operands = query is SearchAnd and ? and.Operands : [query];
        List<SearchConditionToken> tokens = [.. query.Conditions().Where(token => operands.Any(operand => ReferenceEquals(operand, token.Node)))];
        IEnumerable<SearchNode> rest = operands.Where(operand => !tokens.Any(token => ReferenceEquals(token.Node, operand)));
        // 只剩一個 OR 時加上括號，使用者在後面接著輸入的文字才會與整個 OR 以 AND 連接
        return (tokens, SearchAnd.Combine(rest) switch
        {
            null => string.Empty,
            SearchOr or => "(" + or.ToQueryText() + ")",
            SearchNode node => node.ToQueryText(),
        });
    }

    /// <summary>沒有在否定之下的文字、主旨與內文詞項的值。</summary>
    internal static IReadOnlyList<string> TermsToHighlight(SearchNode? query)
    {
        List<string> terms = [];
        Collect(query);
        return [.. terms.Distinct(StringComparer.CurrentCultureIgnoreCase)];

        void Collect(SearchNode? node)
        {
            switch (node)
            {
                case SearchTerm { Field: SearchField.Text or SearchField.Subject or SearchField.Body } term:
                    terms.Add(term.Value);
                    break;
                case SearchGroup group:
                    foreach (SearchNode operand in group.Operands)
                    {
                        Collect(operand);
                    }

                    break;
            }
        }
    }

    private void OnViewChanged(object? sender, EventArgs e)
    {
        DismissSuggestions();
        PendingNote = null;
        Synchronize();
    }

    // 範圍、語法樹、chip、文字與標示都依目前的檢視重新產生；有還沒執行的查詢時保留搜尋欄中的條件與文字
    private void Synchronize()
    {
        MailboxView view = _workspace.CurrentView;
        _scope = SearchScopes.Of(view);
        _query = view.IsSearch ? SearchQueryParser.Parse(view.SearchText).Query : null;
        if (!HasPendingQuery)
        {
            (_tokens, string text) = Split(_query);
            if (_correctionsView != view)
            {
                _correctionsView = null;
                Corrections = [];
            }

            // 檢視改變時的文字不是使用者的輸入，不要求建議
            if (SetProperty(ref _text, text, nameof(Text)))
            {
                _suggestionsPending = false;
            }
        }

        HighlightTerms = TermsToHighlight(_query);
        UpdateChips();
        OnPropertyChanged(nameof(Scope));
    }

    private void UpdateChips()
    {
        IReadOnlyList<SearchChip> scope = SearchScopes.Chips(_scope, _snapshot);
        ScopeChips = [.. scope.Where(chip => chip.Kind != SearchChipKind.Filter)];
        IReadOnlyList<SearchTermError> errors = !HasPendingQuery && _list.SearchStatus is { Parse.Errors: { } found } && _workspace.CurrentView.IsSearch ? found : [];
        ConditionChips =
        [
            .. scope.Where(chip => chip.Kind == SearchChipKind.Filter),
            .. _tokens.Select(token => new SearchChip(
                SearchChipKind.Condition,
                SearchLabels.ConditionLabel(token),
                problem: errors.FirstOrDefault(error => error.Term == token.Term) is { } error ? SearchLabels.Reason(error.Reason) : null,
                token: token)),
        ];
    }

    private void OnListChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ThreadListViewModel.SearchStatus))
        {
            UpdateChips();
        }
    }

    private void OnDirectoryChanged(object? sender, EventArgs e) => _ui.Post(_ => _ = ReloadDirectoryAsync(), null);

    private async Task ReloadDirectoryAsync()
    {
        try
        {
            await ActivateAsync(CancellationToken.None);
        }
#pragma warning disable CA1031 // 搜尋欄不得因為背景讀取失敗而讓應用程式結束；失敗交給呼叫端回報
        catch (Exception exception)
        {
            _onFailure(exception);
        }
#pragma warning restore CA1031
    }

    private void RefreshSuggestions()
    {
        if (IsComposing)
        {
            _suggestionsPending = true;
            return;
        }

        _suggestionsPending = false;
        CancelSuggestions();
        var cancellation = new CancellationTokenSource();
        _suggestionCancellation = cancellation;
        long generation = ++_suggestionGeneration;
        CurrentSuggestions = LoadSuggestionsAsync(Text, _scope, generation, cancellation.Token);
    }

    private async Task LoadSuggestionsAsync(string text, MailboxView scope, long generation, CancellationToken cancellationToken)
    {
        try
        {
            IReadOnlyList<SearchSuggestion> suggestions = await _engine.SuggestAsync(text, scope, _snapshot, cancellationToken);

            // 之後又要求過建議（文字改變、組字、送出或檢視改變）時，這次的結果已經過期
            if (generation == _suggestionGeneration && !cancellationToken.IsCancellationRequested)
            {
                Suggestions = suggestions;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // 建議只是輔助；讀取失敗時沒有建議，失敗交給呼叫端記錄
        catch (Exception exception)
        {
            if (generation == _suggestionGeneration)
            {
                Suggestions = [];
            }

            _onFailure(exception);
        }
#pragma warning restore CA1031
    }

    private void CancelSuggestions()
    {
        _suggestionGeneration++;
        _suggestionCancellation?.Cancel();
        _suggestionCancellation?.Dispose();
        _suggestionCancellation = null;
    }

    private async Task ClearRecentAsync()
    {
        if (_recents is not null)
        {
            try
            {
                await _recents.ClearAsync();
            }
#pragma warning disable CA1031 // 清除失敗時保留原本的清單，失敗交給呼叫端回報
            catch (Exception exception)
            {
                _onFailure(exception);
            }
#pragma warning restore CA1031
        }

        RefreshSuggestions();
        await CurrentSuggestions;
    }

    private void Record(string text, MailboxView scope)
    {
        if (_recents is not null)
        {
            _ = RecordAsync(_recents, text, scope);
        }
    }

    private async Task RecordAsync(IRecentSearchStore recents, string text, MailboxView scope)
    {
        try
        {
            await recents.RecordAsync(text, scope);
        }
#pragma warning disable CA1031 // 最近的搜尋只是輔助；記錄失敗不影響搜尋，失敗交給呼叫端記錄
        catch (Exception exception)
        {
            _onFailure(exception);
        }
#pragma warning restore CA1031
    }
}
