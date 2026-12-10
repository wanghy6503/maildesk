using System.Collections;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using MailDesk.Presentation.Calendar;

namespace MailDesk.Desktop.Calendar;

/// <summary>
/// 行事曆的項目面板：為 <see cref="ItemsSource"/> 的每個項目顯示一個以 <see cref="ItemTemplate"/> 呈現的元素，由上而下排列。
/// </summary>
/// <remarks>
/// <para>
/// 檢視模型每次換上新的畫面都是新的清單；一般的項目控制項會因此拆除並重建所有的元素，事件很多時切換期間的停頓主要來自這裡。
/// 這個面板改為比對：鍵相同的項目（預設是項目本身）沿用原本的元素，內容是同一個物件時完全不動；其餘的項目依序沿用空出來的元素，
/// 只換掉內容（範本與元素都保留，只有繫結重新取值）；多出來的元素收起來備用，下次需要時再用。
/// 備用的元素保留最後的內容（隱藏的元素不會被看到、不在自動化樹中，也不會被當成畫面上的事件）：清除內容也要讓每個繫結重新取值，
/// 而且之後換回同樣的項目時（例如週與日檢視互換）可以以鍵找回它，完全不必更新。
/// 元素的數量因此不隨切換的次數增加，只隨同時顯示的最多項目數增加。
/// </para>
/// <para>
/// 比對延到下一次量測才做：收起來的檢視（例如切換到月檢視時的週格線）不量測，也就不比對，元素保留原樣；
/// 再顯示時只和那時的項目比對一次，回到同一段期間時什麼都不必改。
/// 只在來源換成另一個清單時比對，不追蹤清單本身的變更（檢視模型的清單建立之後不再改變）。
/// </para>
/// <para>
/// 有自動化名稱時對輔助技術是一個群組；子項依項目的順序列出（元素被沿用之後，視覺樹中的順序不一定是項目的順序），不含備用的元素。
/// </para>
/// </remarks>
internal class CalendarItemsPanel : Panel
{
    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource), typeof(IEnumerable), typeof(CalendarItemsPanel), new PropertyMetadata(null, (owner, _) => ((CalendarItemsPanel)owner).OnItemsSourceChanged()));

    public static readonly DependencyProperty ItemTemplateProperty = DependencyProperty.Register(
        nameof(ItemTemplate), typeof(DataTemplate), typeof(CalendarItemsPanel), new PropertyMetadata(null, (owner, _) => ((CalendarItemsPanel)owner).OnItemTemplateChanged()));

    public static readonly DependencyProperty ItemTemplateSelectorProperty = DependencyProperty.Register(
        nameof(ItemTemplateSelector), typeof(DataTemplateSelector), typeof(CalendarItemsPanel), new PropertyMetadata(null, (owner, _) => ((CalendarItemsPanel)owner).OnItemTemplateChanged()));

    private readonly List<ContentPresenter> _shown = [];
    private readonly List<ContentPresenter> _spare = [];
    private bool _stale;

    /// <summary>要顯示的項目；換成另一個清單時比對並沿用元素。</summary>
    public IEnumerable? ItemsSource
    {
        get => (IEnumerable?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    /// <summary>每個項目的範本。</summary>
    public DataTemplate? ItemTemplate
    {
        get => (DataTemplate?)GetValue(ItemTemplateProperty);
        set => SetValue(ItemTemplateProperty, value);
    }

    /// <summary>
    /// 依項目選擇範本（例如事件與「還有 N 個」）；空出來的元素優先給同一種（<see cref="KindOf"/>）的項目，範本不必重新建立。
    /// </summary>
    public DataTemplateSelector? ItemTemplateSelector
    {
        get => (DataTemplateSelector?)GetValue(ItemTemplateSelectorProperty);
        set => SetValue(ItemTemplateSelectorProperty, value);
    }

    /// <summary>顯示中的元素，依項目的順序；每個元素的 <see cref="ContentPresenter.Content"/> 是它的項目。</summary>
    protected IReadOnlyList<ContentPresenter> Shown => _shown;

    /// <summary>顯示某個項目的元素；項目不在畫面上時為 <see langword="null"/>。</summary>
    public FrameworkElement? ElementFor(object item)
    {
        EnsureCurrent();
        return _shown.Find(element => Equals(element.Content, item));
    }

    /// <summary>
    /// 比對新舊項目時的鍵：鍵相同的項目沿用同一個元素。日子與月的格子以日期為鍵（相鄰兩個月的格線共有的那幾天沿用原本的格子），
    /// 其他的項目是項目本身（以它的相等比較）。
    /// </summary>
    protected virtual object KeyOf(object item) => item switch
    {
        CalendarDayViewModel day => day.Date,
        CalendarMonthCellViewModel cell => cell.Date,
        _ => item,
    };

    /// <summary>項目的種類（使用不同範本的項目是不同的種類）；預設只有一種。</summary>
    protected virtual object KindOf(object item) => string.Empty;

    protected sealed override Size MeasureOverride(Size availableSize)
    {
        EnsureCurrent();
        return MeasureItems(availableSize);
    }

    /// <summary>量測顯示中的元素（<see cref="Shown"/>）；預設由上而下排列。</summary>
    protected virtual Size MeasureItems(Size availableSize)
    {
        double width = 0;
        double height = 0;
        foreach (ContentPresenter element in _shown)
        {
            element.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            width = Math.Max(width, element.DesiredSize.Width);
            height += element.DesiredSize.Height;
        }

        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double top = 0;
        foreach (ContentPresenter element in _shown)
        {
            double height = element.DesiredSize.Height;
            element.Arrange(new Rect(0, top, finalSize.Width, height));
            top += height;
        }

        return finalSize;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new ItemsPeer(this);

    private void OnItemsSourceChanged()
    {
        _stale = true;
        InvalidateMeasure();
    }

    private void EnsureCurrent()
    {
        if (_stale)
        {
            _stale = false;
            Reconcile();
        }
    }

    private void Reconcile()
    {
        List<object> items = ItemsSource?.Cast<object>().ToList() ?? [];

        // 先讓鍵相同的項目取回原本的元素（顯示中的優先，其次是備用的）
        var byKey = new Dictionary<object, ContentPresenter>();
        foreach (ContentPresenter element in _shown.Concat(_spare))
        {
            if (element.Content is { } content)
            {
                byKey.TryAdd(KeyOf(content), element);
            }
        }

        var assigned = new ContentPresenter?[items.Count];
        for (int index = 0; index < items.Count; index++)
        {
            if (byKey.Remove(KeyOf(items[index]), out ContentPresenter? element))
            {
                assigned[index] = element;
            }
        }

        // 其餘的項目依原本的順序使用空出來的同一種元素（同一個位置的格子沿用同一個元素），再來是備用的；
        // 沒有同一種時才用另一種（要換範本），都沒有時才建立
        var taken = new HashSet<ContentPresenter>(assigned.OfType<ContentPresenter>());
        var freed = new Dictionary<object, Queue<ContentPresenter>>();
        List<ContentPresenter> focused = [];
        foreach (ContentPresenter element in _shown.Concat(_spare).Where(element => !taken.Contains(element)))
        {
            // 有鍵盤焦點的元素不拿來顯示另一個項目（焦點會停在一個換了內容的事件上，按 Enter 開啟的是另一個事件）；
            // 它收起來備用，焦點跟著離開，與元素被拆除時相同
            if (element.IsKeyboardFocusWithin)
            {
                focused.Add(element);
                continue;
            }

            object kind = element.Content is { } content ? KindOf(content) : string.Empty;
            if (!freed.TryGetValue(kind, out Queue<ContentPresenter>? queue))
            {
                freed[kind] = queue = new Queue<ContentPresenter>();
            }

            queue.Enqueue(element);
        }

        _shown.Clear();
        _spare.Clear();
        for (int index = 0; index < items.Count; index++)
        {
            ContentPresenter element = assigned[index] ?? Take(KindOf(items[index])) ?? Create();
            if (!Equals(element.Content, items[index]))
            {
                element.Content = items[index];
            }

            if (element.Visibility != Visibility.Visible)
            {
                element.Visibility = Visibility.Visible;
            }

            _shown.Add(element);
        }

        foreach (ContentPresenter element in freed.Values.SelectMany(queue => queue).Concat(focused))
        {
            if (element.Visibility != Visibility.Collapsed)
            {
                element.Visibility = Visibility.Collapsed;
            }

            _spare.Add(element);
        }

        ContentPresenter? Take(object kind)
        {
            if (freed.TryGetValue(kind, out Queue<ContentPresenter>? same) && same.Count > 0)
            {
                return same.Dequeue();
            }

            return freed.Values.FirstOrDefault(queue => queue.Count > 0)?.Dequeue();
        }
    }

    private ContentPresenter Create()
    {
        var element = new ContentPresenter { ContentTemplate = ItemTemplate, ContentTemplateSelector = ItemTemplateSelector };
        Children.Add(element);
        return element;
    }

    private void OnItemTemplateChanged()
    {
        foreach (UIElement child in Children)
        {
            var element = (ContentPresenter)child;
            element.ContentTemplate = ItemTemplate;
            element.ContentTemplateSelector = ItemTemplateSelector;
        }
    }

    private sealed class ItemsPeer(CalendarItemsPanel owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;

        protected override string GetClassNameCore() => nameof(CalendarItemsPanel);

        protected override bool IsControlElementCore() => !string.IsNullOrEmpty(AutomationProperties.GetName(Owner));

        protected override bool IsContentElementCore() => IsControlElementCore();

        protected override List<AutomationPeer>? GetChildrenCore()
        {
            List<AutomationPeer>? children = base.GetChildrenCore();
            if (children is null)
            {
                return null;
            }

            var panel = (CalendarItemsPanel)Owner;
            var order = new Dictionary<UIElement, int>();
            for (int index = 0; index < panel._shown.Count; index++)
            {
                order[panel._shown[index]] = index;
            }

            // 每個子項屬於面板的哪一個元素；不屬於顯示中的元素（備用的）不列出
            return [.. children
                .Select(peer => (Peer: peer, Index: peer is UIElementAutomationPeer { Owner: { } element } && ContainerOf(panel, element) is { } container && order.TryGetValue(container, out int index) ? index : -1))
                .Where(entry => entry.Index >= 0)
                .OrderBy(entry => entry.Index)
                .Select(entry => entry.Peer)];
        }

        private static UIElement? ContainerOf(CalendarItemsPanel panel, DependencyObject element)
        {
            for (DependencyObject? node = element; node is not null; node = VisualTreeHelper.GetParent(node))
            {
                if (VisualTreeHelper.GetParent(node) == panel)
                {
                    return node as UIElement;
                }
            }

            return null;
        }
    }
}

/// <summary>
/// 以相同大小的格子排列的 <see cref="CalendarItemsPanel"/>（與 <see cref="UniformGrid"/> 相同的排法）：
/// 欄數是 <see cref="Columns"/>（0 時是項目數，排成一列），列數是 <see cref="Rows"/>（0 時依項目數與欄數決定）。
/// </summary>
internal sealed class CalendarUniformItemsPanel : CalendarItemsPanel
{
    public static readonly DependencyProperty ColumnsProperty = DependencyProperty.Register(
        nameof(Columns), typeof(int), typeof(CalendarUniformItemsPanel), new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty RowsProperty = DependencyProperty.Register(
        nameof(Rows), typeof(int), typeof(CalendarUniformItemsPanel), new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public int Columns
    {
        get => (int)GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    public int Rows
    {
        get => (int)GetValue(RowsProperty);
        set => SetValue(RowsProperty, value);
    }

    protected override Size MeasureItems(Size availableSize)
    {
        (int columns, int rows) = Grid();
        var cell = new Size(availableSize.Width / columns, availableSize.Height / rows);
        double width = 0;
        double height = 0;
        foreach (ContentPresenter element in Shown)
        {
            element.Measure(cell);
            width = Math.Max(width, element.DesiredSize.Width);
            height = Math.Max(height, element.DesiredSize.Height);
        }

        return new Size(width * columns, height * rows);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        (int columns, int rows) = Grid();
        double width = finalSize.Width / columns;
        double height = finalSize.Height / rows;
        for (int index = 0; index < Shown.Count; index++)
        {
            Shown[index].Arrange(new Rect(index % columns * width, index / columns * height, width, height));
        }

        return finalSize;
    }

    private (int Columns, int Rows) Grid()
    {
        int count = Math.Max(1, Shown.Count);
        int columns = Columns > 0 ? Columns : count;
        int rows = Rows > 0 ? Rows : (count + columns - 1) / columns;
        return (columns, Math.Max(1, rows));
    }
}
