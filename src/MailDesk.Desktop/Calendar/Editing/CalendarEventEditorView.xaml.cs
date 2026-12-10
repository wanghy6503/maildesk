using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MailDesk.DesignSystem.Mail;
using MailDesk.Desktop.Input;
using MailDesk.Presentation.Calendar.Editing;
using MailDesk.Presentation.Compose.Recipients;

namespace MailDesk.Desktop.Calendar.Editing;

/// <summary>
/// 事件編輯器的檢視。規則都在 <see cref="CalendarEventEditorViewModel"/>；這裡只轉接按鍵與焦點：
/// 來賓欄位（與撰寫的收件者欄位相同的轉接）、時區的搜尋與清單、自訂的重複、範圍的詢問，以及 Esc。
/// </summary>
/// <remarks>
/// Esc 先由外殼的命令解析處理（主視窗要把 Esc 轉給 <see cref="CalendarEventEditorViewModel.HandleEscape"/>）；
/// 沒有外殼時（例如行程內的測試）由這裡處理。範圍的詢問開啟時表單停用，焦點移到詢問中，關閉後回到原來的元素。
/// </remarks>
internal sealed partial class CalendarEventEditorView : UserControl
{
    private static readonly DependencyPropertyDescriptor ComposingDescriptor =
        DependencyPropertyDescriptor.FromProperty(RecipientInput.IsComposingProperty, typeof(RecipientInput));

    private CalendarEventEditorViewModel? _editor;
    private IInputElement? _beforePrompt;

    public CalendarEventEditorView()
    {
        InitializeComponent();
        KeyboardScope.SetIsTextInput(GuestsInput, true);
        GuestsInput.InputKeyDown += OnGuestKeyDown;
        GuestsInput.FocusLeft += (_, _) =>
        {
            Guests?.CommitInput();
            Guests?.ClearSelection();
        };
        GuestsInput.Pasting += OnGuestPasting;
        GuestsInput.SuggestionChosen += OnSuggestionChosen;
        GuestsInput.PreviewTextInput += OnGuestTextInput;
        GuestsInput.AddHandler(RecipientChip.RemoveRequestedEvent, new RoutedEventHandler(OnRemoveRequested));
        GuestsInput.AddHandler(RecipientChip.EditRequestedEvent, new RoutedEventHandler(OnEditRequested));
        ScopeOverlay.PreviewKeyDown += OnScopeKeyDown;

        // 時刻的文字框失去焦點才生效；打到一半的文字也交給編輯器，Esc 與離開編輯器時才會先確認捨棄
        StartTimeBox.TextChanged += (_, _) =>
        {
            if (_editor is { } editor)
            {
                editor.StartTimeInput = StartTimeBox.Text;
            }
        };
        EndTimeBox.TextChanged += (_, _) =>
        {
            if (_editor is { } editor)
            {
                editor.EndTimeInput = EndTimeBox.Text;
            }
        };
        TimeZoneSearch.PreviewKeyDown += OnTimeZoneSearchKeyDown;
        TimeZoneList.KeyDown += OnTimeZoneListKeyDown;
        TimeZoneList.MouseLeftButtonUp += (_, e) =>
        {
            if (ItemsControl.ContainerFromElement(TimeZoneList, (DependencyObject)e.OriginalSource) is ListBoxItem { DataContext: CalendarTimeZoneChoice choice })
            {
                ChooseZone(choice);
            }
        };
        DataContextChanged += (_, e) => Attach(e.NewValue as CalendarEventEditorViewModel);
        Loaded += (_, _) => ComposingDescriptor.AddValueChanged(GuestsInput, OnComposingChanged);
        Unloaded += (_, _) => ComposingDescriptor.RemoveValueChanged(GuestsInput, OnComposingChanged);
    }

    private RecipientFieldViewModel? Guests => _editor?.Guests;

