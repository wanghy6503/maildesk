using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Workspace;

/// <summary>
/// 工作脈絡：目前的檢視、清單的選取、閱讀窗格與返回堆疊、焦點區域，以及命令的作用對象。
/// 不含任何介面元素：外殼把滑鼠與鍵盤輸入轉成這裡的方法呼叫，再依屬性與事件更新畫面。
/// 所有成員都必須在同一個執行緒（介面執行緒）上使用。
/// </summary>
/// <remarks>
/// 清單的已載入項目由清單的 ViewModel 以 <see cref="SetItems"/> 提供；
/// 選取、錨點與前導項目都以識別碼保存，不保存任何依賴列位置的狀態。
/// </remarks>
public sealed class WorkspaceContext : ObservableObject
{
    private readonly ListSelection _selection = new();
    private readonly Dictionary<MailboxView, SavedViewState> _saved = [];
    private readonly List<BackEntry> _backStack = [];
    private SavedViewState? _pendingRestore;
    private bool _itemsLoaded;
    private ThreadId? _retained;
    private MessageId? _focusedMessage;
    private ReadingPanePosition _readingPanePosition;
    private bool _isSingleColumnLayout;
    private bool _isReadingViewOverList;
    private bool _isOutboxShown;
    private bool _isContactsShown;
    private bool _isAssistantShown;
    private bool _isCalendarShown;
    private ReadingTarget _readingTarget = ReadingTarget.Empty;

    public WorkspaceContext(MailboxView initialView)
    {
        ArgumentNullException.ThrowIfNull(initialView);
        CurrentView = initialView;
        UpdateRegionVisibility();
    }

    /// <summary>檢視描述改變之後引發；清單此時是空的，等待新檢視的項目。</summary>
    public event EventHandler? ViewChanged;

    /// <summary>選取、錨點或前導項目改變之後引發。</summary>
    public event EventHandler? SelectionChanged;

    public FocusRegions Focus { get; } = new();

    public MailboxView CurrentView { get; private set; }

    /// <summary>
    /// 回到先前的檢視時，離開當時已載入的項目數；清單的第一次載入至少要這麼多，
    /// 還原的選取才不會因為項目尚未載入而被去掉。沒有保存的狀態時是 0。
    /// </summary>
    public int RestoredLoadedCount => _pendingRestore?.LoadedCount ?? 0;

    /// <summary>清單目前已載入的項目，依清單順序排列。</summary>
    public IReadOnlyList<ThreadId> Items => _selection.Items;

    /// <summary>選取的討論串，依清單順序排列。</summary>
    public IReadOnlyList<ThreadId> SelectedThreads => _selection.Selected;

    public int SelectionCount => _selection.Count;

    public bool IsSelected(ThreadId thread) => _selection.Contains(thread);

    public ThreadId? Anchor => _selection.Anchor;

    public ThreadId? Lead => _selection.Lead;

    /// <summary>目前的選取是由全選產生的；批次面板要說明只包含已載入的項目。</summary>
    public bool IsSelectAllSelection => _selection.IsSelectAll;

    /// <summary>畫面上第一個可見的項目；前面插入項目時不變，外殼以它維持捲動位置。</summary>
    public ThreadId? ScrollAnchor => _selection.ScrollAnchor;

    /// <summary>清單取得焦點時的預設項目：前導項目，沒有時是第一個項目。</summary>
    public ThreadId? ListFocusItem => Lead ?? (Items.Count > 0 ? Items[0] : null);

    public ReadingPanePosition ReadingPanePosition
    {
        get => _readingPanePosition;
        set
        {
            if (SetProperty(ref _readingPanePosition, value))
            {
                OnLayoutChanged();
            }
        }
    }

    /// <summary>視窗寬度讓版面自動改為單一窗格；由外殼依寬度設定，不改寫使用者的偏好。</summary>
    public bool IsSingleColumnLayout
    {
        get => _isSingleColumnLayout;
        set
        {
            if (SetProperty(ref _isSingleColumnLayout, value))
            {
                OnLayoutChanged();
            }
        }
    }

    public bool IsReadingPaneVisible => ReadingPanePosition != ReadingPanePosition.Off && !IsSingleColumnLayout;

