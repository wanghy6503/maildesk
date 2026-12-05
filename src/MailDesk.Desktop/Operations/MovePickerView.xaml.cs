using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MailDesk.Presentation.Operations;

namespace MailDesk.Desktop.Operations;

/// <summary>移動選擇器的檢視。資料與行為都在 ViewModel；這裡只把按鍵轉給它，並處理焦點與捲動。</summary>
internal sealed partial class MovePickerView : UserControl
{
    public MovePickerView()
    {
        InitializeComponent();

        // 選擇器出現時讓搜尋框取得焦點，使用者可以直接輸入
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                Dispatcher.BeginInvoke(() => Keyboard.Focus(SearchBox), DispatcherPriority.Input);
            }
        };

        // 以鍵盤移動反白時，讓反白的項目保持在可見範圍內
        Targets.SelectionChanged += (_, _) =>
        {
            if (Targets.SelectedItem is { } selected)
            {
                Targets.ScrollIntoView(selected);
            }
        };
    }

    private MovePickerViewModel? Picker => DataContext as MovePickerViewModel;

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
                picker.ChooseHighlighted();
                e.Handled = true;
                break;
        }
    }

    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Picker is { } picker)
        {
            picker.ChooseHighlighted();
            e.Handled = true;
        }
    }

    private void OnListDoubleClick(object sender, MouseButtonEventArgs e) => Picker?.ChooseHighlighted();

    private void OnCreateClick(object sender, RoutedEventArgs e) => Picker?.CreateAndMove();
}
