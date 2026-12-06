using System.Collections.Specialized;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace MailDesk.DesignSystem.Controls;

/// <summary>
/// 可以新增與移除的編輯列（例如規則的條件與動作）：每一列是項目樣板的內容加上一個移除按鈕，清單下方是新增按鈕。
/// 清單只要求新增（<see cref="AddCommand"/>）與移除（<see cref="RemoveCommand"/>，參數是項目），由擁有資料的一方實際改變
/// <see cref="ItemsControl.ItemsSource"/>。
/// </summary>
/// <remarks>
/// <para>
/// 鍵盤：列中的欄位、移除按鈕與新增按鈕都是 Tab 鍵的停駐點，以 Enter 或空白鍵按下按鈕。以新增按鈕新增之後，焦點移到新的一列的第一個欄位；
/// 以移除按鈕移除之後，焦點移到同一個位置的列（移除的是最後一列時是新的最後一列）的第一個欄位，沒有列時移到新增按鈕，焦點不會遺失。
/// </para>
/// <para>
/// 輔助技術：每一列是一個群組，名稱取自項目的 <see cref="ItemNamePath"/>（例如「條件 1」）；移除按鈕的名稱與工具提示取自
/// <see cref="RemoveNamePath"/>（例如「移除條件 1」）；新增按鈕的名稱是 <see cref="AddLabel"/>。
/// </para>
/// </remarks>
public class RowList : ItemsControl
{
    /// <summary>新增按鈕在樣板中的名稱。</summary>
    public const string AddButtonPart = "PART_AddButton";

    public static readonly DependencyProperty AddCommandProperty = DependencyProperty.Register(
        nameof(AddCommand), typeof(ICommand), typeof(RowList), new PropertyMetadata(null));

    public static readonly DependencyProperty AddLabelProperty = DependencyProperty.Register(
        nameof(AddLabel), typeof(string), typeof(RowList), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty RemoveCommandProperty = DependencyProperty.Register(
        nameof(RemoveCommand), typeof(ICommand), typeof(RowList), new PropertyMetadata(null));

    public static readonly DependencyProperty ItemNamePathProperty = DependencyProperty.Register(
        nameof(ItemNamePath), typeof(string), typeof(RowList), new PropertyMetadata(null));

    public static readonly DependencyProperty RemoveNamePathProperty = DependencyProperty.Register(
        nameof(RemoveNamePath), typeof(string), typeof(RowList), new PropertyMetadata(null));

    private bool _focusNewRow;
    private int? _focusAfterRemove;

    static RowList()
    {
        IsTabStopProperty.OverrideMetadata(typeof(RowList), new FrameworkPropertyMetadata(false));
    }

    public RowList()
    {
        AddRowCommand = new DelegateCommand(_ => AddCommand?.CanExecute(null) == true, _ => Add());
    }

    /// <summary>新增一列的命令（沒有參數）。命令不能執行時新增按鈕停用。</summary>
    public ICommand? AddCommand
    {
        get => (ICommand?)GetValue(AddCommandProperty);
        set => SetValue(AddCommandProperty, value);
    }

    /// <summary>新增按鈕的文字與輔助名稱。</summary>
    public string AddLabel
    {
        get => (string)GetValue(AddLabelProperty);
        set => SetValue(AddLabelProperty, value);
    }

    /// <summary>移除一列的命令；參數是項目。</summary>
    public ICommand? RemoveCommand
    {
        get => (ICommand?)GetValue(RemoveCommandProperty);
        set => SetValue(RemoveCommandProperty, value);
    }

    /// <summary>項目上作為列的輔助名稱的屬性路徑。</summary>
    public string? ItemNamePath
    {
        get => (string?)GetValue(ItemNamePathProperty);
        set => SetValue(ItemNamePathProperty, value);
    }

    /// <summary>項目上作為移除按鈕的輔助名稱與工具提示的屬性路徑。</summary>
    public string? RemoveNamePath
    {
        get => (string?)GetValue(RemoveNamePathProperty);
        set => SetValue(RemoveNamePathProperty, value);
    }

    /// <summary>樣板中的新增按鈕使用的命令：新增之後焦點移到新的一列。</summary>
    public ICommand AddRowCommand { get; }

    /// <summary>樣板中的新增按鈕；還沒套用樣板時為 <see langword="null"/>。</summary>
    protected internal FrameworkElement? AddButton { get; private set; }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        AddButton = GetTemplateChild(AddButtonPart) as FrameworkElement;
    }

    protected override DependencyObject GetContainerForItemOverride() => new RowListItem();

    protected override bool IsItemItsOwnContainerOverride(object item) => item is RowListItem;

    protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
    {
        base.PrepareContainerForItemOverride(element, item);
        var container = (RowListItem)element;
        container.Owner = this;
        if (ItemNamePath is { Length: > 0 } namePath)
        {
            BindingOperations.SetBinding(container, AutomationProperties.NameProperty, new Binding(namePath) { Source = item });
        }

        if (RemoveNamePath is { Length: > 0 } removePath)
        {
            BindingOperations.SetBinding(container, RowListItem.RemoveNameProperty, new Binding(removePath) { Source = item });
        }
    }

