using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Settings.Center;

/// <summary>設定中心的一個登錄頁面：登錄時的資料與建立頁面的方式（每個開啟的設定中心第一次顯示它時呼叫一次）。</summary>
/// <param name="Descriptor">分類、順序、標題與可以搜尋的項目。</param>
/// <param name="Create">建立頁面的 ViewModel；設定中心關閉時釋放它。</param>
public sealed record SettingsCenterPageSource(SettingsCenterPageDescriptor Descriptor, Func<SettingsCenterPageContext, ISettingsCenterPage> Create);

/// <summary>左側的一個分類與它的頁面（依順序排列，可能沒有任何頁面）。</summary>
public sealed class SettingsCenterCategory
{
    internal SettingsCenterCategory(SettingsCategory category, IReadOnlyList<SettingsCenterPageEntry> pages)
    {
        Category = category;
        Title = CategoryTitle(category);
        Pages = pages;
    }

    public SettingsCategory Category { get; }

    /// <summary>分類的名稱，也是清單項目的輔助名稱。</summary>
    public string Title { get; }

    /// <summary>自動化識別碼：<c>MailDesk.SettingsCenter.Category.</c> 加上分類的英文名稱。</summary>
    public string AutomationId => "MailDesk.SettingsCenter.Category." + Category;

    /// <summary>這個分類的頁面，依 <see cref="SettingsCenterPageDescriptor.Order"/> 與登錄的先後排列。</summary>
    public IReadOnlyList<SettingsCenterPageEntry> Pages { get; }

    /// <summary>分類有兩個以上的頁面時才顯示頁面的清單。</summary>
    public bool HasSeveralPages => Pages.Count > 1;

    /// <summary>分類的在地化名稱。</summary>
    public static string CategoryTitle(SettingsCategory category) => SettingsStrings.Get("Category." + category);

    public override string ToString() => Title;
}

/// <summary>一個登錄的頁面：標題與（第一次顯示之後）頁面的 ViewModel。</summary>
public sealed class SettingsCenterPageEntry : ObservableObject
{
    private ISettingsCenterPage? _page;

    internal SettingsCenterPageEntry(SettingsCenterPageSource source, int index)
    {
        Source = source;
        Index = index;
        Title = source.Descriptor.Title();
    }

    public SettingsCenterPageDescriptor Descriptor => Source.Descriptor;

    public string Id => Source.Descriptor.Id;

    /// <summary>頁面的標題，也是清單項目的輔助名稱。</summary>
    public string Title { get; }

    /// <summary>自動化識別碼：<c>MailDesk.SettingsCenter.Page.</c> 加上頁面識別碼。</summary>
    public string AutomationId => "MailDesk.SettingsCenter.Page." + Id;

    /// <summary>頁面的 ViewModel；還沒有顯示過時為 <see langword="null"/>。</summary>
    public ISettingsCenterPage? Page
    {
        get => _page;
        internal set => SetProperty(ref _page, value);
    }

    internal SettingsCenterPageSource Source { get; }

    internal int Index { get; }

    public override string ToString() => Title;
}

/// <summary>一筆搜尋結果：可以搜尋的項目與它所在的分類、頁面。</summary>
/// <param name="PageId">頁面識別碼。</param>
/// <param name="ItemId">項目識別碼。</param>
/// <param name="Title">項目的標題。</param>
/// <param name="Description">項目的說明。</param>
/// <param name="Location">所在的分類與頁面，例如「外觀與版面 › 外觀」。</param>
public sealed record SettingsSearchResult(string PageId, string ItemId, string Title, string Description, string Location)
{
    /// <summary>輔助名稱：項目的標題與所在的位置。</summary>
    public string AutomationName => SettingsStrings.Format("Search.ResultName", Title, Location);

    /// <summary>自動化識別碼：<c>MailDesk.SettingsCenter.Result.</c> 加上頁面與項目的識別碼。</summary>
    public string AutomationId => "MailDesk.SettingsCenter.Result." + PageId + "." + ItemId;

    public override string ToString() => AutomationName;
}

/// <summary>要捲動到並短暫標示的項目。</summary>
/// <param name="PageId">項目所在的頁面（就是目前顯示的頁面）。</param>
/// <param name="ItemId">頁面檢視中以 <c>SettingsCenter.ItemId</c> 標示的項目。</param>
public sealed record SettingsItemHighlight(string PageId, string ItemId);

