using System.Collections.Specialized;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace MailDesk.DesignSystem.Controls;

/// <summary>要求把清單中的一個項目移到另一個位置。</summary>
/// <param name="item">移動的項目。</param>
/// <param name="from">目前的位置（從 0 開始）。</param>
/// <param name="to">新的位置（從 0 開始），以移動之後的清單計算。</param>
public sealed class ListMoveRequestedEventArgs(object item, int from, int to) : EventArgs
{
    public object Item { get; } = item;

    public int From { get; } = from;

    public int To { get; } = to;
}

/// <summary>
/// 可以調整順序的單選清單（例如規則）：選取的項目以 Alt+向上鍵、Alt+向下鍵移動，或以滑鼠拖曳到其他位置。
/// 清單只要求移動（<see cref="MoveRequested"/>），由擁有資料的一方實際移動並更新 <see cref="ItemsControl.ItemsSource"/>
/// （可以是非同步的，例如先寫入再重新讀取）。
/// </summary>
/// <remarks>
/// <para>
/// 項目移到新的位置之後，清單選取它、捲動到它，並以輔助技術的通知說明新的位置；要求移動時清單有鍵盤焦點的話，焦點也回到那個項目。
/// 在項目中的按鈕（例如開關）上按下滑鼠不會開始拖曳。
/// </para>
/// <para>輔助技術的說明預設是調整順序的按鍵（<see cref="ControlStrings.ReorderHelp"/>），呼叫端可以另外指定。</para>
/// </remarks>
public class ReorderList : ListBox
{
    private const string DragFormat = "MailDesk.ReorderList.Item";

    private object? _following;
    private bool _focusFollowing;
    private Point? _dragStart;
    private object? _dragItem;

    public ReorderList()
    {
        SelectionMode = SelectionMode.Single;
        AllowDrop = true;
        AutomationProperties.SetHelpText(this, ControlStrings.ReorderHelp);
    }

    /// <summary>使用者要求移動一個項目（鍵盤或拖曳）。只在位置真的改變時引發。</summary>
    public event EventHandler<ListMoveRequestedEventArgs>? MoveRequested;

    /// <summary>
    /// 鍵盤要求的移動：Alt+向上鍵是往前一個位置（-1），Alt+向下鍵是往後一個位置（+1），其他按鍵是 0。
    /// <paramref name="key"/> 是實際的按鍵（按住 Alt 時 WPF 回報的系統按鍵）。
    /// </summary>
    public static int MoveOffset(Key key, ModifierKeys modifiers) => (key, modifiers) switch
    {
        (Key.Up, ModifierKeys.Alt) => -1,
        (Key.Down, ModifierKeys.Alt) => 1,
        _ => 0,
    };

    /// <summary>
    /// 要求把選取的項目往前或往後移動 <paramref name="offset"/> 個位置；沒有選取、位置不變或超出清單時不做任何事。
    /// </summary>
    /// <returns>引發了 <see cref="MoveRequested"/>。</returns>
    public bool RequestMove(int offset)
    {
        int from = SelectedIndex;
        if (from < 0 || offset == 0 || SelectedItem is not { } item)
        {
            return false;
        }

        return Request(item, from, from + offset);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        int offset = MoveOffset(key, e.KeyboardDevice.Modifiers);
        if (offset != 0)
        {
            // 在邊界時按鍵仍視為已處理：Alt+方向鍵不應該變成其他操作
            RequestMove(offset);
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void OnItemsChanged(NotifyCollectionChangedEventArgs e)
    {
        base.OnItemsChanged(e);
        if (_following is not { } item)
        {
            return;
        }

        int index = Items.IndexOf(item);
        if (index < 0)
        {
            return;
        }

        _following = null;
        bool focus = _focusFollowing;
        _focusFollowing = false;
        SelectedItem = item;
        ScrollIntoView(item);
        if (focus)
        {
            // 容器可能因移動而重新產生，排列一次才找得到它
            UpdateLayout();
            (ItemContainerGenerator.ContainerFromItem(item) as UIElement)?.Focus();
        }

        UIElementAutomationPeer.FromElement(this)?.RaiseNotificationEvent(
            AutomationNotificationKind.ActionCompleted,
            AutomationNotificationProcessing.ImportantMostRecent,
            string.Format(System.Globalization.CultureInfo.CurrentCulture, System.Text.CompositeFormat.Parse(ControlStrings.MovedTo), index + 1, Items.Count),
            "MailDesk.ReorderList.Moved");
    }

    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        base.OnSelectionChanged(e);

        // 使用者選了別的項目：之前要求的移動不再帶動選取
        if (_following is not null && !ReferenceEquals(SelectedItem, _following))
        {
            _following = null;
            _focusFollowing = false;
        }
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPreviewMouseLeftButtonDown(e);
        DependencyObject? source = e.OriginalSource as DependencyObject;
        _dragItem = IsInsideButton(source) ? null : ContainerFrom(source) is { } container ? ItemContainerGenerator.ItemFromContainer(container) : null;
        _dragStart = _dragItem is null ? null : e.GetPosition(this);
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPreviewMouseMove(e);
        if (e.LeftButton != MouseButtonState.Pressed || _dragStart is not { } start || _dragItem is not { } item)
        {
            return;
        }

        Vector distance = e.GetPosition(this) - start;
        if (Math.Abs(distance.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(distance.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _dragStart = null;
        _dragItem = null;
        DragDrop.DoDragDrop(this, new DataObject(DragFormat, item), DragDropEffects.Move);
    }

    protected override void OnDragOver(DragEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnDragOver(e);
        e.Effects = e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    protected override void OnDrop(DragEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnDrop(e);
        if (e.Data.GetData(DragFormat) is not { } item)
        {
            return;
        }

        int from = Items.IndexOf(item);
        if (from < 0)
        {
            return;
        }

        e.Handled = true;
        Request(item, from, DropIndex(from, e.OriginalSource as DependencyObject, e.GetPosition(this)));
    }

    private static bool IsInsideButton(DependencyObject? element)
    {
        for (DependencyObject? current = element; current is not null and not ListBoxItem; current = ParentOf(current))
        {
            if (current is ButtonBase)
            {
                return true;
            }
        }

        return false;
    }

    private static DependencyObject? ParentOf(DependencyObject element) =>
        element is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);

    private ListBoxItem? ContainerFrom(DependencyObject? element)
    {
        for (DependencyObject? current = element; current is not null && !ReferenceEquals(current, this); current = ParentOf(current))
        {
            if (current is ListBoxItem container)
            {
                return container;
            }
        }

        return null;
    }

    /// <summary>放下的位置：放在一個項目的上半部是它的位置，下半部是它之後；以移除拖曳的項目之後的清單計算。</summary>
    private int DropIndex(int from, DependencyObject? target, Point position)
    {
        if (ContainerFrom(target) is not { } container)
        {
            return Items.Count - 1;
        }

        int index = ItemContainerGenerator.IndexFromContainer(container);
        Point inside = TranslatePoint(position, container);
        int insertion = inside.Y > container.ActualHeight / 2 ? index + 1 : index;
        return Math.Clamp(insertion > from ? insertion - 1 : insertion, 0, Items.Count - 1);
    }

    private bool Request(object item, int from, int to)
    {
        if (to < 0 || to >= Items.Count || to == from)
        {
            return false;
        }

        _following = item;
        _focusFollowing = IsKeyboardFocusWithin;
        MoveRequested?.Invoke(this, new ListMoveRequestedEventArgs(item, from, to));
        return true;
    }
}