    /// <summary>閱讀檢視佔據清單的位置。</summary>
    public bool IsReadingViewOverList
    {
        get => _isReadingViewOverList;
        private set
        {
            if (SetProperty(ref _isReadingViewOverList, value))
            {
                UpdateRegionVisibility();
            }
        }
    }

    /// <summary>
    /// 待寄匣取代清單與閱讀區顯示在工作區中。待寄匣是專用的檢視，不是檢視描述：目前的檢視與它的選取都保留，
    /// 前往任何檢視（包括目前的檢視）或搜尋時回到清單。顯示待寄匣時討論串的作用對象都是空的，
    /// 郵件命令因此不會作用在看不到的討論串上。
    /// </summary>
    public bool IsOutboxShown
    {
        get => _isOutboxShown;
        private set
        {
            if (SetProperty(ref _isOutboxShown, value))
            {
                OnPropertyChanged(nameof(IsListReplaced));
            }
        }
    }

    /// <summary>
    /// 聯絡人取代清單與閱讀區顯示在工作區中，與待寄匣相同：目前的檢視與它的選取都保留，前往任何檢視或搜尋時回到清單；
    /// 顯示聯絡人時討論串的作用對象都是空的。待寄匣與聯絡人不會同時顯示。
    /// </summary>
    public bool IsContactsShown
    {
        get => _isContactsShown;
        private set
        {
            if (SetProperty(ref _isContactsShown, value))
            {
                OnPropertyChanged(nameof(IsListReplaced));
            }
        }
    }

    /// <summary>
    /// 「詢問信箱」助手取代清單與閱讀區，與聯絡人相同：目前的檢視與它的選取都保留，前往任何檢視或搜尋時回到清單；
    /// 顯示助手時討論串的作用對象都是空的。待寄匣、聯絡人與助手同時只會顯示一個。
    /// </summary>
    public bool IsAssistantShown
    {
        get => _isAssistantShown;
        private set
        {
            if (SetProperty(ref _isAssistantShown, value))
            {
                OnPropertyChanged(nameof(IsListReplaced));
            }
        }
    }

    /// <summary>
    /// 行事曆取代清單與閱讀區，與聯絡人相同：目前的檢視與它的選取都保留，前往任何檢視或搜尋時回到清單；
    /// 顯示行事曆時討論串的作用對象都是空的。待寄匣、聯絡人、助手與行事曆同時只會顯示一個。
    /// </summary>
    public bool IsCalendarShown
    {
        get => _isCalendarShown;
        private set
        {
            if (SetProperty(ref _isCalendarShown, value))
            {
                OnPropertyChanged(nameof(IsListReplaced));
            }
        }
    }

    /// <summary>待寄匣、聯絡人、助手或行事曆正取代清單與閱讀區：清單的選取與返回的紀錄都不在畫面上，郵件命令沒有作用對象。</summary>
    public bool IsListReplaced => IsOutboxShown || IsContactsShown || IsAssistantShown || IsCalendarShown;

    /// <summary>閱讀區要顯示的內容；是選取的函式，另加其他來源移除時的保留狀態。</summary>
    public ReadingTarget ReadingTarget
    {
        get => _readingTarget;
        private set => SetProperty(ref _readingTarget, value);
    }

    /// <summary>返回堆疊，由底到頂排列。</summary>
    public IReadOnlyList<BackEntryKind> BackStack => [.. _backStack.Select(entry => entry.Kind)];

    public bool CanGoBack => _backStack.Count > 0;

    /// <summary>「選取的討論串」作用對象：最近的內容區域是清單或閱讀時為目前的選取，否則是空的。</summary>
    public IReadOnlyList<ThreadId> TargetThreads => IsListOrReadingContent ? SelectedThreads : [];

    /// <summary>「單一討論串」作用對象：同上，且選取剛好一個。</summary>
    public ThreadId? TargetThread => IsListOrReadingContent ? _selection.Single : null;

    /// <summary>
    /// 「單一郵件」作用對象：最近的內容區域是閱讀且某一封郵件有焦點時為該郵件；
    /// 否則為唯一選取之討論串的最後一封郵件。
    /// </summary>
    public MessageTarget? TargetMessage =>
        !IsListReplaced && Focus.LastContentRegion == FocusRegion.Reading && _focusedMessage is { } message && ReadingTarget.Thread is { } shown
            ? new MessageTarget(shown, message)
            : TargetThread is { } thread ? new MessageTarget(thread, null) : null;