/// <summary>
/// 設定中心：左側固定的 11 個分類、上方的搜尋與目前的頁面。頁面在第一次顯示時建立並讀取（<see cref="ISettingsCenterPage.LoadAsync"/>），
/// 離開時先請它確認（<see cref="ISettingsCenterPage.ConfirmLeaveAsync"/>），設定中心關閉時釋放。
/// </summary>
/// <remarks>
/// 只能在介面執行緒上使用。切換分類、頁面與選擇搜尋結果都經由這裡的非同步方法：頁面不允許離開時維持原本的頁面，
/// 並重新引發 <see cref="SelectedCategory"/> 與 <see cref="SelectedPage"/> 的改變通知，讓清單的選取回到原本的位置。
/// </remarks>
public sealed class SettingsCenterViewModel : ObservableObject, IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SettingsCenterPageContext _context;
    private readonly Action<Exception>? _reportFailure;
    private readonly Action<string>? _reportUnknownPage;
    private SettingsCenterCategory? _selectedCategory;
    private SettingsCenterPageEntry? _selectedPage;
    private string _searchText = string.Empty;
    private IReadOnlyList<SettingsSearchResult> _searchResults = [];
    private SettingsItemHighlight? _lastHighlight;
    private bool _navigating;
    private bool _disposed;

    /// <param name="pages">登錄的頁面；識別碼重複時只採用第一個。</param>
    /// <param name="reportFailure">頁面讀取失敗等非預期的失敗（記錄用）。</param>
    /// <param name="reportUnknownPage">要求的頁面不存在時（記錄用，參數是頁面識別碼）。</param>
    public SettingsCenterViewModel(IEnumerable<SettingsCenterPageSource> pages, Action<Exception>? reportFailure = null, Action<string>? reportUnknownPage = null)
    {
        ArgumentNullException.ThrowIfNull(pages);
        _reportFailure = reportFailure;
        _reportUnknownPage = reportUnknownPage;
        _context = new SettingsCenterPageContext(() => Confirmations, (page, item) => Watch(ShowAsync(page, item)), _lifetime.Token);
        List<SettingsCenterPageEntry> entries = [];
        foreach (SettingsCenterPageSource source in pages)
        {
            ArgumentNullException.ThrowIfNull(source);
            if (entries.All(entry => !string.Equals(entry.Id, source.Descriptor.Id, StringComparison.Ordinal)))
            {
                entries.Add(new SettingsCenterPageEntry(source, entries.Count));
            }
        }

        Categories =
        [
            .. Enum.GetValues<SettingsCategory>().Select(category => new SettingsCenterCategory(
                category,
                [.. entries.Where(entry => entry.Descriptor.Category == category).OrderBy(entry => entry.Descriptor.Order).ThenBy(entry => entry.Index)])),
        ];
        Pages = [.. Categories.SelectMany(category => category.Pages)];
    }

    public string Title { get; } = SettingsStrings.Get("Center.Title");

    /// <summary>確認對話框；由承載者設定為顯示在設定中心上的服務。頁面以 <see cref="SettingsCenterPageContext.Confirmations"/> 取得它。</summary>
    public ConfirmationService? Confirmations { get; set; }

    /// <summary>固定的 11 個分類，依宣告的順序。</summary>
    public IReadOnlyList<SettingsCenterCategory> Categories { get; }

    /// <summary>所有頁面，依分類與順序。</summary>
    public IReadOnlyList<SettingsCenterPageEntry> Pages { get; }

    /// <summary>目前的分類。</summary>
    public SettingsCenterCategory? SelectedCategory
    {
        get => _selectedCategory;
        private set => SetProperty(ref _selectedCategory, value);
    }

    /// <summary>目前的頁面；分類沒有頁面時為 <see langword="null"/>。</summary>
    public SettingsCenterPageEntry? SelectedPage
    {
        get => _selectedPage;
        private set
        {
            if (SetProperty(ref _selectedPage, value))
            {
                OnPropertyChanged(nameof(CurrentPage));
            }
        }
    }

    /// <summary>目前頁面的 ViewModel。</summary>
    public ISettingsCenterPage? CurrentPage => _selectedPage?.Page;

    /// <summary>
    /// 搜尋文字：比對所有登錄頁面的可以搜尋的項目（標題、說明與關鍵字；不分大小寫與全半形，以空白分隔的每個詞都要出現）。
    /// 設定時立即更新 <see cref="SearchResults"/>。
    /// </summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                SearchResults = Search(_searchText);
                OnPropertyChanged(nameof(IsSearching));
                OnPropertyChanged(nameof(IsShowingPage));
                OnPropertyChanged(nameof(NoResultsText));
            }
        }
    }

    /// <summary>有搜尋文字時，內容區域顯示搜尋結果而不是頁面。</summary>
    public bool IsSearching => _searchText.Trim().Length > 0;

    /// <summary>沒有搜尋文字時，內容區域顯示目前的頁面。</summary>
    public bool IsShowingPage => !IsSearching;

    /// <summary>搜尋結果，依分類、頁面與項目的順序。</summary>
    public IReadOnlyList<SettingsSearchResult> SearchResults
    {
        get => _searchResults;
        private set => SetProperty(ref _searchResults, value);
    }

    /// <summary>有搜尋文字而沒有結果時的說明；其他時候為 <see langword="null"/>。</summary>
    public string? NoResultsText => IsSearching && _searchResults.Count == 0 ? SettingsStrings.Format("Search.NoResults", _searchText.Trim()) : null;

    /// <summary>最近一次要求標示的項目（測試與承載者用）。</summary>
    public SettingsItemHighlight? LastHighlight => _lastHighlight;

    /// <summary>要捲動到並短暫標示一個項目；承載者在頁面的檢視載入之後找到以 <c>SettingsCenter.ItemId</c> 標示的元素。</summary>
    public event EventHandler<SettingsItemHighlight>? HighlightRequested;

    /// <summary>
    /// 切到頁面，並在 <paramref name="itemId"/> 不是 <see langword="null"/> 時要求標示該項目。
    /// 頁面不存在（或 <see langword="null"/>）時：還沒有顯示任何頁面就顯示第一個分類的第一個頁面，否則維持原本的頁面；
    /// 不存在的識別碼以 <c>reportUnknownPage</c> 記錄，不擲出。
    /// </summary>
    /// <returns>顯示了要求的頁面。</returns>
    public async Task<bool> ShowAsync(string? pageId, string? itemId = null)
    {
        SettingsCenterPageEntry? entry = pageId is null ? null : Pages.FirstOrDefault(page => string.Equals(page.Id, pageId, StringComparison.Ordinal));
        if (entry is null)
        {
            if (pageId is not null)
            {
                _reportUnknownPage?.Invoke(pageId);
            }

            if (SelectedCategory is null)
            {
                SettingsCenterCategory first = Categories.FirstOrDefault(category => category.Pages.Count > 0) ?? Categories[0];
                await NavigateAsync(first, FirstPage(first), null);
            }

            return false;
        }

        return await NavigateAsync(Categories.First(category => category.Category == entry.Descriptor.Category), entry, itemId);
    }

    /// <summary>切到分類的第一個頁面（分類沒有頁面時只顯示說明）。</summary>
    public Task<bool> SelectCategoryAsync(SettingsCenterCategory category)
    {
        ArgumentNullException.ThrowIfNull(category);
        return ReferenceEquals(category, SelectedCategory) ? Task.FromResult(true) : NavigateAsync(category, FirstPage(category), null);
    }

    /// <summary>切到同一個分類（或其他分類）的頁面。</summary>
    public Task<bool> SelectPageAsync(SettingsCenterPageEntry page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return ShowAsync(page.Id);
    }

    /// <summary>選擇一筆搜尋結果：切到它所在的頁面（搜尋文字因此清除）並要求標示它。</summary>
    public Task<bool> OpenResultAsync(SettingsSearchResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return ShowAsync(result.PageId, result.ItemId);
    }

    /// <summary>關閉前的確認：依序請每個已建立的頁面確認（目前的頁面最先）；任何一頁不允許就切到它並傳回 <see langword="false"/>。</summary>
    public async Task<bool> ConfirmCloseAsync()
    {
        IEnumerable<SettingsCenterPageEntry> created = Pages.Where(entry => entry.Page is not null).OrderBy(entry => ReferenceEquals(entry, SelectedPage) ? 0 : 1);
        foreach (SettingsCenterPageEntry entry in created.ToList())
        {
            if (entry.Page is { } page && !await page.ConfirmLeaveAsync())
            {
                if (!ReferenceEquals(entry, SelectedPage))
                {
                    SelectedCategory = Categories.First(category => category.Category == entry.Descriptor.Category);
                    SelectedPage = entry;
                }

                return false;
            }
        }

        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetime.Cancel();
        foreach (SettingsCenterPageEntry entry in Pages)
        {
            entry.Page?.Dispose();
            entry.Page = null;
        }

        _lifetime.Dispose();
    }

    /// <summary>以不分大小寫與全半形的方式正規化要比對的文字。</summary>
    internal static string Normalize(string text) => text.Normalize(NormalizationForm.FormKC).ToUpperInvariant();

    private async Task<bool> NavigateAsync(SettingsCenterCategory category, SettingsCenterPageEntry? entry, string? itemId)
    {
        if (_disposed)
        {
            return false;
        }

        if (entry is not null && ReferenceEquals(entry, SelectedPage))
        {
            SearchText = string.Empty;
            RequestHighlight(entry, itemId);
            return true;
        }

        if (entry is null && ReferenceEquals(category, SelectedCategory))
        {
            SearchText = string.Empty;
            return true;
        }

        // 確認中再要求的切換忽略：清單的選取回到目前的位置
        if (_navigating)
        {
            RevertSelection();
            return false;
        }

        _navigating = true;
        try
        {
            if (CurrentPage is { } current && !await current.ConfirmLeaveAsync())
            {
                RevertSelection();
                return false;
            }
        }
        finally
        {
            _navigating = false;
        }

        if (_disposed)
        {
            return false;
        }

        if (entry is not null && entry.Page is null)
        {
            entry.Page = entry.Source.Create(_context);
            Watch(entry.Page.LoadAsync());
        }

        SelectedCategory = category;
        SelectedPage = entry;

        // 切到頁面之後內容區域顯示頁面，搜尋結果不再需要
        SearchText = string.Empty;
        RequestHighlight(entry, itemId);
        return true;
    }

    private static SettingsCenterPageEntry? FirstPage(SettingsCenterCategory category) => category.Pages.Count > 0 ? category.Pages[0] : null;

    private void RequestHighlight(SettingsCenterPageEntry? entry, string? itemId)
    {
        if (entry is null || itemId is null)
        {
            return;
        }

        _lastHighlight = new SettingsItemHighlight(entry.Id, itemId);
        OnPropertyChanged(nameof(LastHighlight));
        HighlightRequested?.Invoke(this, _lastHighlight);
    }

    private void RevertSelection()
    {
        OnPropertyChanged(nameof(SelectedCategory));
        OnPropertyChanged(nameof(SelectedPage));
    }

    private List<SettingsSearchResult> Search(string text)
    {
        string[] terms = Normalize(text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        List<SettingsSearchResult> results = [];
        if (terms.Length == 0)
        {
            return results;
        }

        foreach (SettingsCenterCategory category in Categories)
        {
            foreach (SettingsCenterPageEntry page in category.Pages)
            {
                string location = SettingsStrings.Format("Search.Location", category.Title, page.Title);
                foreach (SettingsSearchEntry entry in page.Descriptor.SearchEntries())
                {
                    string haystack = Normalize(string.Join('\n', [entry.Title, entry.Description, .. entry.Keywords]));
                    if (terms.All(term => haystack.Contains(term, StringComparison.Ordinal)))
                    {
                        results.Add(new SettingsSearchResult(page.Id, entry.ItemId, entry.Title, entry.Description, location));
                    }
                }
            }
        }

        return results;
    }

    private void Watch(Task work) => _ = ObserveAsync(work);

    private async Task ObserveAsync(Task work)
    {
        try
        {
            await work.ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // 設定中心已經關閉
        }
#pragma warning disable CA1031 // 頁面的讀取失敗不得讓應用程式結束；頁面自己就地說明，這裡只記錄
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _reportFailure?.Invoke(exception);
        }
    }
}
