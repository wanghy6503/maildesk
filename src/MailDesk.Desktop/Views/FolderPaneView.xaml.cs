using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using MailDesk.Core.Mailbox;
using MailDesk.DesignSystem.Mail;
using MailDesk.Desktop.Input;
using MailDesk.Desktop.Operations;
using MailDesk.Desktop.Shell;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Compose.Management;
using MailDesk.Presentation.Conversion;
using MailDesk.Presentation.Folders;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Search;
using MailDesk.Presentation.Status;

namespace MailDesk.Desktop.Views;

/// <summary>資料夾窗格：上方是跨帳號的檢視，下方是各帳號的資料夾樹。</summary>
internal sealed partial class FolderPaneView : UserControl
{
    // 游標旁的說明與游標之間的距離
    private const double HintOffset = 16;

    private AccountStatusViewModel? _openStatus;

    public FolderPaneView()
    {
        InitializeComponent();
        AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnItemClick));
        AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnItemFocused));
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

    /// <summary>
    /// 拖曳經過一個項目：游標旁說明放開時會執行的動作，不接受時游標顯示不允許；
    /// 懸停在收合的資料夾上一段時間後展開它。
    /// </summary>
    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        NavigationItemViewModel? target = TargetOf(e.OriginalSource);
        Context?.MailOperations.DropExpansion.Hover(target as FolderNodeViewModel);
        string? hint = Context?.MailOperations.Drops is { } drops && target is not null && ThreadDragData.TryRead(e.Data, out IReadOnlyList<ThreadId>? threads)
            ? drops.HintFor(threads, target)
            : null;
        e.Effects = hint is null ? DragDropEffects.None : DragDropEffects.Move;
        if (hint is null)
        {
            DropHint.IsOpen = false;
            return;
        }

        Point position = e.GetPosition(this);
        DropHintText.Text = hint;
        DropHint.PlacementTarget = this;
        DropHint.HorizontalOffset = position.X + HintOffset;
        DropHint.VerticalOffset = position.Y + HintOffset;
        DropHint.IsOpen = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e)
    {
        // 移到窗格內的另一個項目時也會先離開；只有真的離開窗格才收起說明
        if (!IsMouseOverPane(e))
        {
            EndDrag();
        }
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        NavigationItemViewModel? target = TargetOf(e.OriginalSource);
        EndDrag();
        if (Context?.MailOperations.Drops is { } drops && target is not null && ThreadDragData.TryRead(e.Data, out IReadOnlyList<ThreadId>? threads))
        {
            drops.Drop(threads, target);
        }
    }

    private bool IsMouseOverPane(DragEventArgs e)
    {
        Point position = e.GetPosition(this);
        return position.X >= 0 && position.Y >= 0 && position.X < ActualWidth && position.Y < ActualHeight;
    }

    private void EndDrag()
    {
        DropHint.IsOpen = false;
        Context?.MailOperations.DropExpansion.Hover(null);
    }

    /// <summary>事件來源所在的導覽項目；不在導覽項目上（例如帳號列或空白處）時為 <see langword="null"/>。</summary>
    private static NavigationItemViewModel? TargetOf(object source)
    {
        for (DependencyObject? node = source as DependencyObject; node is not null; node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
        {
            if (node is NavItem { DataContext: NavigationItemViewModel item })
            {
                return item;
            }
        }

        return null;
    }

    /// <summary>導覽中的項目取得鍵盤焦點：它成為資料夾命令的作用對象（F2、Delete、命令列與命令面板）。</summary>
    private void OnItemFocused(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (Context is { } context && ItemOf(e.OriginalSource) is { } item && FolderCommandTargets.Of(item.DataContext) is { } target)
        {
            context.FolderManagement.Targets.Focused = target;
        }
    }

    /// <summary>
    /// 右鍵或右鍵選單鍵、Shift+F10：讓項目取得焦點、成為作用對象，以當下的可用性產生選單並直接開啟。
    /// 項目原本沒有選單，系統不會自己開啟任何東西，所以一定要在這裡處理事件並開啟選單。
    /// </summary>
    private async void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (Context is { } owner && ItemOf(e.OriginalSource) is { DataContext: SavedSearchItemViewModel saved } savedItem)
        {
            e.Handled = true;
            savedItem.Focus();
            OpenSavedSearchMenu(owner.Search.SavedSearches, saved, savedItem, fromKeyboard: e.CursorLeft < 0 || e.CursorTop < 0);
            return;
        }

        if (Context is not { } context || ItemOf(e.OriginalSource) is not { DataContext: { } node } item || FolderCommandTargets.Of(node) is null)
        {
            return;
        }

        e.Handled = true;
        item.Focus();

        // 由鍵盤開啟時沒有游標位置（座標是 -1），選單放在項目的下方
        bool fromKeyboard = e.CursorLeft < 0 || e.CursorTop < 0;
        IReadOnlyList<CommandMenuItem> items = await context.FolderManagement.MenuForAsync(node, context.Closing);
        if (items.Count == 0)
        {
            return;
        }

        var menu = new ContextMenu
        {
            PlacementTarget = item,
            Placement = fromKeyboard ? PlacementMode.Bottom : PlacementMode.MousePoint,
        };
        AutomationProperties.SetAutomationId(menu, "MailDesk.FolderPane.ItemMenu");
        foreach (Control control in CommandMenuItems.Create(items, context.ShowUnavailableReason))
        {
            menu.Items.Add(control);
        }

        // 帳號：寄件身分、簽名與範本的管理視窗（也可以從設定中心與撰寫檢視開啟）
        if (node is AccountNodeViewModel account && context.Compose.Management is { } management)
        {
            var manage = new MenuItem { Header = ComposeManagementStrings.Get("Menu.Manage") };
            AutomationProperties.SetAutomationId(manage, "MailDesk.FolderPane.ManageIdentities");
            manage.Click += (_, _) => management.Open(ComposeManagementPage.Identities, account.Id);
            menu.Items.Add(new Separator());
            menu.Items.Add(manage);
        }

        // 帳號：台灣繁體顯示的帳號覆寫（以範例資料啟動時沒有郵件資料庫，無法保存，不提供）
        if (node is AccountNodeViewModel displayed && context.ChineseDisplay.Settings.CanOverrideAccounts)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(AccountDisplayMenu(context, displayed.Id));
        }

        menu.IsOpen = true;
    }

    /// <summary>帳號覆寫的子選單：沿用全域設定與三個模式，勾選這個帳號目前的設定；選擇後立即保存。</summary>
    private static MenuItem AccountDisplayMenu(ShellContext context, AccountId account)
    {
        var menu = new MenuItem { Header = ChineseDisplayStrings.Get("Account.Menu"), Icon = CommandMenuItems.CreateIcon("Translate24") };
        AutomationProperties.SetAutomationId(menu, "MailDesk.FolderPane.ChineseDisplay");
        foreach (AccountConversionChoice choice in context.ChineseDisplay.Settings.AccountChoices(account))
        {
            var item = new MenuItem { Header = choice.Name, IsCheckable = true, IsChecked = choice.IsCurrent };
            AutomationProperties.SetAutomationId(item, "MailDesk.FolderPane.ChineseDisplay." + (choice.Mode?.ToString() ?? "Inherit"));
            item.Click += (_, _) => context.ChineseDisplay.SetAccountMode(account, choice.Mode, context.Closing);
            menu.Items.Add(item);
        }

        return menu;
    }

    /// <summary>已儲存的搜尋的右鍵選單：重新命名、上移、下移與刪除。由鍵盤開啟時放在項目的下方。</summary>
    private static void OpenSavedSearchMenu(SavedSearchesViewModel searches, SavedSearchItemViewModel saved, NavItem item, bool fromKeyboard)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = item,
            Placement = fromKeyboard ? PlacementMode.Bottom : PlacementMode.MousePoint,
        };
        AutomationProperties.SetAutomationId(menu, "MailDesk.FolderPane.SavedSearchMenu");
        menu.Items.Add(Entry("MailDesk.FolderPane.SavedSearch.Rename", "Saved.Rename", "Rename24", true, () => searches.Rename(saved)));
        menu.Items.Add(Entry("MailDesk.FolderPane.SavedSearch.MoveUp", "Saved.MoveUp", "ArrowUp24", searches.CanMoveUp(saved), () => searches.MoveUp(saved)));
        menu.Items.Add(Entry("MailDesk.FolderPane.SavedSearch.MoveDown", "Saved.MoveDown", "ArrowDown24", searches.CanMoveDown(saved), () => searches.MoveDown(saved)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Entry("MailDesk.FolderPane.SavedSearch.Delete", "Saved.Delete", "Delete24", true, () => searches.Delete(saved)));
        menu.IsOpen = true;

        static MenuItem Entry(string id, string labelKey, string icon, bool enabled, Action run)
        {
            var entry = new MenuItem { Header = SearchStrings.Get(labelKey), Icon = CommandMenuItems.CreateIcon(icon), IsEnabled = enabled };
            AutomationProperties.SetAutomationId(entry, id);
            entry.Click += (_, _) => run();
            return entry;
        }
    }

    /// <summary>事件來源所在的導覽項目或帳號列；不在任何項目上時為 <see langword="null"/>。</summary>
    private static NavItem? ItemOf(object source)
    {
        for (DependencyObject? node = source as DependencyObject; node is not null; node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
        {
            if (node is NavItem item)
            {
                return item;
            }
        }

        return null;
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

        if (ReferenceEquals(item, OutboxItem))
        {
            context.Outbox?.Open();
            return;
        }

        switch (item.DataContext)
        {
            case NavigationItemViewModel navigation:
                context.Folders.Navigate(navigation);
                break;
            case SavedSearchItemViewModel saved:
                context.Search.SavedSearches.Open(saved);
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
