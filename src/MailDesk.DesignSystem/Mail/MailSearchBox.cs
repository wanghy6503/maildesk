using System.Collections;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace MailDesk.DesignSystem.Mail;

/// <summary>
/// 郵件搜尋欄：搜尋圖示、範圍標記、條件標記、文字輸入、進行中的指示、清除按鈕，以及下方的建議清單。
/// </summary>
/// <remarks>
/// <para>輸入法組字期間，<see cref="Text"/> 不更新，也不發出 <see cref="QueryChangedEvent"/> 與 <see cref="QuerySubmittedEvent"/>；
/// 組字完成後才以最終的文字更新並通知一次。</para>
/// <para>Esc 由呼叫端處理：元件以 <see cref="HasText"/> 回報目前有沒有文字，並提供 <see cref="Clear"/>。</para>
/// <para>範圍與條件標記的內容由呼叫端提供；點擊範圍標記、以退格鍵或關閉按鈕移除條件時只發出通知，由呼叫端更新內容。</para>
/// </remarks>
[TemplatePart(Name = InputPart, Type = typeof(TextBox))]
[TemplatePart(Name = ScopePart, Type = typeof(ButtonBase))]
[TemplatePart(Name = ClearPart, Type = typeof(ButtonBase))]
[TemplatePart(Name = SuggestionsPart, Type = typeof(ListBox))]
public sealed class MailSearchBox : Control
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text),
        typeof(string),
        typeof(MailSearchBox),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnTextChanged));

    public static readonly DependencyProperty PlaceholderTextProperty = DependencyProperty.Register(
        nameof(PlaceholderText), typeof(string), typeof(MailSearchBox), new PropertyMetadata(null));

    /// <summary>目前搜尋範圍的名稱，例如「收件匣」；空白時不顯示範圍標記。</summary>
    public static readonly DependencyProperty ScopeTextProperty = DependencyProperty.Register(
        nameof(ScopeText), typeof(string), typeof(MailSearchBox), new PropertyMetadata(null, OnScopeTextChanged));

    /// <summary>條件標記，例如「寄件者：王小明」；每個項目以 <see cref="object.ToString"/> 顯示。</summary>
    public static readonly DependencyProperty ConditionsProperty = DependencyProperty.Register(
        nameof(Conditions), typeof(IEnumerable), typeof(MailSearchBox), new PropertyMetadata(null));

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

    private static readonly DependencyPropertyKey HasTextKey = DependencyProperty.RegisterReadOnly(
        nameof(HasText), typeof(bool), typeof(MailSearchBox), new PropertyMetadata(false));

    public static readonly DependencyProperty HasTextProperty = HasTextKey.DependencyProperty;

    /// <summary>查詢文字改變（不含組字中的文字）。</summary>
    public static readonly RoutedEvent QueryChangedEvent = EventManager.RegisterRoutedEvent(
        nameof(QueryChanged), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(MailSearchBox));

    /// <summary>以 Enter 送出查詢（組字中按下的 Enter 屬於輸入法，不送出）。</summary>
    public static readonly RoutedEvent QuerySubmittedEvent = EventManager.RegisterRoutedEvent(
        nameof(QuerySubmitted), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(MailSearchBox));

    public static readonly RoutedEvent ScopeRequestedEvent = EventManager.RegisterRoutedEvent(
        nameof(ScopeRequested), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(MailSearchBox));

    public static readonly RoutedEvent ConditionRemoveRequestedEvent = EventManager.RegisterRoutedEvent(
        nameof(ConditionRemoveRequested), RoutingStrategy.Bubble, typeof(EventHandler<ItemEventArgs>), typeof(MailSearchBox));

    public static readonly RoutedEvent SuggestionChosenEvent = EventManager.RegisterRoutedEvent(
        nameof(SuggestionChosen), RoutingStrategy.Bubble, typeof(EventHandler<ItemEventArgs>), typeof(MailSearchBox));

    private const string InputPart = "PART_Input";
    private const string ScopePart = "PART_Scope";
    private const string ClearPart = "PART_Clear";
    private const string SuggestionsPart = "PART_Suggestions";

    /// <summary>條件標記上的關閉按鈕名稱；按鈕的資料內容是它所屬的條件。</summary>
    private const string RemoveConditionButton = "RemoveCondition";

    private TextBox? _input;
    private ButtonBase? _scope;
    private ButtonBase? _clear;
    private ListBox? _suggestions;
    private bool _composing;
    private bool _synchronizing;

    public MailSearchBox() => AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnConditionRemoveClick));

    public event RoutedEventHandler QueryChanged { add => AddHandler(QueryChangedEvent, value); remove => RemoveHandler(QueryChangedEvent, value); }

    public event RoutedEventHandler QuerySubmitted { add => AddHandler(QuerySubmittedEvent, value); remove => RemoveHandler(QuerySubmittedEvent, value); }

    public event RoutedEventHandler ScopeRequested { add => AddHandler(ScopeRequestedEvent, value); remove => RemoveHandler(ScopeRequestedEvent, value); }

    public event EventHandler<ItemEventArgs> ConditionRemoveRequested
    {
        add => AddHandler(ConditionRemoveRequestedEvent, value);
        remove => RemoveHandler(ConditionRemoveRequestedEvent, value);
    }

    public event EventHandler<ItemEventArgs> SuggestionChosen { add => AddHandler(SuggestionChosenEvent, value); remove => RemoveHandler(SuggestionChosenEvent, value); }

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }

    public string? PlaceholderText { get => (string?)GetValue(PlaceholderTextProperty); set => SetValue(PlaceholderTextProperty, value); }

    public string? ScopeText { get => (string?)GetValue(ScopeTextProperty); set => SetValue(ScopeTextProperty, value); }

    public IEnumerable? Conditions { get => (IEnumerable?)GetValue(ConditionsProperty); set => SetValue(ConditionsProperty, value); }

    public IEnumerable? Suggestions { get => (IEnumerable?)GetValue(SuggestionsProperty); set => SetValue(SuggestionsProperty, value); }

    public bool IsSuggestionListOpen { get => (bool)GetValue(IsSuggestionListOpenProperty); set => SetValue(IsSuggestionListOpenProperty, value); }

    public bool IsBusy { get => (bool)GetValue(IsBusyProperty); set => SetValue(IsBusyProperty, value); }

    /// <summary>目前有沒有查詢文字；呼叫端以它決定 Esc 是清除文字還是離開搜尋欄。</summary>
    public bool HasText => (bool)GetValue(HasTextProperty);

    /// <summary>清除查詢文字並發出 <see cref="QueryChangedEvent"/>；鍵盤焦點留在原處。</summary>
    public void Clear()
    {
        if (_input is null)
        {
            Text = string.Empty;
            return;
        }

        _composing = false;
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

        if (_scope is not null)
        {
            _scope.Click -= OnScopeClick;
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

        base.OnApplyTemplate();
        _input = GetTemplateChild(InputPart) as TextBox;
        _scope = GetTemplateChild(ScopePart) as ButtonBase;
        _clear = GetTemplateChild(ClearPart) as ButtonBase;
        _suggestions = GetTemplateChild(SuggestionsPart) as ListBox;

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

        if (_scope is not null)
        {
            _scope.Click += OnScopeClick;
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

        UpdateScopeName();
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

        // 呼叫端直接設定的文字寫回輸入框；這不是使用者的查詢變更，所以不發出通知
        if (!box._synchronizing && box._input is not null && box._input.Text != text)
        {
            box._synchronizing = true;
            box._input.Text = text;
            box._synchronizing = false;
        }
    }

    private static void OnScopeTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((MailSearchBox)d).UpdateScopeName();

    private static void OnSuggestionsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var box = (MailSearchBox)d;
        if (box._input?.IsKeyboardFocused == true)
        {
            box.IsSuggestionListOpen = box.HasSuggestions;
        }
    }

    private bool HasSuggestions => Suggestions?.Cast<object>().Any() == true;

    private void UpdateScopeName()
    {
        if (_scope is not null)
        {
            AutomationProperties.SetName(_scope, MailStrings.Format("SearchScope", ScopeText));
        }
    }

    private void OnCompositionStarted(object sender, TextCompositionEventArgs e) => _composing = true;

    private void OnCompositionCompleted(object sender, TextCompositionEventArgs e)
    {
        _composing = false;
        CommitInput();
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
            case Key.Enter:
                CommitInput();
                RaiseEvent(new RoutedEventArgs(QuerySubmittedEvent, this));
                e.Handled = true;
                break;
            case Key.Back when _input.CaretIndex == 0 && _input.SelectionLength == 0 && LastCondition() is { } condition:
                RaiseEvent(new ItemEventArgs(ConditionRemoveRequestedEvent, condition));
                e.Handled = true;
                break;
            case Key.Down when IsSuggestionListOpen && _suggestions is { Items.Count: > 0 }:
                _suggestions.SelectedIndex = 0;
                (_suggestions.ItemContainerGenerator.ContainerFromIndex(0) as UIElement)?.Focus();
                e.Handled = true;
                break;
        }
    }

    private object? LastCondition() => Conditions?.Cast<object>().LastOrDefault();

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
            _composing = false;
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

    private void OnScopeClick(object sender, RoutedEventArgs e) => RaiseEvent(new RoutedEventArgs(ScopeRequestedEvent, this));

    private void OnClearClick(object sender, RoutedEventArgs e) => Clear();

    private void OnConditionRemoveClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { Name: RemoveConditionButton, DataContext: { } condition })
        {
            e.Handled = true;
            RaiseEvent(new ItemEventArgs(ConditionRemoveRequestedEvent, condition));
        }
    }
}