    private bool IsListOrReadingContent => !IsListReplaced && Focus.LastContentRegion is FocusRegion.List or FocusRegion.Reading;

    /// <summary>切換到另一個檢視；目前檢視的狀態保存在記憶體，回到該檢視時還原。顯示中的待寄匣、聯絡人或助手回到清單。</summary>
    public void NavigateTo(MailboxView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        IsOutboxShown = false;
        IsContactsShown = false;
        IsAssistantShown = false;
        IsCalendarShown = false;
        if (view != CurrentView)
        {
            SwitchTo(view);
        }
    }

    /// <summary>以同一個位置、不同的篩選條件顯示清單。</summary>
    public void ApplyFilter(ThreadFilter filter) => NavigateTo(CurrentView with { Filter = filter });

    /// <summary>
    /// 在目前的位置搜尋。從一般的檢視進入搜尋結果時在返回堆疊加入一筆紀錄；
    /// 已經在搜尋結果中時只更換搜尋文字。空白的文字離開搜尋結果，回到搜尋之前的檢視。
    /// </summary>
    public void Search(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (string.IsNullOrWhiteSpace(text))
        {
            LeaveSearch();
            return;
        }

        Search(CurrentView with { SearchText = text });
    }

    /// <summary>
    /// 以指定的範圍與搜尋文字搜尋：移除範圍的 chip、也搜尋垃圾桶與垃圾郵件、開啟已儲存的搜尋。
    /// 從一般的檢視進入時在返回堆疊加入一筆紀錄（返回時回到目前的檢視）；已經在搜尋結果中時只更換搜尋，
    /// 返回時仍然回到最初進入搜尋之前的檢視。顯示中的待寄匣、聯絡人或助手回到清單。
    /// </summary>
    /// <param name="view">搜尋結果的檢視描述。</param>
    /// <exception cref="ArgumentException"><paramref name="view"/> 不是搜尋結果（搜尋文字是空的）。</exception>
    public void Search(MailboxView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (!view.IsSearch)
        {
            throw new ArgumentException("The view must be a search result.", nameof(view));
        }

        IsOutboxShown = false;
        IsContactsShown = false;
        IsAssistantShown = false;
        IsCalendarShown = false;
        if (view == CurrentView)
        {
            return;
        }

        if (!CurrentView.IsSearch)
        {
            _backStack.Add(new BackEntry(BackEntryKind.SearchResults, CurrentView, Focus.TargetFor(Focus.LastContentRegion)));
        }

        SwitchTo(view);
    }

    /// <summary>
    /// 清單的已載入項目改變了：第一次載入、載入更多或即時變動。切換檢視後的第一次呼叫還原保存的狀態；
    /// 之後的呼叫依移除的原因調整選取。任何變動都不移動鍵盤焦點。
    /// </summary>
    /// <param name="items">已載入的全部項目，依清單順序排列。</param>
    /// <param name="removals">這次離開清單的項目與原因；沒有列出原因的項目視為其他來源。</param>
    public void SetItems(IReadOnlyList<ThreadId> items, IReadOnlyList<ThreadRemoval> removals)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(removals);
        SelectionSnapshot before = Snapshot();
        ThreadId? shown = _retained is null ? _selection.Single : null;
        if (_itemsLoaded)
        {
            _selection.Update(items, removals);
        }
        else
        {
            _selection.Reset(items, _pendingRestore);
            _pendingRestore = null;
            _itemsLoaded = true;
        }

