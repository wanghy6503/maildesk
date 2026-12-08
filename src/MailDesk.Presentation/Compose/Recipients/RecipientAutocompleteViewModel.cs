using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Compose.Recipients;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Compose.Recipients;

/// <summary>自動完成清單中的一個建議。</summary>
/// <param name="DisplayName">名稱；沒有時為 <see langword="null"/>。群組是群組的名稱。</param>
/// <param name="Address">位址；群組是成員數的說明（清單上名稱之下的那一行），不是位址。</param>
public sealed record RecipientSuggestionItem(string? DisplayName, string Address)
{
    /// <summary>群組的候選：選擇時展開為成員的主要位址；一般的位址為 <see langword="null"/>。</summary>
    public ContactGroupSuggestion? Group { get; init; }

    /// <summary>是群組的候選（清單上以群組的圖示區分）。</summary>
    public bool IsGroup => Group is not null;

    /// <summary>清單上的主要文字：名稱，沒有名稱時是位址。</summary>
    public string ShownText => DisplayName ?? Address;

    /// <summary>名稱之下的位址；沒有名稱時為 <see langword="null"/>（位址已是主要文字）。</summary>
    public string? Detail => DisplayName is null ? null : Address;

    /// <summary>輔助技術讀出的名稱：「名稱，位址」，沒有名稱時只有位址。</summary>
    public string AutomationName =>
        Group is { } group ? RecipientStrings.Table.Format("Suggestion.Group", group.Name, group.MemberCount)
        : DisplayName is null ? Address
        : RecipientStrings.Table.Format("Suggestion.WithName", DisplayName, Address);
}

/// <summary>
/// 一個收件者欄位的自動完成：依收件者歷史的排名列出最多 <see cref="MaxItems"/> 筆，排除已在草稿任何欄位中的位址；
/// 有通訊錄的群組時，名稱的開頭符合的群組（最多 <see cref="MaxGroups"/> 個）列在最後。
/// 查詢在輸入兩個字元（含中日韓字元時一個）之後開始；每次輸入都重新查詢，較早的查詢晚到的結果直接丟棄，
/// 不會蓋過較新的輸入。清單開啟時沒有預先選取的項目，上下鍵才選取。
/// </summary>
public sealed class RecipientAutocompleteViewModel : ObservableObject
{
    /// <summary>清單最多列出的筆數。</summary>
    public const int MaxItems = 8;

    /// <summary>清單最後最多列出的群組數。</summary>
    public const int MaxGroups = 4;

    private readonly StringTable _text = RecipientStrings.Table;
    private readonly IRecipientSuggestions _source;
    private readonly Func<IReadOnlyList<AccountId>> _accounts;
    private readonly Func<IReadOnlySet<string>> _draftAddresses;
    private readonly Action<Exception> _onFailure;
    private readonly Func<IContactGroupDirectory?> _groups;
    private IReadOnlyList<RecipientSuggestionItem> _items = [];
    private int _selectedIndex = -1;
    private bool _isOpen;
    private int _generation;

    internal RecipientAutocompleteViewModel(
        IRecipientSuggestions source,
        Func<IReadOnlyList<AccountId>> accounts,
        Func<IReadOnlySet<string>> draftAddresses,
        Action<Exception> onFailure,
        Func<IContactGroupDirectory?>? groups = null)
    {
        _groups = groups ?? (() => null);
        _source = source;
        _accounts = accounts;
        _draftAddresses = draftAddresses;
        _onFailure = onFailure;
    }

    /// <summary>清單的輔助名稱。</summary>
    public string ListName => _text["Suggestions.Name"];

    /// <summary>目前的建議，依排名排列。</summary>
    public IReadOnlyList<RecipientSuggestionItem> Items
    {
        get => _items;
        private set => SetProperty(ref _items, value);
    }

