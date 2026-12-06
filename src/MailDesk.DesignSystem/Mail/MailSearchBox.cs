using System.Collections;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using MailDesk.DesignSystem.Interaction;

namespace MailDesk.DesignSystem.Mail;

/// <summary>
/// 郵件搜尋欄：搜尋圖示、範圍 chip、條件 chip、文字輸入、進行中的指示、清除按鈕，以及下方的建議清單。
/// </summary>
/// <remarks>
/// <para>輸入法組字期間，<see cref="Text"/> 不更新，也不發出 <see cref="QueryChangedEvent"/> 與 <see cref="QuerySubmittedEvent"/>；
/// 組字完成後才以最終的文字更新並通知一次。<see cref="IsComposing"/> 回報目前是否在組字。</para>
/// <para>Esc 由呼叫端處理：元件以 <see cref="HasText"/> 回報目前有沒有文字，並提供 <see cref="Clear"/>；建議清單開啟時呼叫端先關閉它。</para>
/// <para>範圍與條件 chip 的內容由呼叫端以 <see cref="SearchChipItem"/> 提供；以關閉按鈕或退格鍵（文字游標在最前面時移除最後一個條件）
/// 移除時只發出通知，由呼叫端更新內容。範圍 chip 在搜尋欄有焦點、有文字或有條件時才顯示。</para>
/// <para>建議清單開啟時，上下鍵在建議之間移動（焦點留在文字輸入），Enter 採用選取的建議；沒有選取時 Enter 送出查詢。</para>
/// <para>設定 <see cref="DescribeLabel"/> 時在右側顯示「以描述搜尋」的按鈕，按下時只發出 <see cref="DescribeRequestedEvent"/>；
/// <see cref="DescribeUnavailableReason"/> 不是空的時按鈕的外觀是不可用的，工具提示說明原因；按下時仍然發出通知，由呼叫端說明。</para>
/// </remarks>
[TemplatePart(Name = InputPart, Type = typeof(TextBox))]
[TemplatePart(Name = ClearPart, Type = typeof(ButtonBase))]
[TemplatePart(Name = SuggestionsPart, Type = typeof(ListBox))]
[TemplatePart(Name = DescribePart, Type = typeof(ButtonBase))]
public sealed class MailSearchBox : Control
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text),
        typeof(string),
        typeof(MailSearchBox),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnTextChanged));

    public static readonly DependencyProperty PlaceholderTextProperty = DependencyProperty.Register(
        nameof(PlaceholderText), typeof(string), typeof(MailSearchBox), new PropertyMetadata(null));

    /// <summary>範圍 chip（例如「收件匣」「青嶼科技」），每個項目是 <see cref="SearchChipItem"/>。</summary>
    public static readonly DependencyProperty ScopesProperty = DependencyProperty.Register(
        nameof(Scopes), typeof(IEnumerable), typeof(MailSearchBox), new PropertyMetadata(null, OnScopesChanged));

    /// <summary>篩選與條件 chip（例如「未讀」「寄件者：王小明」），每個項目是 <see cref="SearchChipItem"/>。</summary>
    public static readonly DependencyProperty ConditionsProperty = DependencyProperty.Register(
        nameof(Conditions), typeof(IEnumerable), typeof(MailSearchBox), new PropertyMetadata(null, OnConditionsChanged));

    /// <summary>建議清單的項目；每個項目以 <see cref="object.ToString"/> 顯示。</summary>
    public static readonly DependencyProperty SuggestionsProperty = DependencyProperty.Register(
        nameof(Suggestions), typeof(IEnumerable), typeof(MailSearchBox), new PropertyMetadata(null, OnSuggestionsChanged));

    public static readonly DependencyProperty IsSuggestionListOpenProperty = DependencyProperty.Register(
        nameof(IsSuggestionListOpen),
        typeof(bool),
        typeof(MailSearchBox),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty IsBusyProperty = DependencyProperty.Register(
        nameof(IsBusy), typeof(bool), typeof(MailSearchBox), new PropertyMetadata(false));

    /// <summary>「以描述搜尋」按鈕的名稱與工具提示；為 <see langword="null"/> 時不顯示按鈕。</summary>
    public static readonly DependencyProperty DescribeLabelProperty = DependencyProperty.Register(
        nameof(DescribeLabel), typeof(string), typeof(MailSearchBox), new PropertyMetadata(null, OnDescribeChanged));

    /// <summary>「以描述搜尋」不可用的原因；不是空的時按鈕的外觀是不可用的，工具提示與輔助說明是這個原因。</summary>
    public static readonly DependencyProperty DescribeUnavailableReasonProperty = DependencyProperty.Register(
        nameof(DescribeUnavailableReason), typeof(string), typeof(MailSearchBox), new PropertyMetadata(null, OnDescribeChanged));

    private static readonly DependencyPropertyKey HasTextKey = DependencyProperty.RegisterReadOnly(
        nameof(HasText), typeof(bool), typeof(MailSearchBox), new PropertyMetadata(false));

    public static readonly DependencyProperty HasTextProperty = HasTextKey.DependencyProperty;

    private static readonly DependencyPropertyKey IsComposingKey = DependencyProperty.RegisterReadOnly(
        nameof(IsComposing), typeof(bool), typeof(MailSearchBox), new PropertyMetadata(false));

    /// <summary>輸入法正在組字。</summary>
    public static readonly DependencyProperty IsComposingProperty = IsComposingKey.DependencyProperty;

    private static readonly DependencyPropertyKey ShowsScopesKey = DependencyProperty.RegisterReadOnly(
        nameof(ShowsScopes), typeof(bool), typeof(MailSearchBox), new PropertyMetadata(false));

    /// <summary>顯示範圍 chip：搜尋欄有焦點、有文字或有條件時。</summary>
    public static readonly DependencyProperty ShowsScopesProperty = ShowsScopesKey.DependencyProperty;

    private static readonly DependencyPropertyKey ScopeNameKey = DependencyProperty.RegisterReadOnly(
        nameof(ScopeName), typeof(string), typeof(MailSearchBox), new PropertyMetadata(string.Empty));

    /// <summary>範圍 chip 群組的輔助名稱，例如「搜尋範圍：收件匣、青嶼科技」。</summary>
    public static readonly DependencyProperty ScopeNameProperty = ScopeNameKey.DependencyProperty;

    /// <summary>查詢文字改變（不含組字中的文字）。</summary>
    public static readonly RoutedEvent QueryChangedEvent = EventManager.RegisterRoutedEvent(
        nameof(QueryChanged), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(MailSearchBox));

    /// <summary>以 Enter 送出查詢（組字中按下的 Enter 屬於輸入法，不送出）。</summary>
    public static readonly RoutedEvent QuerySubmittedEvent = EventManager.RegisterRoutedEvent(
        nameof(QuerySubmitted), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(MailSearchBox));

    /// <summary>要移除一個範圍 chip；項目是 <see cref="SearchChipItem"/>。</summary>
    public static readonly RoutedEvent ScopeRemoveRequestedEvent = EventManager.RegisterRoutedEvent(
        nameof(ScopeRemoveRequested), RoutingStrategy.Bubble, typeof(EventHandler<ItemEventArgs>), typeof(MailSearchBox));

    /// <summary>要移除一個條件 chip；項目是 <see cref="SearchChipItem"/>。</summary>
    public static readonly RoutedEvent ConditionRemoveRequestedEvent = EventManager.RegisterRoutedEvent(
        nameof(ConditionRemoveRequested), RoutingStrategy.Bubble, typeof(EventHandler<ItemEventArgs>), typeof(MailSearchBox));

    public static readonly RoutedEvent SuggestionChosenEvent = EventManager.RegisterRoutedEvent(
        nameof(SuggestionChosen), RoutingStrategy.Bubble, typeof(EventHandler<ItemEventArgs>), typeof(MailSearchBox));

    /// <summary>按下「以描述搜尋」。</summary>
    public static readonly RoutedEvent DescribeRequestedEvent = EventManager.RegisterRoutedEvent(
        nameof(DescribeRequested), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(MailSearchBox));

    private const string InputPart = "PART_Input";
    private const string ClearPart = "PART_Clear";
    private const string SuggestionsPart = "PART_Suggestions";
    private const string DescribePart = "PART_Describe";

    private TextBox? _input;
    private ButtonBase? _clear;
    private ListBox? _suggestions;
    private ButtonBase? _describe;
    private bool _composing;
    private bool _synchronizing;

    public MailSearchBox() => AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnChipRemoveClick));

    public event RoutedEventHandler QueryChanged { add => AddHandler(QueryChangedEvent, value); remove => RemoveHandler(QueryChangedEvent, value); }

    public event RoutedEventHandler QuerySubmitted { add => AddHandler(QuerySubmittedEvent, value); remove => RemoveHandler(QuerySubmittedEvent, value); }

    public event EventHandler<ItemEventArgs> ScopeRemoveRequested
    {
        add => AddHandler(ScopeRemoveRequestedEvent, value);
        remove => RemoveHandler(ScopeRemoveRequestedEvent, value);
    }

    public event EventHandler<ItemEventArgs> ConditionRemoveRequested
    {
        add => AddHandler(ConditionRemoveRequestedEvent, value);
        remove => RemoveHandler(ConditionRemoveRequestedEvent, value);
    }

    public event EventHandler<ItemEventArgs> SuggestionChosen { add => AddHandler(SuggestionChosenEvent, value); remove => RemoveHandler(SuggestionChosenEvent, value); }

    public event RoutedEventHandler DescribeRequested { add => AddHandler(DescribeRequestedEvent, value); remove => RemoveHandler(DescribeRequestedEvent, value); }

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }

    public string? PlaceholderText { get => (string?)GetValue(PlaceholderTextProperty); set => SetValue(PlaceholderTextProperty, value); }

    public IEnumerable? Scopes { get => (IEnumerable?)GetValue(ScopesProperty); set => SetValue(ScopesProperty, value); }

    public IEnumerable? Conditions { get => (IEnumerable?)GetValue(ConditionsProperty); set => SetValue(ConditionsProperty, value); }

    public IEnumerable? Suggestions { get => (IEnumerable?)GetValue(SuggestionsProperty); set => SetValue(SuggestionsProperty, value); }

    public bool IsSuggestionListOpen { get => (bool)GetValue(IsSuggestionListOpenProperty); set => SetValue(IsSuggestionListOpenProperty, value); }

    public bool IsBusy { get => (bool)GetValue(IsBusyProperty); set => SetValue(IsBusyProperty, value); }

    public string? DescribeLabel { get => (string?)GetValue(DescribeLabelProperty); set => SetValue(DescribeLabelProperty, value); }

    public string? DescribeUnavailableReason { get => (string?)GetValue(DescribeUnavailableReasonProperty); set => SetValue(DescribeUnavailableReasonProperty, value); }

    /// <summary>目前有沒有查詢文字；呼叫端以它決定 Esc 是清除文字還是離開搜尋欄。</summary>
    public bool HasText => (bool)GetValue(HasTextProperty);

    public bool IsComposing => (bool)GetValue(IsComposingProperty);

    public bool ShowsScopes => (bool)GetValue(ShowsScopesProperty);

    public string ScopeName
    {
        get => (string)GetValue(ScopeNameProperty);
        private set => SetValue(ScopeNameKey, value);
    }

    /// <summary>清除查詢文字並發出 <see cref="QueryChangedEvent"/>；鍵盤焦點留在原處。</summary>
    public void Clear()
    {
        if (_input is null)
        {
            Text = string.Empty;
            return;
        }

        SetComposing(false);
        _input.Clear();
    }

    public override void OnApplyTemplate()
    {
        if (_input is not null)
        {
            _input.TextChanged -= OnInputTextChanged;
            _input.PreviewKeyDown -= OnInputPreviewKeyDown;
            _input.GotKeyboardFocus -= OnInputGotKeyboardFocus;
            _input.LostKeyboardFocus -= OnInputLostKeyboardFocus;
            TextCompositionManager.RemovePreviewTextInputStartHandler(_input, OnCompositionStarted);
            _input.RemoveHandler(TextCompositionManager.TextInputEvent, new TextCompositionEventHandler(OnCompositionCompleted));
        }

        if (_clear is not null)
        {
            _clear.Click -= OnClearClick;
        }

        if (_suggestions is not null)
        {
            _suggestions.PreviewKeyDown -= OnSuggestionsKeyDown;
            _suggestions.MouseLeftButtonUp -= OnSuggestionsMouseUp;
        }

        if (_describe is not null)
        {
            _describe.Click -= OnDescribeClick;
        }

        base.OnApplyTemplate();
        _input = GetTemplateChild(InputPart) as TextBox;
        _clear = GetTemplateChild(ClearPart) as ButtonBase;
        _suggestions = GetTemplateChild(SuggestionsPart) as ListBox;
        _describe = GetTemplateChild(DescribePart) as ButtonBase;

        if (_input is not null)
        {
            _input.Text = Text;
            _input.TextChanged += OnInputTextChanged;
            _input.PreviewKeyDown += OnInputPreviewKeyDown;
            _input.GotKeyboardFocus += OnInputGotKeyboardFocus;
            _input.LostKeyboardFocus += OnInputLostKeyboardFocus;

            // 組字從 TextInputStart 開始，到 TextInput 結束。文字框在 TextInput 的類別處理常式中插入文字並把事件標為已處理，
            // 所以這裡要接收已處理的事件，才能在最終文字已經寫入之後同步
            TextCompositionManager.AddPreviewTextInputStartHandler(_input, OnCompositionStarted);
            _input.AddHandler(TextCompositionManager.TextInputEvent, new TextCompositionEventHandler(OnCompositionCompleted), handledEventsToo: true);
        }

        if (_clear is not null)
        {
            _clear.Click += OnClearClick;
        }

        if (_suggestions is not null)
        {
            _suggestions.PreviewKeyDown += OnSuggestionsKeyDown;
            _suggestions.MouseLeftButtonUp += OnSuggestionsMouseUp;
        }

        if (_describe is not null)
        {
            _describe.Click += OnDescribeClick;
        }

        UpdateShowsScopes();
        UpdateDescribe();
    }

    protected override void OnIsKeyboardFocusWithinChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnIsKeyboardFocusWithinChanged(e);
        UpdateShowsScopes();
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);

        // 呼叫端把焦點移到搜尋欄本身時，轉給文字輸入
        if (ReferenceEquals(e.NewFocus, this))
        {
            _input?.Focus();
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new NamedAutomationPeer(this, AutomationControlType.Group, () => MailStrings.SearchInput);

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var box = (MailSearchBox)d;
        string text = (string?)e.NewValue ?? string.Empty;
        box.SetValue(HasTextKey, text.Length > 0);
        box.UpdateShowsScopes();

        // 呼叫端直接設定的文字寫回輸入框；這不是使用者的查詢變更，所以不發出通知。
        // 文字游標放在結尾，採用欄位名稱的補全之後可以直接接著輸入值
        if (!box._synchronizing && box._input is not null && box._input.Text != text)
        {
            box._synchronizing = true;
            box._input.Text = text;
            box._input.CaretIndex = text.Length;
            box._synchronizing = false;
        }
    }

    private static void OnScopesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // 範圍 chip 的群組名稱說明搜尋的範圍，例如「搜尋範圍：收件匣、青嶼科技」
        IEnumerable<string?> labels = (e.NewValue as IEnumerable)?.OfType<SearchChipItem>().Select(item => item.Label) ?? [];
        ((MailSearchBox)d).ScopeName = MailStrings.Format("SearchScope", MailStrings.Join(labels));
    }

    private static void OnConditionsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((MailSearchBox)d).UpdateShowsScopes();

    private static void OnDescribeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((MailSearchBox)d).UpdateDescribe();

    private static void OnSuggestionsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var box = (MailSearchBox)d;
        if (box._suggestions is not null)
        {
            box._suggestions.SelectedIndex = -1;
        }

        if (box._input?.IsKeyboardFocused == true)
        {
            box.IsSuggestionListOpen = box.HasSuggestions;
        }
    }

    private bool HasSuggestions => Suggestions?.Cast<object>().Any() == true;

    private void UpdateShowsScopes() =>
        SetValue(ShowsScopesKey, IsKeyboardFocusWithin || HasText || Conditions?.Cast<object>().Any() == true);

    private void OnCompositionStarted(object sender, TextCompositionEventArgs e) => SetComposing(true);

    private void OnCompositionCompleted(object sender, TextCompositionEventArgs e)
    {
        SetComposing(false);
        CommitInput();
    }

    private void SetComposing(bool composing)
    {
        _composing = composing;
        SetValue(IsComposingKey, composing);
    }

    private void OnInputTextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_synchronizing && !_composing)
        {
            CommitInput();
        }
    }

    private void CommitInput()
    {
        if (_input is null || _input.Text == Text)
        {
            return;
        }

        _synchronizing = true;
        Text = _input.Text;
        _synchronizing = false;
        RaiseEvent(new RoutedEventArgs(QueryChangedEvent, this));
    }

    private void OnInputPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 組字中的按鍵由輸入法處理（按鍵會以 ImeProcessed 送達），這裡只處理一般按鍵
        if (_composing || _input is null)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Enter when IsSuggestionListOpen && _suggestions?.SelectedItem is { } chosen:
                ChooseSuggestion(chosen);
                e.Handled = true;
                break;
            case Key.Enter:
                CommitInput();
                IsSuggestionListOpen = false;
                RaiseEvent(new RoutedEventArgs(QuerySubmittedEvent, this));
                e.Handled = true;
                break;
            case Key.Back when _input.CaretIndex == 0 && _input.SelectionLength == 0 && LastCondition() is { } condition:
                RaiseEvent(new ItemEventArgs(ConditionRemoveRequestedEvent, condition));
                e.Handled = true;
                break;
            case Key.Down or Key.Up when IsSuggestionListOpen && _suggestions is { Items.Count: > 0 } list:
                MoveSuggestion(list, e.Key == Key.Down ? 1 : -1);
                e.Handled = true;
                break;
        }
    }

    /// <summary>在建議之間移動選取，焦點留在文字輸入；越過兩端時回到另一端。</summary>
    private static void MoveSuggestion(ListBox list, int delta)
    {
        int count = list.Items.Count;
        int index = list.SelectedIndex < 0
            ? (delta > 0 ? 0 : count - 1)
            : (list.SelectedIndex + delta + count) % count;
        list.SelectedIndex = index;
        list.ScrollIntoView(list.Items[index]);
    }

    /// <summary>最後一個條件；它不能移除時沒有。</summary>
    private object? LastCondition() =>
        Conditions?.Cast<object>().LastOrDefault() is { } last && last is not SearchChipItem { IsRemovable: false } ? last : null;

    private void OnInputGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (HasSuggestions)
        {
            IsSuggestionListOpen = true;
        }
    }

    private void OnInputLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // 離開輸入框時組字一定已經結束（完成或取消）；以輸入框目前的文字為準
        if (_composing)
        {
            SetComposing(false);
            CommitInput();
        }

        // 焦點移到建議清單時保持開啟，移到其他地方時關閉
        if (e.NewFocus is not DependencyObject target || _suggestions is null || !_suggestions.IsAncestorOf(target))
        {
            IsSuggestionListOpen = false;
        }
    }

    private void OnSuggestionsKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _suggestions?.SelectedItem is { } item)
        {
            ChooseSuggestion(item);
            e.Handled = true;
        }
    }

    private void OnSuggestionsMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_suggestions?.SelectedItem is { } item)
        {
            ChooseSuggestion(item);
        }
    }

    private void ChooseSuggestion(object item)
    {
        IsSuggestionListOpen = false;
        _input?.Focus();
        RaiseEvent(new ItemEventArgs(SuggestionChosenEvent, item));
    }

    private void OnClearClick(object sender, RoutedEventArgs e) => Clear();

    /// <summary>
    /// 「以描述搜尋」按鈕：沒有名稱時隱藏。不可用時以 <see cref="Availability.ReasonProperty"/> 標示（外觀不可用、工具提示與輔助說明是原因），
    /// 但仍然可以按下：由呼叫端的命令系統回應並說明原因。
    /// </summary>
    private void UpdateDescribe()
    {
        if (_describe is null)
        {
            return;
        }

        string? label = DescribeLabel;
        _describe.Visibility = label is null ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(_describe, label ?? string.Empty);
        Availability.SetReason(_describe, DescribeUnavailableReason);
    }

    private void OnDescribeClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        RaiseEvent(new RoutedEventArgs(DescribeRequestedEvent, this));
    }

    private void OnChipRemoveClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not FrameworkElement { Name: SearchChip.RemovePart, DataContext: { } chip })
        {
            return;
        }

        e.Handled = true;
        bool isScope = Scopes?.Cast<object>().Contains(chip) == true;
        RaiseEvent(new ItemEventArgs(isScope ? ScopeRemoveRequestedEvent : ConditionRemoveRequestedEvent, chip));
    }
}
