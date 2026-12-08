using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Compose.Recipients;

/// <summary>收件者欄位處理的按鍵；其他按鍵照常交給文字輸入。</summary>
public enum RecipientKey
{
    Enter,
    Tab,
    Backspace,
    Delete,
    Left,
    Right,
    Up,
    Down,
    Escape,
    F2,
}

/// <summary>
/// 一個收件者欄位（收件者、副本或密件副本）：位址標記、輸入中的文字、標記的選取與自動完成。
/// 由 <see cref="RecipientFieldsViewModel"/> 建立；同一個位址（不分大小寫）在三個欄位中最多出現一次，
/// 加入時從其他欄位移除。
/// </summary>
/// <remarks>
/// <para>
/// 介面把文字輸入的內容寫入 <see cref="InputText"/>、把按鍵交給 <see cref="HandleKey"/>、失去焦點時呼叫
/// <see cref="CommitInput"/>。輸入法組字期間介面把 <see cref="IsComposing"/> 設為是：這段期間不斷詞、不查詢自動完成，
/// 按鍵一律不處理（交給輸入法），組字結束後才依最後的文字處理。
/// </para>
/// <para>
/// 鍵盤焦點：<see cref="FocusedToken"/> 不是 <see langword="null"/> 時，焦點應該在那個標記上（輔助技術才會讀出它）；
/// 是 <see langword="null"/> 時在文字輸入。介面只在欄位已經擁有焦點時依它移動焦點，資料變動不搶走其他地方的焦點。
/// </para>
/// </remarks>
public sealed class RecipientFieldViewModel : ObservableObject
{
    private readonly RecipientFieldsViewModel _owner;
    private readonly ObservableCollection<RecipientToken> _tokens = [];
    private string _inputText = string.Empty;
    private bool _isComposing;
    private bool _changedWhileComposing;
    private int _anchor = -1;
    private int _focus = -1;
    private int? _insertAt;

    internal RecipientFieldViewModel(RecipientFieldsViewModel owner, RecipientFieldKind kind, RecipientAutocompleteViewModel suggestions)
    {
        _owner = owner;
        Kind = kind;
        Suggestions = suggestions;
        Tokens = new ReadOnlyObservableCollection<RecipientToken>(_tokens);
    }

    /// <summary>欄位內容改變：加入、移除或取代標記。輸入中的文字與選取的改變不算。</summary>
    public event EventHandler<RecipientsChangedEventArgs>? Changed;

    public RecipientFieldKind Kind { get; }

    /// <summary>欄位名稱，例如「收件者」；也是欄位的輔助名稱。</summary>
    public string Label => RecipientStrings.Get("Field." + Kind);

    /// <summary>位址標記，依加入的順序。</summary>
    public ReadOnlyObservableCollection<RecipientToken> Tokens { get; }

    /// <summary>目前的位址，依標記的順序；草稿保存的就是它。不合法的標記也包含在內（原文）。</summary>
    public IReadOnlyList<EmailAddress> Addresses => [.. _tokens.Select(token => token.ToEmailAddress())];

    /// <summary>這個欄位的自動完成。</summary>
    public RecipientAutocompleteViewModel Suggestions { get; }

    /// <summary>
    /// 文字輸入的內容（不含組字中的文字）。輸入 <c>,</c>、<c>;</c> 或換行時把它之前的文字轉為標記；
    /// 文字是一個合法的位址而且以空白結尾時整段轉為標記。剩下的文字留在輸入中並查詢自動完成。
    /// </summary>
    public string InputText
    {
        get => _inputText;
        set
        {
            if (!SetProperty(ref _inputText, value ?? string.Empty))
            {
                return;
            }

            if (IsComposing)
            {
                _changedWhileComposing = true;
            }
            else
            {
                ProcessInput();
            }
        }
    }

    /// <summary>輸入法正在組字。組字期間文字有改變時，組字結束（設回否）後依最後的文字斷詞並查詢自動完成。</summary>
    public bool IsComposing
    {
        get => _isComposing;
        set
        {
            // 介面可能在每一次輸入都經過一次「組字」（一般按鍵也是開始後立即完成），文字沒有在組字中改變時不重新處理
            if (SetProperty(ref _isComposing, value) && !value && _changedWhileComposing)
            {
                _changedWhileComposing = false;
                ProcessInput();
            }
        }
    }

