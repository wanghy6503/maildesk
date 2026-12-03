using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using MailDesk.DesignSystem.Mail;
using MailDesk.Desktop.Shell;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Mailbox;

namespace MailDesk.Desktop.Views;

/// <summary>資料夾窗格：上方是跨帳號的檢視，下方是各帳號的資料夾樹。</summary>
internal sealed partial class FolderPaneView : UserControl
{
    public FolderPaneView()
    {
        InitializeComponent();
        AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnItemClick));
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
}