        bool shownRemovedElsewhere = shown is { } thread
            && !_selection.Has(thread)
            && _selection.Count == 0
            && !removals.Any(removal => removal.Thread == thread && removal.Reason == RemovalReason.LocalAction);
        AfterSelectionChange(before, shownRemovedElsewhere ? shown : null);
    }

    /// <summary>外殼回報畫面上第一個可見的項目。</summary>
    public void SetScrollAnchor(ThreadId? thread) => _selection.SetScrollAnchor(thread);

    /// <summary>外殼回報閱讀區中有焦點的郵件；沒有郵件有焦點時傳入 <see langword="null"/>。</summary>
    public void SetFocusedMessage(MessageId? message) => _focusedMessage = message;

    /// <summary>點擊：只選取該項目，它同時成為錨點與前導項目。閱讀窗格不可見時接著開啟。</summary>
    public void Click(ThreadId thread)
    {
        Change(selection => selection.Click(thread));
        if (!IsReadingPaneVisible && _selection.Single == thread)
        {
            Open();
        }
    }

    /// <summary>
    /// 輔助技術的「選取」：只選取該項目（取代原本的選取），它同時成為錨點與前導項目。
    /// 與點擊不同的是閱讀窗格不可見時也不開啟：選取不應該帶使用者離開清單。
    /// </summary>
    public void SelectOnly(ThreadId thread) => Change(selection => selection.Click(thread));

    /// <summary>Ctrl 加點擊、勾選方塊：切換該項目是否在選取中，它同時成為錨點與前導項目。</summary>
    public void Toggle(ThreadId thread) => Change(selection => selection.Toggle(thread));

    /// <summary>Shift 加點擊：選取錨點到該項目的範圍，沒有錨點時從第一個項目開始；<paramref name="addToSelection"/> 對應同時按住 Ctrl。</summary>
    public void SelectRange(ThreadId thread, bool addToSelection) =>
        Change(selection => selection.SelectRange(thread, addToSelection));

    /// <summary>下方向鍵：只選取前導項目的下一個；沒有前導項目時選取第一個；已在最後時不變。</summary>
    public void SelectNext() => Change(selection => selection.Move(1));

    /// <summary>上方向鍵：只選取前導項目的上一個；沒有前導項目時選取最後一個；已在最前時不變。</summary>
    public void SelectPrevious() => Change(selection => selection.Move(-1));

    /// <summary>Shift 加下方向鍵：前導項目下移，選取變為錨點到前導項目的範圍。</summary>
    public void ExtendNext() => Change(selection => selection.Extend(1));

    /// <summary>Shift 加上方向鍵：前導項目上移，選取變為錨點到前導項目的範圍。</summary>
    public void ExtendPrevious() => Change(selection => selection.Extend(-1));

    /// <summary>Ctrl 加下方向鍵：只移動前導項目，選取與錨點不變。</summary>
    public void MoveLeadNext() => Change(selection => selection.MoveLead(1));

    /// <summary>Ctrl 加上方向鍵：只移動前導項目，選取與錨點不變。</summary>
    public void MoveLeadPrevious() => Change(selection => selection.MoveLead(-1));

    /// <summary>Ctrl 加空白鍵：切換前導項目是否在選取中，並以它為錨點。</summary>
    public void ToggleLead() => Change(selection => selection.ToggleLead());

    /// <summary>Home：如同方向鍵，目標是第一個項目；<paramref name="extend"/> 對應同時按住 Shift。</summary>
    public void SelectFirst(bool extend = false) => Change(selection => selection.JumpToEdge(-1, extend));

    /// <summary>End：如同方向鍵，目標是最後一個項目；<paramref name="extend"/> 對應同時按住 Shift。</summary>
    public void SelectLast(bool extend = false) => Change(selection => selection.JumpToEdge(1, extend));

    /// <summary>PageDown：如同方向鍵，目標是往下一頁的項目；一頁的項目數只有畫面知道，由呼叫端提供。</summary>
    public void PageDown(int pageSize, bool extend = false) => Change(selection => selection.Page(1, pageSize, extend));

    /// <summary>PageUp：如同方向鍵，目標是往上一頁的項目；一頁的項目數只有畫面知道，由呼叫端提供。</summary>
    public void PageUp(int pageSize, bool extend = false) => Change(selection => selection.Page(-1, pageSize, extend));

    /// <summary>Ctrl 加 A：選取所有已載入的項目，以第一個項目為錨點；前導項目不變，沒有時是第一個項目。</summary>
    public void SelectAll() => Change(selection => selection.SelectAll());

    /// <summary>收合：選取變為只含前導項目；沒有前導項目時清空。</summary>
    public void CollapseSelection() => Change(selection => selection.Collapse());

    /// <summary>在項目上按右鍵：項目在選取中時不變；不在時如同點擊，但不會開啟。</summary>
    public void ContextClick(ThreadId thread)
    {
        if (!_selection.Contains(thread))
        {
            Change(selection => selection.Click(thread));
        }
    }

    /// <summary>開始拖曳：項目在選取中時拖曳整個選取，否則只拖曳該項目；回傳依清單順序排列，選取不變。</summary>
    public IReadOnlyList<ThreadId> GetDragItems(ThreadId thread) => _selection.DragItems(thread);

    /// <summary>
    /// 開啟唯一選取的討論串；選取不是剛好一個時不做任何事。閱讀窗格可見時把焦點移到閱讀區；
    /// 不可見時在清單的位置顯示閱讀檢視並加入一筆返回紀錄。
    /// </summary>
    public void Open()
    {
        if (_selection.Count != 1)
        {
            return;
        }

        if (!IsReadingPaneVisible && !IsReadingViewOverList)
        {
            _backStack.Add(new BackEntry(BackEntryKind.ReadingView, null, null));
            IsReadingViewOverList = true;
            OnBackStackChanged();
        }

        Focus.Request(Focus.TargetFor(FocusRegion.Reading));
    }

    /// <summary>閱讀區的「下一個討論串」：如同下方向鍵改變選取，並留在閱讀檢視。</summary>
    public void NextConversation() => SelectNext();

    /// <summary>閱讀區的「上一個討論串」：如同上方向鍵改變選取，並留在閱讀檢視。</summary>
    public void PreviousConversation() => SelectPrevious();

    /// <summary>
    /// 返回：回到最近一次記錄的轉換之前。閱讀檢視回到清單並把焦點移回清單；
    /// 搜尋結果回到搜尋之前的檢視，還原當時的選取、前導項目、捲動位置與焦點。
    /// </summary>
    /// <returns>有可以返回的紀錄；顯示待寄匣、聯絡人或助手時一律為否（返回的紀錄屬於清單，不在畫面上）。</returns>
    public bool GoBack()
    {
        if (_backStack.Count == 0 || IsListReplaced)
        {
            return false;
        }

        BackEntry entry = _backStack[^1];
        if (entry.Kind == BackEntryKind.ReadingView)
        {
            _backStack.RemoveAt(_backStack.Count - 1);
            IsReadingViewOverList = false;
            OnBackStackChanged();
            Focus.Request(Focus.TargetFor(FocusRegion.List));
        }
        else
        {
            SwitchTo(entry.View!);
            Focus.Restore(entry.Focus!);
        }

        return true;
    }

    /// <summary>
    /// 取消或返回中屬於工作脈絡的部分：選取超過一個時收合；否則返回。
    /// 輸入法、彈出層、覆蓋介面與控制項的暫時狀態由外殼在呼叫之前處理。
    /// </summary>
    /// <returns>有處理這次按鍵；顯示待寄匣、聯絡人或助手時一律為否（選取與返回的紀錄屬於清單，不在畫面上）。</returns>
    public bool Escape()
    {
        if (IsListReplaced)
        {
            return false;
        }

        if (_selection.Count > 1)
        {
            CollapseSelection();
            return true;
        }

        return GoBack();
    }

    /// <summary>
    /// 以待寄匣取代清單與閱讀區。在清單位置開啟的閱讀檢視先關閉（與它的返回紀錄一起），回到清單時是清單本身。
    /// </summary>
    public void ShowOutbox()
    {
        if (IsOutboxShown)
        {
            return;
        }

        CloseReadingViewOverList();
        IsContactsShown = false;
        IsAssistantShown = false;
        IsCalendarShown = false;
        IsOutboxShown = true;
    }

    /// <summary>
    /// 以聯絡人取代清單與閱讀區（顯示中的待寄匣或助手隨之關閉）。在清單位置開啟的閱讀檢視先關閉（與它的返回紀錄一起），回到清單時是清單本身。
    /// </summary>
    public void ShowContacts()
    {
        if (IsContactsShown)
        {
            return;
        }

        CloseReadingViewOverList();
        IsOutboxShown = false;
        IsAssistantShown = false;
        IsCalendarShown = false;
        IsContactsShown = true;
    }

    /// <summary>
    /// 以「詢問信箱」助手取代清單與閱讀區（顯示中的待寄匣或聯絡人隨之關閉）。在清單位置開啟的閱讀檢視先關閉（與它的返回紀錄一起），
    /// 回到清單時是清單本身。
    /// </summary>
    public void ShowAssistant()
    {
        if (IsAssistantShown)
        {
            return;
        }

        CloseReadingViewOverList();
        IsOutboxShown = false;
        IsContactsShown = false;
        IsCalendarShown = false;
        IsAssistantShown = true;
    }

    /// <summary>
    /// 以行事曆取代清單與閱讀區（顯示中的待寄匣、聯絡人或助手隨之關閉）。在清單位置開啟的閱讀檢視先關閉（與它的返回紀錄一起），
    /// 回到清單時是清單本身。
    /// </summary>
    public void ShowCalendar()
    {
        if (IsCalendarShown)
        {
            return;
        }

        CloseReadingViewOverList();
        IsOutboxShown = false;
        IsContactsShown = false;
        IsAssistantShown = false;
        IsCalendarShown = true;
    }

    private void CloseReadingViewOverList()
    {
        if (IsReadingViewOverList)
        {
            _backStack.RemoveAll(entry => entry.Kind == BackEntryKind.ReadingView);
            IsReadingViewOverList = false;
            OnBackStackChanged();
        }
    }

    private void LeaveSearch()
    {
        BackEntry? entry = _backStack.FindLast(e => e.Kind == BackEntryKind.SearchResults);
        if (entry is not null)
        {
            SwitchTo(entry.View!);
            Focus.Restore(entry.Focus!);
        }
    }

    private void SwitchTo(MailboxView view)
    {
        SelectionSnapshot before = Snapshot();
        if (_itemsLoaded)
        {
            _saved[CurrentView] = _selection.Capture();
        }
        else if (_pendingRestore is not null)
        {
            // 還沒載入完就離開時，保留原本要還原的狀態，而不是以空的選取覆蓋它
            _saved[CurrentView] = _pendingRestore;
        }

        _pendingRestore = _saved.GetValueOrDefault(view);
        _itemsLoaded = false;
        _selection.Clear();
        _focusedMessage = null;

        // 搜尋結果的紀錄只在仍然是搜尋結果時有效；在清單位置開啟的閱讀檢視隨任何檢視切換關閉
        _backStack.RemoveAll(entry => entry.Kind == BackEntryKind.ReadingView || !view.IsSearch);
        IsReadingViewOverList = false;
        OnBackStackChanged();

        CurrentView = view;
        AfterSelectionChange(before, retain: null);
        OnPropertyChanged(nameof(CurrentView));
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnLayoutChanged()
    {
        OnPropertyChanged(nameof(IsReadingPaneVisible));

        // 閱讀窗格變為可見時，佔據清單位置的閱讀檢視改為顯示在窗格中，對應的返回紀錄移除
        if (IsReadingPaneVisible && IsReadingViewOverList)
        {
            _backStack.RemoveAll(entry => entry.Kind == BackEntryKind.ReadingView);
            IsReadingViewOverList = false;
            OnBackStackChanged();
        }

        UpdateRegionVisibility();
    }

    private void UpdateRegionVisibility()
    {
        Focus.SetLayoutVisible(FocusRegion.List, !IsReadingViewOverList);
        Focus.SetLayoutVisible(FocusRegion.Reading, IsReadingPaneVisible || IsReadingViewOverList);
    }

    private void OnBackStackChanged()
    {
        OnPropertyChanged(nameof(BackStack));
        OnPropertyChanged(nameof(CanGoBack));
    }

    private void Change(Action<ListSelection> action)
    {
        SelectionSnapshot before = Snapshot();
        action(_selection);
        AfterSelectionChange(before, retain: null);
    }

    private void AfterSelectionChange(SelectionSnapshot before, ThreadId? retain)
    {
        SelectionSnapshot after = Snapshot();
        if (after.Version != before.Version)
        {
            // 保留的內容與閱讀區中有焦點的郵件只維持到選取再次改變
            _retained = retain;
            _focusedMessage = null;
        }

        ReadingTarget = _retained is { } retained
            ? new ReadingTarget(ReadingTargetKind.Retained, retained)
            : _selection.Count switch
            {
                0 => ReadingTarget.Empty,
                1 => new ReadingTarget(ReadingTargetKind.Thread, _selection.Single),
                _ => new ReadingTarget(ReadingTargetKind.Batch),
            };

        if (after != before)
        {
            OnPropertyChanged(nameof(SelectionCount));
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private SelectionSnapshot Snapshot() => new(_selection.Version, _selection.Anchor, _selection.Lead, _selection.IsSelectAll);

    private readonly record struct SelectionSnapshot(int Version, ThreadId? Anchor, ThreadId? Lead, bool IsSelectAll);

    private sealed record BackEntry(BackEntryKind Kind, MailboxView? View, FocusTarget? Focus);
}
