using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using MailDesk.DesignSystem.Mail;
using MailDesk.Desktop.Shell;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Status;

namespace MailDesk.Desktop.Views;

/// <summary>資料夾窗格：上方是跨帳號的檢視，下方是各帳號的資料夾樹。</summary>
internal sealed partial class FolderPaneView : UserControl
{
    private AccountStatusViewModel? _openStatus;

    public FolderPaneView()
    {
        InitializeComponent();
        AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnItemClick));
        StatusActions.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnStatusActionClick));
    }

    private ShellContext? Context => DataContext as ShellContext;

    /// <summary>區域取得焦點時的預設元素：目前所在的項目，沒有時是第一個項目。</summary>
    public bool FocusDefault()
    {
        NavItem[] items = [.. Descendants(this)];
        NavItem? target = Array.Find(items, item => item.IsCurrent) ?? (items.Length > 0 ? items[0] : null);
        return target?.Focus() ?? false;
    }

    private static IEnumerable<NavItem> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is NavItem item)
            {
                yield return item;
            }

            foreach (NavItem found in Descendants(child))
            {
                yield return found;
            }
        }
    }

    private void OnItemClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not NavItem item || Context is not { } context)
        {
            return;
        }

        if (ReferenceEquals(item, AddAccountItem))
        {
            context.Execute(CommandIds.AddAccount);
            return;
        }

        switch (item.DataContext)
        {
            case NavigationItemViewModel navigation:
                context.Folders.Navigate(navigation);
                break;
            case AccountNodeViewModel account:
                account.IsExpanded = !account.IsExpanded;
                break;
        }
    }

    /// <summary>按下帳號的狀態圖示：在它下方顯示說明與可以執行的動作。</summary>
    private void OnAccountStatusClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { DataContext: AccountNodeViewModel { Status: { } status } } button)
        {
            return;
        }

        // 再按一次同一個帳號的圖示收起彈出層
        if (StatusPopup.IsOpen && ReferenceEquals(_openStatus, status))
        {
            StatusPopup.IsOpen = false;
            return;
        }

        _openStatus = status;
        StatusPopup.DataContext = status;
        StatusPopup.PlacementTarget = button;
        StatusPopup.IsOpen = true;
    }

    private void OnStatusActionClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not FrameworkElement { DataContext: AccountActionItem item } || _openStatus is not { } status)
        {
            return;
        }

        e.Handled = true;
        StatusPopup.IsOpen = false;
        status.Execute(item.Action);
    }
}
