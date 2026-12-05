using System.Collections;
using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace MailDesk.DesignSystem.Mail;

/// <summary>收件者輸入的一次按鍵（輸入法組字中的按鍵不會發出）。</summary>
public sealed class RecipientInputKeyEventArgs(RoutedEvent routedEvent, Key key, ModifierKeys modifiers, bool isInputFocused, bool isCaretAtStart)
    : RoutedEventArgs(routedEvent)
{
    /// <summary>按鍵；Alt 組合時是實際的按鍵，不是 <see cref="Key.System"/>。</summary>
    public Key Key { get; } = key;

    public ModifierKeys Modifiers { get; } = modifiers;

    /// <summary>鍵盤焦點在文字輸入（否則在某個標記上）。</summary>
    public bool IsInputFocused { get; } = isInputFocused;

    /// <summary>焦點在文字輸入、游標在最前面而且沒有選取文字。</summary>
    public bool IsCaretAtStart { get; } = isCaretAtStart;

    protected override void InvokeEventHandler(Delegate genericHandler, object genericTarget) =>
        ((EventHandler<RecipientInputKeyEventArgs>)genericHandler)(genericTarget, this);
}

/// <summary>貼到收件者輸入的資料；處理常式把 <see cref="RoutedEventArgs.Handled"/> 設為是時，文字輸入不再插入它。</summary>
public sealed class RecipientInputPasteEventArgs(RoutedEvent routedEvent, IDataObject data) : RoutedEventArgs(routedEvent)
{
    public IDataObject Data { get; } = data;

    protected override void InvokeEventHandler(Delegate genericHandler, object genericTarget) =>
        ((EventHandler<RecipientInputPasteEventArgs>)genericHandler)(genericTarget, this);
}