    /// <summary>選取的項目索引；沒有選取時是 -1。設定超出範圍的值時改為 -1。</summary>
    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            int index = value >= 0 && value < Items.Count ? value : -1;
            if (SetProperty(ref _selectedIndex, index))
            {
                OnPropertyChanged(nameof(Selected));
            }
        }
    }

    /// <summary>選取的建議；Enter、Tab 與失去焦點時採用它。</summary>
    public RecipientSuggestionItem? Selected => SelectedIndex >= 0 ? Items[SelectedIndex] : null;

    /// <summary>清單是否開啟。設為 <see langword="false"/> 等於 <see cref="Close"/>；有建議時才能設為 <see langword="true"/>。</summary>
    public bool IsOpen
    {
        get => _isOpen;
        set
        {
            if (!value)
            {
                Close();
            }
            else if (Items.Count > 0)
            {
                SetProperty(ref _isOpen, true);
            }
        }
    }

    /// <summary>最近一次查詢；測試與呼叫端可以等待它完成。查詢失敗不會讓它進入錯誤狀態。</summary>
    public Task CurrentQuery { get; private set; } = Task.CompletedTask;

    /// <summary>輸入的文字（去掉前後空白後）至少兩個字元，或含有一個中日韓字元時才查詢。</summary>
    public static bool ShouldQuery(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string trimmed = text.Trim();
        return trimmed.Length >= 2 || (trimmed.Length > 0 && trimmed.EnumerateRunes().Any(IsCjk));
    }

    /// <summary>上下鍵：移動選取，從沒有選取開始時向下是第一筆、向上是最後一筆，到邊界就停住。</summary>
    public void Move(int delta)
    {
        if (!IsOpen || Items.Count == 0)
        {
            return;
        }

        SelectedIndex = SelectedIndex < 0
            ? (delta > 0 ? 0 : Items.Count - 1)
            : Math.Clamp(SelectedIndex + delta, 0, Items.Count - 1);
    }

    /// <summary>關閉清單；進行中的查詢結果回來時丟棄，之後的輸入會重新查詢。</summary>
    public void Close()
    {
        _generation++;
        Clear();
    }

    /// <summary>依輸入的文字重新查詢；文字太短時關閉清單。</summary>
    internal void Update(string text)
    {
        _generation++;
        if (!ShouldQuery(text))
        {
            Clear();
            CurrentQuery = Task.CompletedTask;
            return;
        }

        IReadOnlyList<AccountId> accounts = _accounts();
        if (accounts.Count == 0)
        {
            Clear();
            CurrentQuery = Task.CompletedTask;
            return;
        }

        CurrentQuery = QueryAsync(accounts, text.Trim(), _generation);
    }

    private static bool IsCjk(Rune rune) => rune.Value switch
    {
        >= 0x1100 and <= 0x11FF => true, // 韓文字母
        >= 0x3040 and <= 0x30FF => true, // 平假名與片假名
        >= 0x3400 and <= 0x4DBF => true, // 中日韓統一表意文字擴充 A
        >= 0x4E00 and <= 0x9FFF => true, // 中日韓統一表意文字
        >= 0xAC00 and <= 0xD7AF => true, // 韓文音節
        >= 0xF900 and <= 0xFAFF => true, // 中日韓相容表意文字
        >= 0x20000 and <= 0x3134F => true, // 中日韓統一表意文字擴充 B 之後
        _ => false,
    };

    private async Task QueryAsync(IReadOnlyList<AccountId> accounts, string query, int generation)
    {
        IReadOnlySet<string> excluded = _draftAddresses();
        IReadOnlyList<RecipientSuggestion> found;
        IReadOnlyList<ContactGroupSuggestion> groups = [];
        try
        {
            // 多要已在草稿中的數量，排除之後仍可能湊滿清單
            found = await _source.FindAsync(accounts, query, MaxItems + excluded.Count, CancellationToken.None);
            if (_groups() is { } directory)
            {
                groups = await directory.FindGroupsAsync(query, MaxGroups, CancellationToken.None);
            }
        }
#pragma warning disable CA1031 // 自動完成失敗只是沒有建議，不能讓輸入中斷；失敗交給呼叫端記錄
        catch (Exception exception)
        {
            if (generation == _generation)
            {
                Clear();
            }

            _onFailure(exception);
            return;
        }
#pragma warning restore CA1031

        if (generation != _generation)
        {
            return;
        }

        // 查詢期間加入的位址也要排除，所以在結果回來時再讀一次草稿中的位址
        IReadOnlySet<string> current = _draftAddresses();
        Items = [.. found
            .Where(suggestion => !current.Contains(suggestion.Address))
            .Take(MaxItems)
            .Select(suggestion => new RecipientSuggestionItem(string.IsNullOrWhiteSpace(suggestion.DisplayName) ? null : suggestion.DisplayName.Trim(), suggestion.Address)),
            .. groups.Take(MaxGroups).Select(group => new RecipientSuggestionItem(group.Name, RecipientStrings.Table.Format("Suggestion.Members", group.MemberCount)) { Group = group })];
        SelectedIndex = -1;
        SetProperty(ref _isOpen, Items.Count > 0, nameof(IsOpen));
    }

    private void Clear()
    {
        Items = [];
        SelectedIndex = -1;
        SetProperty(ref _isOpen, false, nameof(IsOpen));
    }
}
