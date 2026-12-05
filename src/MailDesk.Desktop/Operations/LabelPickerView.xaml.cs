using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MailDesk.Presentation.Operations;

namespace MailDesk.Desktop.Operations;

/// <summary>
/// 標籤選擇器的檢視。資料與行為都在 ViewModel；這裡只把按鍵與點擊轉給它，並處理焦點與捲動。
/// 選擇器開著時可以連續改多個標籤，以 Esc 或關閉按鈕結束。
/// </summary>
internal sealed partial class LabelPickerView : UserControl
{
    public LabelPickerView()
    {
        InitializeComponent();

        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                Dispatcher.BeginInvoke(() => Keyboard.Focus(SearchBox), DispatcherPriority.Input);
            }
        };

        Labels.SelectionChanged += (_, _) =>
        {
            if (Labels.SelectedItem is { } selected)
            {
                Labels.ScrollIntoView(selected);
            }
        };
    }

    private LabelPickerViewModel? Picker => DataContext as LabelPickerViewModel;

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (Picker is not { } picker)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Down:
                picker.MoveHighlight(1);
                e.Handled = true;
                break;
            case Key.Up:
                picker.MoveHighlight(-1);
                e.Handled = true;
                break;
            case Key.Enter:
                picker.ToggleHighlighted();
                e.Handled = true;
                break;
        }
    }

    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space && Picker is { } picker)
        {
            picker.ToggleHighlighted();
            e.Handled = true;
        }
    }

    private void OnCreateClick(object sender, RoutedEventArgs e) => Picker?.CreateAndApply();

    // 點擊一個標籤就切換它；點在清單的空白處不做任何事
    private void OnListClick(object sender, MouseButtonEventArgs e)
    {
        if (Picker is { } picker
            && e.OriginalSource is DependencyObject source
            && ItemsControl.ContainerFromElement(Labels, source) is ListBoxItem { DataContext: LabelChoice choice })
        {
            picker.Toggle(choice);
        }
    }
}