/// <summary>
/// 收件者輸入：欄位名稱、依序排列的位址標記、最後的文字輸入，以及下方以彈出層顯示的自動完成清單
/// （彈出層是獨立的頂層視窗，能蓋在網頁內容之上）。
/// </summary>
/// <remarks>
/// <para>
/// 元件只負責呈現與輸入的轉接，斷詞、選取與自動完成的規則由呼叫端決定：
/// 標記由 <see cref="ItemsSource"/> 與 <see cref="ItemTemplate"/> 產生（預設樣板以項目的 <c>DisplayName</c>、<c>Address</c>、
/// <c>Problem</c>、<c>IsSelected</c> 屬性繫結一個 <see cref="RecipientChip"/>）；建議清單的項目以 <c>DisplayName</c>、
/// <c>Address</c>、<c>AutomationName</c> 屬性繫結。
/// </para>
/// <para>
/// 輸入法組字期間 <see cref="IsComposing"/> 為是，<see cref="Text"/> 不更新，也不發出 <see cref="InputKeyDownEvent"/>（按鍵屬於輸入法）；
/// 組字完成後才以最終的文字更新。鍵盤焦點離開整個元件時（組字一定已經結束）發出 <see cref="FocusLeftEvent"/>。
/// </para>
/// <para>
/// 輔助名稱是欄位名稱加上位址的數量（例如「收件者，2 個位址」），元件本身與文字輸入都使用它，數量改變時更新。
/// 標記不是 Tab 停駐點：整個欄位只有文字輸入一個停駐點，標記之間以方向鍵移動（由呼叫端以 <see cref="FocusItem"/> 移動焦點）。
/// </para>
/// </remarks>
[TemplatePart(Name = ItemsPart, Type = typeof(ItemsControl))]
[TemplatePart(Name = SuggestionsPart, Type = typeof(ListBox))]
public sealed class RecipientInput : Control
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(RecipientInput), new PropertyMetadata(null, OnCountOrLabelChanged));

    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource), typeof(IEnumerable), typeof(RecipientInput), new PropertyMetadata(null, OnItemsSourceChanged));

    public static readonly DependencyProperty ItemTemplateProperty = DependencyProperty.Register(
        nameof(ItemTemplate), typeof(DataTemplate), typeof(RecipientInput), new PropertyMetadata(null));

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text),
        typeof(string),
        typeof(RecipientInput),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnTextChanged));

    public static readonly DependencyProperty SuggestionsProperty = DependencyProperty.Register(
        nameof(Suggestions), typeof(IEnumerable), typeof(RecipientInput), new PropertyMetadata(null));

    public static readonly DependencyProperty SelectedSuggestionIndexProperty = DependencyProperty.Register(
        nameof(SelectedSuggestionIndex),
        typeof(int),
        typeof(RecipientInput),
        new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty IsSuggestionListOpenProperty = DependencyProperty.Register(
        nameof(IsSuggestionListOpen),
        typeof(bool),
        typeof(RecipientInput),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    private static readonly DependencyPropertyKey IsComposingKey = DependencyProperty.RegisterReadOnly(
        nameof(IsComposing), typeof(bool), typeof(RecipientInput), new PropertyMetadata(false));

    public static readonly DependencyProperty IsComposingProperty = IsComposingKey.DependencyProperty;

    private static readonly DependencyPropertyKey AccessibleNameKey = DependencyProperty.RegisterReadOnly(
        nameof(AccessibleName), typeof(string), typeof(RecipientInput), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty AccessibleNameProperty = AccessibleNameKey.DependencyProperty;

    /// <summary>不在組字中的按鍵；處理常式把 <see cref="RoutedEventArgs.Handled"/> 設為是時，按鍵不再交給文字輸入或標記。</summary>
    public static readonly RoutedEvent InputKeyDownEvent = EventManager.RegisterRoutedEvent(
        nameof(InputKeyDown), RoutingStrategy.Bubble, typeof(EventHandler<RecipientInputKeyEventArgs>), typeof(RecipientInput));

    /// <summary>貼上到文字輸入。</summary>
    public static readonly RoutedEvent PastingEvent = EventManager.RegisterRoutedEvent(
        nameof(Pasting), RoutingStrategy.Bubble, typeof(EventHandler<RecipientInputPasteEventArgs>), typeof(RecipientInput));

    /// <summary>以滑鼠點選建議清單的項目。</summary>
    public static readonly RoutedEvent SuggestionChosenEvent = EventManager.RegisterRoutedEvent(
        nameof(SuggestionChosen), RoutingStrategy.Bubble, typeof(EventHandler<ItemEventArgs>), typeof(RecipientInput));

    /// <summary>鍵盤焦點離開整個元件；此時 <see cref="Text"/> 已是最終的文字。</summary>
    public static readonly RoutedEvent FocusLeftEvent = EventManager.RegisterRoutedEvent(
        nameof(FocusLeft), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(RecipientInput));

    private const string ItemsPart = "PART_Items";
    private const string SuggestionsPart = "PART_Suggestions";

    private readonly TextBlock _label;
    private readonly TextBox _input;
    private readonly CollectionContainer _items = new();
    private ItemsControl? _itemsHost;
    private ListBox? _suggestions;
    private bool _synchronizing;

    public RecipientInput()
    {
        // 欄位名稱與標記排在同一個版面中，才能與第一行垂直置中、讓換行的標記從名稱的右邊開始
        _label = new TextBlock { Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        _label.SetResourceReference(StyleProperty, "Md.Text.Body");
        _label.SetResourceReference(TextBlock.ForegroundProperty, "Md.Brush.Text.Secondary");
        _label.SetBinding(TextBlock.TextProperty, new Binding(nameof(Label)) { Source = this });
        _label.SetBinding(VisibilityProperty, new Binding(nameof(Label)) { Source = this, Converter = LabelVisibility.Instance });

        _input = new TextBox { MinWidth = 96 };
        _input.SetResourceReference(StyleProperty, "Md.Mail.BareTextBox");
        AutomationProperties.SetAutomationId(_input, "RecipientInput");
        _input.TextChanged += OnInputTextChanged;
        _input.LostKeyboardFocus += OnInputLostKeyboardFocus;

        // 組字從 TextInputStart 開始，到 TextInput 結束。文字框在 TextInput 的類別處理常式中插入文字並把事件標為已處理，
        // 所以要接收已處理的事件，才能在最終文字寫入之後同步
        TextCompositionManager.AddPreviewTextInputStartHandler(_input, OnCompositionStarted);
        _input.AddHandler(TextCompositionManager.TextInputEvent, new TextCompositionEventHandler(OnCompositionCompleted), handledEventsToo: true);
        DataObject.AddPastingHandler(_input, OnInputPasting);
        UpdateAccessibleName();
    }

    public event EventHandler<RecipientInputKeyEventArgs> InputKeyDown { add => AddHandler(InputKeyDownEvent, value); remove => RemoveHandler(InputKeyDownEvent, value); }

    public event EventHandler<RecipientInputPasteEventArgs> Pasting { add => AddHandler(PastingEvent, value); remove => RemoveHandler(PastingEvent, value); }

    public event EventHandler<ItemEventArgs> SuggestionChosen { add => AddHandler(SuggestionChosenEvent, value); remove => RemoveHandler(SuggestionChosenEvent, value); }

    public event RoutedEventHandler FocusLeft { add => AddHandler(FocusLeftEvent, value); remove => RemoveHandler(FocusLeftEvent, value); }

    /// <summary>欄位名稱，例如「收件者」；顯示在欄位開頭，也是輔助名稱的一部分。</summary>
    public string? Label { get => (string?)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }

    /// <summary>位址標記的項目；實作 <see cref="INotifyCollectionChanged"/> 時數量的改變會更新輔助名稱。</summary>
    public IEnumerable? ItemsSource { get => (IEnumerable?)GetValue(ItemsSourceProperty); set => SetValue(ItemsSourceProperty, value); }

    /// <summary>產生標記的樣板，內容應該是一個 <see cref="RecipientChip"/>。</summary>
    public DataTemplate? ItemTemplate { get => (DataTemplate?)GetValue(ItemTemplateProperty); set => SetValue(ItemTemplateProperty, value); }

    /// <summary>文字輸入的內容（不含組字中的文字）。</summary>
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }

    /// <summary>建議清單的項目。</summary>
    public IEnumerable? Suggestions { get => (IEnumerable?)GetValue(SuggestionsProperty); set => SetValue(SuggestionsProperty, value); }

    /// <summary>建議清單中選取的項目索引；-1 表示沒有選取。</summary>
    public int SelectedSuggestionIndex { get => (int)GetValue(SelectedSuggestionIndexProperty); set => SetValue(SelectedSuggestionIndexProperty, value); }

    public bool IsSuggestionListOpen { get => (bool)GetValue(IsSuggestionListOpenProperty); set => SetValue(IsSuggestionListOpenProperty, value); }

    /// <summary>輸入法正在組字。</summary>
    public bool IsComposing => (bool)GetValue(IsComposingProperty);

    /// <summary>欄位的輔助名稱：欄位名稱加上位址的數量。</summary>
    public string AccessibleName => (string)GetValue(AccessibleNameProperty);

    /// <summary>文字輸入的游標在最前面而且沒有選取文字。</summary>
    public bool IsCaretAtStart => _input.CaretIndex == 0 && _input.SelectionLength == 0;

    /// <summary>把鍵盤焦點移到文字輸入，游標放在最後。</summary>
    public void FocusInput()
    {
        _input.Focus();
        _input.CaretIndex = _input.Text.Length;
    }

    /// <summary>把鍵盤焦點移到某個項目的標記；項目不在清單中或還沒有產生標記時傳回 <see langword="false"/>。</summary>
    public bool FocusItem(object item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_itemsHost is null)
        {
            return false;
        }

        if (_itemsHost.ItemContainerGenerator.ContainerFromItem(item) is null)
        {
            _itemsHost.UpdateLayout();
        }

        return _itemsHost.ItemContainerGenerator.ContainerFromItem(item) is DependencyObject container
            && FindChip(container) is { } chip
            && chip.Focus();
    }

    /// <summary>元素所屬的標記代表的項目；元素不在任何標記之內（例如文字輸入）時為 <see langword="null"/>。</summary>
    public object? ItemFromElement(DependencyObject? element)
    {
        for (DependencyObject? current = element; current is not null && !ReferenceEquals(current, this); current = ParentOf(current))
        {
            if (current is RecipientChip chip)
            {
                return chip.DataContext;
            }
        }

        return null;
    }

    public override void OnApplyTemplate()
    {
        if (_itemsHost is not null)
        {
            _itemsHost.ItemsSource = null;
        }

        if (_suggestions is not null)
        {
            _suggestions.PreviewMouseLeftButtonUp -= OnSuggestionsMouseUp;
        }

        base.OnApplyTemplate();
        _itemsHost = GetTemplateChild(ItemsPart) as ItemsControl;
        _suggestions = GetTemplateChild(SuggestionsPart) as ListBox;

        // 欄位名稱與文字輸入是標記清單的第一個與最後一個項目，才能與標記排在同一行、一起換行
        if (_itemsHost is not null)
        {
            _itemsHost.ItemsSource = new CompositeCollection { _label, _items, _input };
        }

        if (_suggestions is not null)
        {
            _suggestions.PreviewMouseLeftButtonUp += OnSuggestionsMouseUp;
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled || IsComposing || e.Key == Key.ImeProcessed)
        {
            return;
        }

        var args = new RecipientInputKeyEventArgs(
            InputKeyDownEvent,
            e.Key == Key.System ? e.SystemKey : e.Key,
            e.KeyboardDevice.Modifiers,
            _input.IsKeyboardFocused,
            _input.IsKeyboardFocused && IsCaretAtStart);
        RaiseEvent(args);
        e.Handled = args.Handled;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);

        // 點在標記與文字以外的空白處時，焦點移到文字輸入
        if (!e.Handled && ItemFromElement(e.OriginalSource as DependencyObject) is null)
        {
            FocusInput();
            e.Handled = true;
        }
    }

    protected override void OnIsKeyboardFocusWithinChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnIsKeyboardFocusWithinChanged(e);
        if (e.NewValue is false)
        {
            EndComposition();
            RaiseEvent(new RoutedEventArgs(FocusLeftEvent, this));
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new NamedAutomationPeer(this, AutomationControlType.Group, () => AccessibleName);

    private static DependencyObject? ParentOf(DependencyObject element) =>
        element is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);

    private static RecipientChip? FindChip(DependencyObject root)
    {
        if (root is RecipientChip chip)
        {
            return chip;
        }

        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            if (FindChip(VisualTreeHelper.GetChild(root, index)) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static void OnItemsSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var input = (RecipientInput)d;
        if (e.OldValue is INotifyCollectionChanged oldItems)
        {
            CollectionChangedEventManager.RemoveHandler(oldItems, input.OnItemsChanged);
        }

        if (e.NewValue is INotifyCollectionChanged newItems)
        {
            CollectionChangedEventManager.AddHandler(newItems, input.OnItemsChanged);
        }

        input._items.Collection = (IEnumerable?)e.NewValue ?? Array.Empty<object>();
        input.UpdateAccessibleName();
    }

    private static void OnCountOrLabelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((RecipientInput)d).UpdateAccessibleName();

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var input = (RecipientInput)d;
        string text = (string?)e.NewValue ?? string.Empty;

        // 呼叫端設定的文字（例如斷詞後剩下的文字、編輯標記時放入的文字）寫回輸入框，游標放在最後
        if (!input._synchronizing && input._input.Text != text)
        {
            input._synchronizing = true;
            input._input.Text = text;
            input._input.CaretIndex = text.Length;
            input._synchronizing = false;
        }
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateAccessibleName();

    private void UpdateAccessibleName()
    {
        string before = AccessibleName;
        int count = ItemsSource?.Cast<object>().Count() ?? 0;
        string name = RecipientInputStrings.FieldName(Label, count);
        if (name == before)
        {
            return;
        }

        SetValue(AccessibleNameKey, name);
        AutomationProperties.SetName(_input, name);

        // 數量改變時通知輔助技術，焦點在文字輸入的使用者才會聽到新的數量
        UIElementAutomationPeer.FromElement(this)?.RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty, before, name);
        UIElementAutomationPeer.FromElement(_input)?.RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty, before, name);
    }

    private void OnCompositionStarted(object sender, TextCompositionEventArgs e) => SetValue(IsComposingKey, true);

    private void OnCompositionCompleted(object sender, TextCompositionEventArgs e)
    {
        SetValue(IsComposingKey, false);
        CommitInput();
    }

    private void EndComposition()
    {
        if (IsComposing)
        {
            SetValue(IsComposingKey, false);
        }

        CommitInput();
    }

    private void OnInputTextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_synchronizing && !IsComposing)
        {
            CommitInput();
        }
    }

    private void OnInputLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => EndComposition();

    private void CommitInput()
    {
        if (_input.Text == Text)
        {
            return;
        }

        _synchronizing = true;
        Text = _input.Text;
        _synchronizing = false;

        // 呼叫端在處理文字時可能改寫它（例如斷詞後只留下剩下的文字），以呼叫端的結果為準
        if (_input.Text != Text)
        {
            _synchronizing = true;
            _input.Text = Text;
            _input.CaretIndex = Text.Length;
            _synchronizing = false;
        }
    }

    private void OnInputPasting(object sender, DataObjectPastingEventArgs e)
    {
        var args = new RecipientInputPasteEventArgs(PastingEvent, e.DataObject);
        RaiseEvent(args);
        if (args.Handled)
        {
            e.CancelCommand();
        }
    }

    private void OnSuggestionsMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_suggestions is null
            || ItemsControl.ContainerFromElement(_suggestions, e.OriginalSource as DependencyObject) is not ListBoxItem container)
        {
            return;
        }

        object item = _suggestions.ItemContainerGenerator.ItemFromContainer(container);
        if (item != DependencyProperty.UnsetValue)
        {
            e.Handled = true;
            RaiseEvent(new ItemEventArgs(SuggestionChosenEvent, item));
        }
    }
    private sealed class LabelVisibility : IValueConverter
    {
        public static readonly LabelVisibility Instance = new();

        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            string.IsNullOrEmpty(value as string) ? Visibility.Collapsed : Visibility.Visible;

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}