    /// <summary>選取範圍中鍵盤焦點所在的一端；沒有選取時是 <see langword="null"/>，焦點應該在文字輸入。</summary>
    public RecipientToken? FocusedToken => _focus >= 0 && _focus < _tokens.Count ? _tokens[_focus] : null;

    /// <summary>選取的標記，依標記的順序。</summary>
    public IReadOnlyList<RecipientToken> SelectedTokens => [.. _tokens.Where(token => token.IsSelected)];

    public bool HasSelection => _focus >= 0;

    /// <summary>以程式設定整個欄位（例如開啟草稿時）；清除輸入中的文字與選取。同一個位址只保留第一次出現的。</summary>
    public void SetAll(IEnumerable<EmailAddress> addresses) => SetAll(addresses, RecipientChangeSource.Program);

    /// <summary>以位址取代整個欄位；<paramref name="source"/> 是變動的來源（復原群組的加入是使用者的變動）。</summary>
    internal void SetAll(IEnumerable<EmailAddress> addresses, RecipientChangeSource source)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        ClearSelection();
        _insertAt = null;
        _tokens.Clear();
        SetInputSilently(string.Empty);
        Suggestions.Close();
        Insert(addresses.Select(RecipientToken.From), source, raiseIfUnchanged: true);
    }

    /// <summary>在最後加入位址；已在這個欄位中的略過，在其他欄位中的從那裡移除。</summary>
    public void Add(IEnumerable<EmailAddress> addresses, RecipientChangeSource source = RecipientChangeSource.Program)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        Insert(addresses.Select(RecipientToken.From), source);
    }

    /// <summary>移除一個標記；標記不在這個欄位中時傳回 <see langword="false"/>。</summary>
    public bool Remove(RecipientToken token, RecipientChangeSource source = RecipientChangeSource.Program)
    {
        ArgumentNullException.ThrowIfNull(token);
        int index = _tokens.IndexOf(token);
        if (index < 0)
        {
            return false;
        }

        ClearSelection();
        RemoveAt(index);
        RaiseChanged(source);
        return true;
    }

    /// <summary>以零到多個位址取代一個標記，放在原來的位置；標記不在這個欄位中時不做任何事。</summary>
    public void Replace(RecipientToken token, IEnumerable<EmailAddress> addresses, RecipientChangeSource source = RecipientChangeSource.Program)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(addresses);
        int index = _tokens.IndexOf(token);
        if (index < 0)
        {
            return;
        }

        ClearSelection();
        RemoveAt(index);
        _insertAt = index;
        Insert(addresses.Select(RecipientToken.From), source, raiseIfUnchanged: true);
        _insertAt = null;
    }

    /// <summary>
    /// 把輸入中的文字轉為標記（Enter、Tab、失去焦點）；有選取的自動完成項目時改為採用它。
    /// 無法解析的片段成為不合法的標記。
    /// </summary>
    public void CommitInput()
    {
        if (Suggestions.Selected is { } suggestion)
        {
            AdoptSuggestion(suggestion);
            return;
        }

        Suggestions.Close();
        if (InputText.Trim().Length > 0)
        {
            string text = InputText;
            SetInputSilently(string.Empty);
            InsertParsed(text);
        }
        else if (InputText.Length > 0)
        {
            SetInputSilently(string.Empty);
        }

        _insertAt = null;
    }

    /// <summary>
    /// 採用一個自動完成的建議：取代輸入中的文字，成為一個標記。群組的建議展開為每位成員的主要位址，整組以一個動作加入
    /// （<see cref="RecipientFieldsViewModel.GroupAdded"/> 提供一次復原）；展開完成之前 <see cref="CurrentExpansion"/> 尚未完成。
    /// </summary>
    public void AdoptSuggestion(RecipientSuggestionItem suggestion)
    {
        ArgumentNullException.ThrowIfNull(suggestion);
        Suggestions.Close();
        SetInputSilently(string.Empty);
        if (suggestion.Group is { } group)
        {
            CurrentExpansion = _owner.ExpandGroupAsync(this, group);
            return;
        }

        Insert([RecipientToken.From(new EmailAddress(suggestion.DisplayName, suggestion.Address))], RecipientChangeSource.User);
        _insertAt = null;
    }

    /// <summary>最近一次群組的展開；供呼叫端等待，這個工作本身不會失敗。</summary>
    public Task CurrentExpansion { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// 處理一個按鍵，傳回是否已處理；未處理的按鍵交給文字輸入或焦點移動。組字中一律不處理。
    /// </summary>
    /// <param name="key">按鍵。</param>
    /// <param name="shift">是否按住 Shift（左右鍵延伸選取）。</param>
    /// <param name="caretAtStart">文字游標在輸入的最前面而且沒有選取文字。</param>
    public bool HandleKey(RecipientKey key, bool shift, bool caretAtStart)
    {
        if (IsComposing)
        {
            return false;
        }

        switch (key)
        {
            case RecipientKey.Up or RecipientKey.Down when Suggestions.IsOpen:
                Suggestions.Move(key == RecipientKey.Down ? 1 : -1);
                return true;
            case RecipientKey.Escape when Suggestions.IsOpen:
                Suggestions.Close();
                return true;
            case RecipientKey.Escape when HasSelection:
                ClearSelection();
                return true;
            case RecipientKey.Enter when Suggestions.Selected is not null || InputText.Trim().Length > 0:
                CommitInput();
                return true;
            case RecipientKey.Tab when Suggestions.Selected is not null:
                CommitInput();
                return true;
            case RecipientKey.Tab:
                // 輸入的文字轉為標記之後，焦點照常移到下一個欄位
                CommitInput();
                ClearSelection();
                return false;
            case RecipientKey.Backspace or RecipientKey.Delete when HasSelection:
                RemoveSelected();
                return true;
            case RecipientKey.Backspace when caretAtStart && _tokens.Count > 0:
                SelectRange(_tokens.Count - 1, _tokens.Count - 1);
                return true;
            case RecipientKey.Backspace when caretAtStart && InputText.Length == 0:
                return _owner.TryCollapse(Kind);
            case RecipientKey.Left when HasSelection:
                MoveFocus(-1, shift);
                return true;
            case RecipientKey.Left when caretAtStart && _tokens.Count > 0:
                SelectRange(_tokens.Count - 1, _tokens.Count - 1);
                return true;
            case RecipientKey.Right when HasSelection && _focus == _tokens.Count - 1 && !shift:
                ClearSelection();
                return true;
            case RecipientKey.Right when HasSelection:
                MoveFocus(1, shift);
                return true;
            case RecipientKey.F2 when FocusedToken is { } token:
                Edit(token);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// 貼上的文字：含有分隔字元或換行、或整段是一個合法的位址時，依解析加入標記並傳回 <see langword="true"/>；
    /// 否則傳回 <see langword="false"/>，由文字輸入照常插入（例如貼上名字的一部分再繼續輸入）。
    /// </summary>
    public bool Paste(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        IReadOnlyList<AddressToken> parsed = AddressParser.Parse(text);
        if (parsed.Count == 0 || (RecipientText.LastSeparator(text) < 0 && !(parsed.Count == 1 && parsed[0].IsValid)))
        {
            return false;
        }

        ClearSelection();
        Insert(parsed.Select(RecipientToken.From), RecipientChangeSource.User);
        return true;
    }

    /// <summary>貼上應用程式內複製的標記（自訂剪貼簿格式），名稱照原樣保留。</summary>
    public void PasteRecipients(IEnumerable<EmailAddress> addresses)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        ClearSelection();
        Insert(addresses.Select(RecipientToken.From), RecipientChangeSource.User);
    }

    /// <summary>以滑鼠選取標記；<paramref name="extend"/> 時從錨點延伸到它（Shift 加點擊）。</summary>
    public void Select(RecipientToken token, bool extend)
    {
        ArgumentNullException.ThrowIfNull(token);
        int index = _tokens.IndexOf(token);
        if (index >= 0)
        {
            SelectRange(extend && _anchor >= 0 ? _anchor : index, index);
        }
    }

    /// <summary>取消標記的選取；焦點回到文字輸入。</summary>
    public void ClearSelection()
    {
        if (_focus < 0 && _anchor < 0)
        {
            return;
        }

        SelectRange(-1, -1);
    }

    /// <summary>
    /// 編輯一個標記（F2、雙擊、右鍵選單或輔助技術的叫用）：把它移出欄位，文字放進輸入讓使用者修改；
    /// 完成時（Enter、Tab、失去焦點）的結果放回原來的位置，可以拆成多個標記。
    /// 輸入中原本的文字先轉為標記。
    /// </summary>
    public void Edit(RecipientToken token)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (!_tokens.Contains(token))
        {
            return;
        }

        CommitInput();
        int index = _tokens.IndexOf(token);
        ClearSelection();
        RemoveAt(index);
        RaiseChanged(RecipientChangeSource.User);
        _insertAt = index;
        SetInputSilently(RecipientText.Format(token.ToEmailAddress()));
    }

    /// <summary>移除選取的標記（Backspace、Delete）；焦點回到文字輸入。</summary>
    public void RemoveSelected()
    {
        List<RecipientToken> selected = [.. SelectedTokens];
        if (selected.Count == 0)
        {
            return;
        }

        ClearSelection();
        foreach (RecipientToken token in selected)
        {
            RemoveAt(_tokens.IndexOf(token));
        }

        RaiseChanged(RecipientChangeSource.User);
    }

    internal bool Contains(string address) => _tokens.Any(token => token.SameAddress(address));

    /// <summary>另一個欄位加入了這個位址：從這裡移除。</summary>
    internal void RemoveForUniqueness(string address, RecipientChangeSource source)
    {
        int index = IndexOf(address);
        if (index < 0)
        {
            return;
        }

        ClearSelection();
        RemoveAt(index);
        RaiseChanged(source);
    }

    /// <summary>拖曳移動：標記已由另一個欄位移除，這裡在最後加入同一個位址。</summary>
    internal void InsertMoved(RecipientToken token) => Insert([RecipientToken.From(token.ToEmailAddress())], RecipientChangeSource.User);

    private int IndexOf(string address)
    {
        for (int index = 0; index < _tokens.Count; index++)
        {
            if (_tokens[index].SameAddress(address))
            {
                return index;
            }
        }

        return -1;
    }

    private void ProcessInput()
    {
        string text = _inputText;
        int separator = RecipientText.LastSeparator(text);
        if (separator >= 0)
        {
            SetInputSilently(text[(separator + 1)..].TrimStart());
            InsertParsed(text[..separator]);
        }
        else if (text.Length > 0 && char.IsWhiteSpace(text[^1])
            && AddressParser.Parse(text) is [{ IsValid: true }])
        {
            SetInputSilently(string.Empty);
            InsertParsed(text);
        }

        Suggestions.Update(_inputText);
    }

    private void InsertParsed(string text)
    {
        Insert(AddressParser.Parse(text).Select(RecipientToken.From), RecipientChangeSource.User);
        if (_inputText.Length == 0)
        {
            _insertAt = null;
        }
    }

    private void Insert(IEnumerable<RecipientToken> tokens, RecipientChangeSource source, bool raiseIfUnchanged = false)
    {
        bool changed = false;
        foreach (RecipientToken token in tokens)
        {
            if (token.Address.Length == 0 || Contains(token.Address))
            {
                continue;
            }

            _owner.RemoveFromOtherFields(this, token.Address, source);
            int index = _insertAt is { } at && at <= _tokens.Count ? at : _tokens.Count;
            if (_insertAt is not null)
            {
                _insertAt = index + 1;
            }

            if (_focus >= index || _anchor >= index)
            {
                ClearSelection();
            }

            _tokens.Insert(index, token);
            changed = true;
        }

        if (changed || raiseIfUnchanged)
        {
            RaiseChanged(source);
        }
    }

    private void RemoveAt(int index)
    {
        _tokens.RemoveAt(index);
        if (_insertAt is { } at && at > index)
        {
            _insertAt = at - 1;
        }
    }

    private void MoveFocus(int delta, bool extend)
    {
        int focus = Math.Clamp(_focus + delta, 0, _tokens.Count - 1);
        SelectRange(extend ? _anchor : focus, focus);
    }

    private void SelectRange(int anchor, int focus)
    {
        RecipientToken? before = FocusedToken;
        _anchor = anchor;
        _focus = focus;
        int low = Math.Min(anchor, focus);
        int high = Math.Max(anchor, focus);
        for (int index = 0; index < _tokens.Count; index++)
        {
            _tokens[index].IsSelected = focus >= 0 && index >= low && index <= high;
        }

        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectedTokens));
        if (!ReferenceEquals(before, FocusedToken))
        {
            OnPropertyChanged(nameof(FocusedToken));
        }
    }

    /// <summary>改變輸入的文字但不再斷詞與查詢（斷詞剩下的文字、編輯時放入的文字、清空）。</summary>
    private void SetInputSilently(string text)
    {
        if (_inputText != text)
        {
            _inputText = text;
            OnPropertyChanged(nameof(InputText));
        }
    }

    private void RaiseChanged(RecipientChangeSource source)
    {
        OnPropertyChanged(nameof(Addresses));
        Changed?.Invoke(this, new RecipientsChangedEventArgs(Kind, source));
    }
}
