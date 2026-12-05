using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using MailDesk.Core.Mailbox;
using MailDesk.DesignSystem.Mail;
using MailDesk.Desktop.Input;
using MailDesk.Presentation.Compose.Recipients;

namespace MailDesk.Desktop.Compose.Recipients;

/// <summary>
/// 收件者、副本與密件副本三個欄位的檢視。把元件的按鍵、文字、貼上、拖放、右鍵選單與焦點轉給
/// <see cref="RecipientFieldsViewModel"/>，規則都在檢視模型中。
/// </summary>
/// <remarks>
/// 三個欄位都宣告為文字輸入：不含 Ctrl 與 Alt 的按鍵與編輯用的組合交給欄位，不被清單或視窗的單鍵快捷鍵攔走。
/// Esc 由命令系統先處理；撰寫檢視的 Esc 要先以 <see cref="RecipientFieldsViewModel.HasOpenSuggestions"/> 關閉自動完成清單。
/// </remarks>
internal sealed partial class RecipientFieldsView : UserControl
{
    /// <summary>在欄位之間拖曳標記的資料格式；只在這個應用程式之內使用，內容是標記本身。</summary>
    private const string TokenDragFormat = "MailDesk.RecipientToken";

    private static readonly DependencyPropertyDescriptor ComposingDescriptor =
        DependencyPropertyDescriptor.FromProperty(RecipientInput.IsComposingProperty, typeof(RecipientInput));

    private RecipientFieldsViewModel? _fields;
    private RecipientToken? _pressed;
    private Point _pressedAt;

    public RecipientFieldsView()
    {
        InitializeComponent();
        foreach (RecipientInput input in Inputs)
        {
            KeyboardScope.SetIsTextInput(input, true);
            input.InputKeyDown += OnInputKeyDown;
            input.FocusLeft += OnFocusLeft;
            input.Pasting += OnPasting;
            input.SuggestionChosen += OnSuggestionChosen;
            input.PreviewTextInput += OnPreviewTextInput;
            input.PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
            input.PreviewMouseMove += OnPreviewMouseMove;
            input.PreviewDragOver += OnPreviewDragOver;
            input.PreviewDrop += OnPreviewDrop;
            input.ContextMenuOpening += OnContextMenuOpening;
            input.AddHandler(RecipientChip.RemoveRequestedEvent, new RoutedEventHandler(OnRemoveRequested));
            input.AddHandler(RecipientChip.EditRequestedEvent, new RoutedEventHandler(OnEditRequested));
        }

        DataContextChanged += (_, e) => Attach(e.NewValue as RecipientFieldsViewModel);
        Loaded += (_, _) => SetComposingTracking(true);
        Unloaded += (_, _) => SetComposingTracking(false);
    }

    private IEnumerable<RecipientInput> Inputs => [ToInput, CcInput, BccInput];

    private static RecipientFieldViewModel? FieldOf(object sender) => (sender as FrameworkElement)?.DataContext as RecipientFieldViewModel;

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

