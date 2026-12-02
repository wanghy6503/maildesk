using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;

namespace MailDesk.DesignSystem.Controls;

/// <summary>
/// 一組互斥的選項，例如閱讀窗格的位置或密度。永遠恰好選取一段；左右方向鍵在各段之間移動並同時選取，
/// Home 與 End 到第一段與最後一段。選取改變時引發 <see cref="System.Windows.Controls.Primitives.Selector.SelectionChanged"/>。
/// </summary>
/// <remarks>
/// 以單選清單實作，所以選取、鍵盤焦點與虛擬化都沿用清單的行為；
/// 輔助技術看到的是一個群組，其中每一段是選項按鈕，可以讀出與變更選取狀態。
/// 整組只佔一個 Tab 停駐點，與一組選項按鈕的慣例相同。
/// </remarks>
public class SegmentedControl : ListBox
{
    static SegmentedControl()
    {
        SelectionModeProperty.OverrideMetadata(typeof(SegmentedControl), new FrameworkPropertyMetadata(SelectionMode.Single));
        KeyboardNavigation.DirectionalNavigationProperty.OverrideMetadata(typeof(SegmentedControl), new FrameworkPropertyMetadata(KeyboardNavigationMode.Contained));
        KeyboardNavigation.TabNavigationProperty.OverrideMetadata(typeof(SegmentedControl), new FrameworkPropertyMetadata(KeyboardNavigationMode.Once));
    }

    protected override DependencyObject GetContainerForItemOverride() => new SegmentedItem();

    protected override bool IsItemItsOwnContainerOverride(object item) => item is SegmentedItem;

    protected override AutomationPeer OnCreateAutomationPeer() => new SegmentedControlAutomationPeer(this);

    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        // 清單允許以 Ctrl 加點擊取消選取；分段控制是互斥的選項，不能變成一段都沒選
        if (SelectedIndex < 0 && e.RemovedItems.Count == 1 && Items.Contains(e.RemovedItems[0]))
        {
            SelectedItem = e.RemovedItems[0];
            return;
        }

        base.OnSelectionChanged(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        int target = e.Key switch
        {
            Key.Left or Key.Up => SelectedIndex - 1,
            Key.Right or Key.Down => SelectedIndex + 1,
            Key.Home => 0,
            Key.End => Items.Count - 1,
            _ => int.MinValue,
        };

        if (target == int.MinValue)
        {
            base.OnKeyDown(e);
            return;
        }

        // 已經在頭尾時停在原地，不繞回另一端：與選項按鈕群組在 Windows 上的行為一致
        if (target >= 0 && target < Items.Count)
        {
            SelectedIndex = target;
            if (ItemContainerGenerator.ContainerFromIndex(target) is SegmentedItem item)
            {
                item.Focus();
            }
        }

        e.Handled = true;
    }

    private sealed class SegmentedControlAutomationPeer(SegmentedControl owner) : ListBoxAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;

        protected override string GetClassNameCore() => nameof(SegmentedControl);

        protected override ItemAutomationPeer CreateItemAutomationPeer(object item) => new SegmentedItemAutomationPeer(item, this);
    }

    private sealed class SegmentedItemAutomationPeer(object item, SelectorAutomationPeer owner) : ListBoxItemAutomationPeer(item, owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.RadioButton;

        protected override string GetClassNameCore() => nameof(SegmentedItem);
    }
}

/// <summary>分段控制中的一段。</summary>
public class SegmentedItem : ListBoxItem
{
}