    /// <summary>
    /// 把鍵盤焦點移到第一個欄位（標題）。開啟編輯器（詳情的「編輯」、F2、新增事件）之後由呼叫端呼叫；檢視載入時不自行取得焦點，
    /// 資料變動不搶走其他地方的焦點。
    /// </summary>
    public void FocusFirstField() => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => SummaryBox.Focus());

    /// <summary>Esc（外殼沒有先處理時）：交給編輯器依序關閉。</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Key == Key.Escape && _editor is not null && !e.Handled)
        {
            e.Handled = _editor.HandleEscape();
        }

        base.OnKeyDown(e);
    }

    private static RecipientKey? ToRecipientKey(Key key) => key switch
    {
        Key.Enter => RecipientKey.Enter,
        Key.Tab => RecipientKey.Tab,
        Key.Back => RecipientKey.Backspace,
        Key.Delete => RecipientKey.Delete,
        Key.Left => RecipientKey.Left,
        Key.Right => RecipientKey.Right,
        Key.Up => RecipientKey.Up,
        Key.Down => RecipientKey.Down,
        Key.Escape => RecipientKey.Escape,
        Key.F2 => RecipientKey.F2,
        _ => null,
    };

    private void Attach(CalendarEventEditorViewModel? editor)
    {
        if (_editor is not null)
        {
            _editor.Guests.PropertyChanged -= OnGuestsPropertyChanged;
            _editor.TimeZone.PropertyChanged -= OnTimeZonePropertyChanged;
            _editor.Recurrence.PropertyChanged -= OnRecurrencePropertyChanged;
            _editor.ScopePrompt.PropertyChanged -= OnScopePropertyChanged;
        }

        _editor = editor;
        if (editor is not null)
        {
            editor.Guests.PropertyChanged += OnGuestsPropertyChanged;
            editor.TimeZone.PropertyChanged += OnTimeZonePropertyChanged;
            editor.Recurrence.PropertyChanged += OnRecurrencePropertyChanged;
            editor.ScopePrompt.PropertyChanged += OnScopePropertyChanged;
        }
    }

    private void OnComposingChanged(object? sender, EventArgs e)
    {
        if (Guests is { } field)
        {
            field.IsComposing = GuestsInput.IsComposing;
        }
    }

    private void OnGuestKeyDown(object? sender, RecipientInputKeyEventArgs e)
    {
        if (Guests is not { } field || e.Modifiers.HasFlag(ModifierKeys.Control) || e.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            return;
        }

        bool shift = e.Modifiers.HasFlag(ModifierKeys.Shift);

        // 焦點在標記上時按 Tab：標記不是停駐點，從文字輸入移到下一個（或上一個）停駐點
        if (e.Key == Key.Tab && !e.IsInputFocused)
        {
            field.ClearSelection();
            GuestsInput.FocusInput();
            (Keyboard.FocusedElement as UIElement)?.MoveFocus(new TraversalRequest(shift ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next));
            e.Handled = true;
            return;
        }

        if (ToRecipientKey(e.Key) is { } key)
        {
            e.Handled = field.HandleKey(key, shift, e.IsCaretAtStart);
        }
    }

    private void OnGuestsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 只在欄位已經擁有焦點時跟著移動，資料變動不搶走其他地方的焦點
        if (e.PropertyName != nameof(RecipientFieldViewModel.FocusedToken) || Guests is not { } field || !GuestsInput.IsKeyboardFocusWithin)
        {
            return;
        }

        if (field.FocusedToken is { } token)
        {
            GuestsInput.FocusItem(token);
        }
        else
        {
            GuestsInput.FocusInput();
        }
    }

    private void OnGuestPasting(object? sender, RecipientInputPasteEventArgs e)
    {
        if (Guests is { } field && e.Data.GetDataPresent(DataFormats.UnicodeText) && e.Data.GetData(DataFormats.UnicodeText) is string text)
        {
            e.Handled = field.Paste(text);
        }
    }

    private void OnSuggestionChosen(object? sender, ItemEventArgs e)
    {
        if (Guests is { } field && e.Item is RecipientSuggestionItem suggestion)
        {
            field.AdoptSuggestion(suggestion);
            GuestsInput.FocusInput();
        }
    }

    /// <summary>焦點在標記上時輸入文字：回到文字輸入繼續輸入，而不是讓文字遺失。</summary>
    private void OnGuestTextInput(object sender, TextCompositionEventArgs e)
    {
        if (Guests is not { } field || Keyboard.FocusedElement is TextBox || string.IsNullOrEmpty(e.Text))
        {
            return;
        }

        e.Handled = true;
        field.ClearSelection();
        GuestsInput.FocusInput();
        field.InputText += e.Text;
    }

    private void OnRemoveRequested(object sender, RoutedEventArgs e)
    {
        if (Guests is { } field && (e.OriginalSource as FrameworkElement)?.DataContext is RecipientToken token)
        {
            bool hadFocus = GuestsInput.IsKeyboardFocusWithin;
            field.Remove(token, RecipientChangeSource.User);
            if (hadFocus)
            {
                GuestsInput.FocusInput();
            }

            e.Handled = true;
        }
    }

    private void OnEditRequested(object sender, RoutedEventArgs e)
    {
        if (Guests is { } field && (e.OriginalSource as FrameworkElement)?.DataContext is RecipientToken token)
        {
            field.Edit(token);
            GuestsInput.FocusInput();
            e.Handled = true;
        }
    }

    private void OnTimeZonePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(CalendarTimeZonePickerViewModel.IsOpen) || _editor is not { } editor)
        {
            return;
        }

        if (editor.TimeZone.IsOpen)
        {
            // 展開之後才看得到搜尋框，等版面更新後再移動焦點
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => TimeZoneSearch.Focus());
        }
        else if (TimeZoneSearch.IsKeyboardFocusWithin || TimeZoneList.IsKeyboardFocusWithin)
        {
            TimeZoneButton.Focus();
        }
    }

    private void OnTimeZoneSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (_editor is not { } editor)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Down when TimeZoneList.Items.Count > 0:
                FocusSelectedZone();
                e.Handled = true;
                break;
            case Key.Enter when editor.TimeZone.SelectedResult is { } choice:
                ChooseZone(choice);
                e.Handled = true;
                break;
        }
    }

    private void OnTimeZoneListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _editor?.TimeZone.SelectedResult is { } choice)
        {
            ChooseZone(choice);
            e.Handled = true;
        }
    }

    private void FocusSelectedZone()
    {
        object? item = TimeZoneList.SelectedItem ?? TimeZoneList.Items[0];
        TimeZoneList.ScrollIntoView(item);
        TimeZoneList.UpdateLayout();
        (TimeZoneList.ItemContainerGenerator.ContainerFromItem(item) as ListBoxItem)?.Focus();
    }

    private void ChooseZone(CalendarTimeZoneChoice choice)
    {
        _editor?.TimeZone.ChooseCommand.Execute(choice);
        TimeZoneButton.Focus();
    }

    private void OnRecurrencePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CalendarRecurrenceEditorViewModel.IsCustomOpen) && _editor?.Recurrence.IsCustomOpen == true)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                CustomRecurrence.BringIntoView();
                IntervalBox.Focus();
            });
        }
    }

    private void OnScopePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(CalendarScopePromptViewModel.IsOpen) or "") || _editor is not { } editor)
        {
            return;
        }

        bool open = editor.ScopePrompt.IsOpen;
        if (open == !EditorContent.IsEnabled)
        {
            return;
        }

        if (open)
        {
            _beforePrompt = Keyboard.FocusedElement;
            EditorContent.IsEnabled = false;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, FocusScopeChoice);
        }
        else
        {
            EditorContent.IsEnabled = true;
            if (ScopeOverlay.IsKeyboardFocusWithin || Keyboard.FocusedElement is null)
            {
                (_beforePrompt as UIElement ?? SaveButton).Focus();
            }

            _beforePrompt = null;
        }
    }

    /// <summary>在範圍的選項上按 Enter 等於確認。</summary>
    private void OnScopeKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.OriginalSource is RadioButton && _editor?.ScopePrompt.ConfirmCommand is { } confirm && confirm.CanExecute(null))
        {
            confirm.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>詢問開啟時焦點移到選取的範圍；沒有任何範圍時移到取消。</summary>
    private void FocusScopeChoice()
    {
        ScopeOptions.UpdateLayout();
        RadioButton? selected = Descendants(ScopeOptions).OfType<RadioButton>().FirstOrDefault(radio => radio.IsChecked == true);
        if (selected is not null)
        {
            selected.Focus();
        }
        else
        {
            ScopeCancel.Focus();
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = System.Windows.Media.VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (DependencyObject descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }
}