    private static void CopyToClipboard(IReadOnlyList<EmailAddress> addresses, string text)
    {
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, text);
        data.SetData(RecipientText.ClipboardFormat, new MemoryStream(Encoding.UTF8.GetBytes(RecipientText.Serialize(addresses))));
        try
        {
            Clipboard.SetDataObject(data, copy: true);
        }
        catch (ExternalException)
        {
            // 剪貼簿被其他程式占用時放棄這次複製；使用者可以再試一次
        }
    }

    private static IReadOnlyList<EmailAddress>? ReadRecipients(IDataObject data)
    {
        if (!data.GetDataPresent(RecipientText.ClipboardFormat))
        {
            return null;
        }

        string? payload = data.GetData(RecipientText.ClipboardFormat) switch
        {
            MemoryStream stream => Encoding.UTF8.GetString(stream.ToArray()),
            string text => text,
            _ => null,
        };
        return payload is null ? null : RecipientText.Deserialize(payload);
    }

    private static string? ReadText(IDataObject data) =>
        data.GetDataPresent(DataFormats.UnicodeText) ? data.GetData(DataFormats.UnicodeText) as string : null;

    private void Attach(RecipientFieldsViewModel? fields)
    {
        if (_fields is not null)
        {
            _fields.FocusRequested -= OnFocusRequested;
            foreach (RecipientFieldViewModel field in Fields(_fields))
            {
                field.PropertyChanged -= OnFieldPropertyChanged;
            }
        }

        _fields = fields;
        if (fields is not null)
        {
            fields.FocusRequested += OnFocusRequested;
            foreach (RecipientFieldViewModel field in Fields(fields))
            {
                field.PropertyChanged += OnFieldPropertyChanged;
            }
        }
    }

    private static IEnumerable<RecipientFieldViewModel> Fields(RecipientFieldsViewModel fields) => [fields.To, fields.Cc, fields.Bcc];

    private RecipientInput InputFor(RecipientFieldKind kind) => kind switch
    {
        RecipientFieldKind.Cc => CcInput,
        RecipientFieldKind.Bcc => BccInput,
        _ => ToInput,
    };

    private void SetComposingTracking(bool track)
    {
        foreach (RecipientInput input in Inputs)
        {
            if (track)
            {
                ComposingDescriptor.AddValueChanged(input, OnComposingChanged);
            }
            else
            {
                ComposingDescriptor.RemoveValueChanged(input, OnComposingChanged);
            }
        }
    }

    private void OnComposingChanged(object? sender, EventArgs e)
    {
        if (sender is RecipientInput input && FieldOf(input) is { } field)
        {
            field.IsComposing = input.IsComposing;
        }
    }

    private void OnInputKeyDown(object? sender, RecipientInputKeyEventArgs e)
    {
        if (sender is not RecipientInput input || FieldOf(input) is not { } field)
        {
            return;
        }

        bool control = e.Modifiers.HasFlag(ModifierKeys.Control);
        bool shift = e.Modifiers.HasFlag(ModifierKeys.Shift);
        if (control && e.Key == Key.C && !e.IsInputFocused && field.HasSelection)
        {
            IReadOnlyList<EmailAddress> selected = [.. field.SelectedTokens.Select(token => token.ToEmailAddress())];
            CopyToClipboard(selected, RecipientText.FormatList(selected));
            e.Handled = true;
            return;
        }

        if (control || e.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            return;
        }

        // 焦點在標記上時按 Tab：標記不是停駐點，從文字輸入移到下一個（或上一個）停駐點
        if (e.Key == Key.Tab && !e.IsInputFocused)
        {
            field.ClearSelection();
            input.FocusInput();
            (Keyboard.FocusedElement as UIElement)?.MoveFocus(new TraversalRequest(shift ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next));
            e.Handled = true;
            return;
        }

        if (ToRecipientKey(e.Key) is { } key)
        {
            e.Handled = field.HandleKey(key, shift, e.IsCaretAtStart);
        }
    }

    private void OnFieldPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(RecipientFieldViewModel.FocusedToken) || sender is not RecipientFieldViewModel field)
        {
            return;
        }

        // 只在欄位已經擁有焦點時跟著移動，資料變動不搶走其他地方的焦點
        RecipientInput input = InputFor(field.Kind);
        if (!input.IsKeyboardFocusWithin)
        {
            return;
        }

        if (field.FocusedToken is { } token)
        {
            input.FocusItem(token);
        }
        else
        {
            input.FocusInput();
        }
    }

    private void OnFocusRequested(object? sender, RecipientFieldKind kind)
    {
        // 展開或收起之後欄位的可見度才剛改變，等版面更新後再移動焦點
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => InputFor(kind).FocusInput());
    }

    private void OnFocusLeft(object sender, RoutedEventArgs e)
    {
        if (FieldOf(sender) is { } field)
        {
            field.CommitInput();
            field.ClearSelection();
        }
    }

    private void OnPasting(object? sender, RecipientInputPasteEventArgs e)
    {
        if (FieldOf(sender!) is not { } field)
        {
            return;
        }

        if (ReadRecipients(e.Data) is { Count: > 0 } recipients)
        {
            field.PasteRecipients(recipients);
            e.Handled = true;
        }
        else if (ReadText(e.Data) is { } text)
        {
            e.Handled = field.Paste(text);
        }
    }

    private void OnSuggestionChosen(object? sender, ItemEventArgs e)
    {
        if (sender is RecipientInput input && FieldOf(input) is { } field && e.Item is RecipientSuggestionItem suggestion)
        {
            field.AdoptSuggestion(suggestion);
            input.FocusInput();
        }
    }

    /// <summary>焦點在標記上時輸入文字：回到文字輸入繼續輸入，而不是讓文字遺失。</summary>
    private void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (sender is not RecipientInput input || FieldOf(input) is not { } field || Keyboard.FocusedElement is TextBox || string.IsNullOrEmpty(e.Text))
        {
            return;
        }

        e.Handled = true;
        field.ClearSelection();
        input.FocusInput();
        field.InputText += e.Text;
    }

    private void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _pressed = null;
        if (sender is not RecipientInput input
            || FieldOf(input) is not { } field
            || input.ItemFromElement(e.OriginalSource as DependencyObject) is not RecipientToken token
            || e.OriginalSource is DependencyObject source && FindAncestor<Button>(source) is not null)
        {
            return;
        }

        field.Select(token, extend: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        input.FocusItem(token);
        _pressed = token;
        _pressedAt = e.GetPosition(this);
    }

    /// <summary>按住標記拖曳超過系統的門檻時開始拖曳；放到另一個欄位時移動，放到其他程式時是文字。</summary>
    private void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_pressed is not { } token || e.LeftButton != MouseButtonState.Pressed || sender is not DependencyObject source)
        {
            return;
        }

        Vector moved = e.GetPosition(this) - _pressedAt;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _pressed = null;
        EmailAddress address = token.ToEmailAddress();
        var data = new DataObject();
        data.SetData(TokenDragFormat, token);
        data.SetData(DataFormats.UnicodeText, RecipientText.Format(address));
        DragDrop.DoDragDrop(source, data, DragDropEffects.Move | DragDropEffects.Copy);
    }

    private void OnPreviewDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(TokenDragFormat) ? DragDropEffects.Move
            : e.Data.GetDataPresent(DataFormats.UnicodeText) ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnPreviewDrop(object sender, DragEventArgs e)
    {
        if (_fields is null || FieldOf(sender) is not { } target)
        {
            return;
        }

        if (e.Data.GetData(TokenDragFormat) is RecipientToken token)
        {
            _fields.Move(token, target.Kind);
            e.Effects = DragDropEffects.Move;
        }
        else if (ReadText(e.Data) is { } text)
        {
            if (!target.Paste(text))
            {
                target.InputText += text;
            }

            e.Effects = DragDropEffects.Copy;
        }

        e.Handled = true;
    }

    private void OnRemoveRequested(object sender, RoutedEventArgs e)
    {
        if (FieldOf(sender) is { } field && (e.OriginalSource as FrameworkElement)?.DataContext is RecipientToken token)
        {
            bool hadFocus = ((RecipientInput)sender).IsKeyboardFocusWithin;
            field.Remove(token, RecipientChangeSource.User);
            if (hadFocus)
            {
                ((RecipientInput)sender).FocusInput();
            }

            e.Handled = true;
        }
    }

    private void OnEditRequested(object sender, RoutedEventArgs e)
    {
        if (FieldOf(sender) is { } field && (e.OriginalSource as FrameworkElement)?.DataContext is RecipientToken token)
        {
            field.Edit(token);
            ((RecipientInput)sender).FocusInput();
            e.Handled = true;
        }
    }

    /// <summary>標記的右鍵選單：複製位址、編輯、移除。文字輸入保留文字框自己的選單。</summary>
    private void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not RecipientInput input
            || FieldOf(input) is not { } field
            || input.ItemFromElement(e.OriginalSource as DependencyObject) is not RecipientToken token
            || e.OriginalSource is not DependencyObject source)
        {
            return;
        }

        e.Handled = true;
        var menu = new ContextMenu { PlacementTarget = FindAncestor<RecipientChip>(source) ?? (UIElement)input };
        menu.Items.Add(MenuItem("Menu.CopyAddress", () => CopyToClipboard([token.ToEmailAddress()], token.Address)));
        menu.Items.Add(MenuItem("Menu.Edit", () =>
        {
            field.Edit(token);
            input.FocusInput();
        }));
        menu.Items.Add(MenuItem("Menu.Remove", () => field.Remove(token, RecipientChangeSource.User)));
        menu.IsOpen = true;
    }

    private static MenuItem MenuItem(string key, Action action)
    {
        var item = new MenuItem { Header = RecipientStrings.Get(key) };
        item.Click += (_, _) => action();
        return item;
    }

    private static T? FindAncestor<T>(DependencyObject element)
        where T : DependencyObject
    {
        for (DependencyObject? current = element; current is not null; current = current is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current))
        {
            if (current is T found)
            {
                return found;
            }
        }

        return null;
    }
}

/// <summary>檢視模型的標記問題對應到設計系統標記的同名狀態。</summary>
internal sealed class RecipientProblemConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        RecipientTokenProblem.Invalid => RecipientProblem.Invalid,
        RecipientTokenProblem.Unsupported => RecipientProblem.Unsupported,
        _ => RecipientProblem.None,
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>是時隱藏、否時顯示；副本與密件副本已顯示時不再顯示展開的連結。</summary>
internal sealed class HiddenWhenTrueConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