    protected override void ClearContainerForItemOverride(DependencyObject element, object item)
    {
        base.ClearContainerForItemOverride(element, item);
        var container = (RowListItem)element;
        container.Owner = null;
        BindingOperations.ClearBinding(container, AutomationProperties.NameProperty);
        BindingOperations.ClearBinding(container, RowListItem.RemoveNameProperty);
    }

    protected override void OnItemsChanged(NotifyCollectionChangedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnItemsChanged(e);
        if (_focusNewRow && e.Action == NotifyCollectionChangedAction.Add)
        {
            _focusNewRow = false;
            FocusRow(e.NewStartingIndex >= 0 ? e.NewStartingIndex : Items.Count - 1);
        }
        else if (_focusAfterRemove is int index && e.Action is NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Reset)
        {
            _focusAfterRemove = null;
            if (Items.Count == 0)
            {
                AddButton?.Focus();
            }
            else
            {
                FocusRow(Math.Min(index, Items.Count - 1));
            }
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new ItemsControlAutomationPeerForRows(this);

    /// <summary>移除按鈕要求移除它所在的列。</summary>
    internal void Remove(RowListItem container)
    {
        object item = ItemContainerGenerator.ItemFromContainer(container);
        int index = ItemContainerGenerator.IndexFromContainer(container);
        if (index < 0 || RemoveCommand is not { } command || !command.CanExecute(item))
        {
            return;
        }

        _focusAfterRemove = index;
        command.Execute(item);
        if (_focusAfterRemove is not null && Items.IndexOf(item) >= 0)
        {
            // 擁有資料的一方沒有移除它（例如拒絕）：不再等待
            _focusAfterRemove = null;
        }
    }

    private static UIElement? FirstFocusable(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is UIElement { Focusable: true, IsEnabled: true, Visibility: Visibility.Visible } element
                && KeyboardNavigation.GetIsTabStop(element)
                && child is not RowListItem)
            {
                return element;
            }

            if (child is UIElement { Visibility: not Visibility.Visible })
            {
                continue;
            }

            if (FirstFocusable(child) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private void Add()
    {
        if (AddCommand is not { } command || !command.CanExecute(null))
        {
            return;
        }

        _focusNewRow = true;
        command.Execute(null);
        _focusNewRow = false;
    }

    private void FocusRow(int index)
    {
        // 新的容器要排列一次才會產生
        UpdateLayout();
        if (ItemContainerGenerator.ContainerFromIndex(index) is RowListItem container)
        {
            container.ApplyTemplate();
            (FirstFocusable(container) ?? container.RemoveButton)?.Focus();
        }
    }

    /// <summary>列的容器以群組回報給輔助技術，名稱是 <see cref="ItemNamePath"/> 的值。</summary>
    private sealed class ItemsControlAutomationPeerForRows(RowList owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.List;

        protected override string GetClassNameCore() => nameof(RowList);
    }
}

/// <summary><see cref="RowList"/> 的一列：項目樣板的內容與一個移除按鈕。</summary>
public class RowListItem : ContentControl
{
    /// <summary>移除按鈕在樣板中的名稱。</summary>
    public const string RemoveButtonPart = "PART_RemoveButton";

    public static readonly DependencyProperty RemoveNameProperty = DependencyProperty.Register(
        nameof(RemoveName), typeof(string), typeof(RowListItem), new PropertyMetadata(string.Empty));

    static RowListItem()
    {
        FocusableProperty.OverrideMetadata(typeof(RowListItem), new FrameworkPropertyMetadata(false));
        IsTabStopProperty.OverrideMetadata(typeof(RowListItem), new FrameworkPropertyMetadata(false));
    }

    public RowListItem()
    {
        RemoveRowCommand = new DelegateCommand(_ => Owner?.RemoveCommand is { } command && command.CanExecute(Content), _ => Owner?.Remove(this));
    }

    /// <summary>移除按鈕的輔助名稱與工具提示。</summary>
    public string RemoveName
    {
        get => (string)GetValue(RemoveNameProperty);
        set => SetValue(RemoveNameProperty, value);
    }

    /// <summary>樣板中的移除按鈕使用的命令。</summary>
    public ICommand RemoveRowCommand { get; }

    internal RowList? Owner { get; set; }

    internal FrameworkElement? RemoveButton { get; private set; }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        RemoveButton = GetTemplateChild(RemoveButtonPart) as FrameworkElement;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new RowPeer(this);

    private sealed class RowPeer(RowListItem owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;

        protected override string GetClassNameCore() => nameof(RowListItem);
    }
}

/// <summary>以委派實作的命令；可用性在 WPF 重新查詢命令時重新判斷。</summary>
internal sealed class DelegateCommand(Predicate<object?> canExecute, Action<object?> execute) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => canExecute(parameter);

    public void Execute(object? parameter) => execute(parameter);
}
