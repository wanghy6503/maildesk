using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MailDesk.Presentation.Folders;

namespace MailDesk.Desktop.Folders;

/// <summary>指定用途的選擇。資料與行為都在 ViewModel；這裡只把按鍵與點擊轉給它，並處理焦點。</summary>
internal sealed partial class FolderRoleView : UserControl
{
    public FolderRoleView()
    {
        InitializeComponent();

        // 出現時讓反白的選項取得焦點，上下鍵與 Enter 直接作用
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                Dispatcher.BeginInvoke(
                    () =>
                    {
                        if (Roles.ItemContainerGenerator.ContainerFromIndex(Roles.SelectedIndex) is ListBoxItem item)
                        {
                            Keyboard.Focus(item);
                        }
                        else
                        {
                            Keyboard.Focus(Roles);
                        }
                    },
                    DispatcherPriority.Input);
            }
        };
    }

    private FolderRoleViewModel? Dialog => DataContext as FolderRoleViewModel;

    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space && Dialog is { } dialog)
        {
            dialog.ChooseHighlighted();
            e.Handled = true;
        }
    }

    // 點擊一個選項就選它；點在清單的空白處不做任何事
    private void OnListClick(object sender, MouseButtonEventArgs e)
    {
        if (Dialog is { } dialog
            && e.OriginalSource is DependencyObject source
            && ItemsControl.ContainerFromElement(Roles, source) is ListBoxItem { DataContext: FolderRoleChoice choice })
        {
            dialog.Choose(choice);
        }
    }
}
