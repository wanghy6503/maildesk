using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MailDesk.Desktop.Shell;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Settings.Pages;

namespace MailDesk.Desktop.SettingsCenter;

/// <summary>
/// 設定中心的視窗。頁面的檢視依登錄的型別在第一次顯示時建立（資料內容是頁面的 ViewModel），之後切回同一頁時沿用；
/// 搜尋結果或深連結要求標示項目時，捲動到以 <c>SettingsCenter.ItemId</c> 標示的元素、把焦點移到其中第一個可以操作的控制項並短暫標示。
/// 關閉前請已建立的頁面確認（例如備份進行中）。
/// </summary>
internal sealed partial class SettingsCenterWindow : IConfirmationPresenter
{
    private static readonly TimeSpan HighlightDuration = TimeSpan.FromSeconds(2);

    private readonly SettingsCenterViewModel _center;
    private readonly IReadOnlyDictionary<string, Type> _views;
    private readonly Action<Task> _watch;
    private readonly Dictionary<string, FrameworkElement> _created = new(StringComparer.Ordinal);
    private ItemHighlightAdorner? _highlight;
    private SettingsItemHighlight? _pendingHighlight;
    private bool _closeAllowed;
    private bool _closing;

    /// <param name="center">設定中心的呈現模型；視窗關閉時釋放（連同所有已建立的頁面）。</param>
    /// <param name="views">頁面識別碼與它的檢視型別（以無參數的建構函式建立）。</param>
    /// <param name="watch">觀察背景工作（失敗只記錄）。</param>
    public SettingsCenterWindow(SettingsCenterViewModel center, IReadOnlyDictionary<string, Type> views, Action<Task> watch)
    {
        ArgumentNullException.ThrowIfNull(center);
        ArgumentNullException.ThrowIfNull(views);
        ArgumentNullException.ThrowIfNull(watch);
        _center = center;
        _views = views;
        _watch = watch;
        InitializeComponent();
        DataContext = center;
        center.Confirmations = new ConfirmationService(this);
        center.PropertyChanged += OnCenterChanged;
        center.HighlightRequested += OnHighlightRequested;
        PreviewKeyDown += OnPreviewKeyDown;
        Loaded += OnLoaded;
        ShowCurrentPage();
    }

    /// <summary>目前顯示的頁面檢視；分類沒有頁面時為 <see langword="null"/>。</summary>
    public FrameworkElement? CurrentView => PageHost.Content as FrameworkElement;

    public Task<ConfirmationResult> ShowAsync(ConfirmationDialog dialog) => DialogConfirmations.ShowAsync(Dialogs, dialog);

    /// <summary>在目前的頁面檢視中找到以 <c>SettingsCenter.ItemId</c> 標示為 <paramref name="itemId"/> 的元素。</summary>
    public FrameworkElement? FindItem(string itemId) =>
        CurrentView is { } view ? Descendants(view).OfType<FrameworkElement>().FirstOrDefault(element => SettingsCenter.GetItemId(element) == itemId) : null;

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closeAllowed)
        {
            return;
        }

        // 確認是非同步的：先取消這次關閉，確認可以關閉之後再關閉
        e.Cancel = true;
        if (!_closing)
        {
            _closing = true;
            _watch(ConfirmAndCloseAsync());
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _center.PropertyChanged -= OnCenterChanged;
        _center.HighlightRequested -= OnHighlightRequested;
        PageHost.Content = null;
        _created.Clear();
        _center.Dispose();
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (DependencyObject descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    private void OnCenterChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsCenterViewModel.CurrentPage) or nameof(SettingsCenterViewModel.SelectedPage))
        {
            ShowCurrentPage();
        }
    }

    private void ShowCurrentPage()
    {
        SettingsCenterPageEntry? entry = _center.SelectedPage;
        EmptyCategory.Visibility = entry is null && _center.SelectedCategory is not null ? Visibility.Visible : Visibility.Collapsed;
        if (entry?.Page is not { } page || !_views.TryGetValue(entry.Id, out Type? viewType))
        {
            PageHost.Content = null;
            return;
        }

        if (!_created.TryGetValue(entry.Id, out FrameworkElement? view))
        {
            view = (FrameworkElement)Activator.CreateInstance(viewType)!;
            view.DataContext = page;
            _created[entry.Id] = view;
        }

        if (!ReferenceEquals(PageHost.Content, view))
        {
            ClearHighlight();
            PageHost.Content = view;
            PageScroller.ScrollToTop();
        }
    }

    /// <summary>開啟時鍵盤焦點在搜尋；以深連結開啟到某個項目時改為那個項目。</summary>
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_pendingHighlight is { } pending)
        {
            _pendingHighlight = null;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => Highlight(pending));
        }
        else
        {
            SearchBox.Focus();
        }
    }

    private void OnHighlightRequested(object? sender, SettingsItemHighlight highlight)
    {
        // 視窗還沒有顯示時，項目等視窗載入之後才找得到
        if (!IsLoaded)
        {
            _pendingHighlight = highlight;
            return;
        }

        // 頁面的檢視可能剛放進來還沒有排版：等版面完成再尋找項目
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => Highlight(highlight));
    }

    private void Highlight(SettingsItemHighlight highlight)
    {
        if (_center.SelectedPage?.Id != highlight.PageId)
        {
            return;
        }

        // 自己處理項目的頁面先選取它；清單中的一列要選取之後才會有對應的元素
        if (_center.CurrentPage is ISettingsCenterItemTarget target && target.ShowItem(highlight.ItemId))
        {
            UpdateLayout();
        }

        if (FindItem(highlight.ItemId) is not { } item)
        {
            return;
        }

        item.BringIntoView();
        if (FirstFocusable(item) is { } control)
        {
            control.Focus();
        }

        ClearHighlight();
        if (AdornerLayer.GetAdornerLayer(item) is { } layer)
        {
            var adorner = new ItemHighlightAdorner(item, (Brush)FindResource("Md.Brush.Focus.Ring"));
            layer.Add(adorner);
            _highlight = adorner;
            var timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = HighlightDuration };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (ReferenceEquals(_highlight, adorner))
                {
                    ClearHighlight();
                }
            };
            timer.Start();
        }
    }

    private static UIElement? FirstFocusable(FrameworkElement item) =>
        item.Focusable && item.IsEnabled && item.IsVisible
            ? item
            : Descendants(item).OfType<UIElement>().FirstOrDefault(element => element.Focusable && element.IsEnabled && element.IsVisible && element is Control);

    private void ClearHighlight()
    {
        if (_highlight is { } adorner)
        {
            _highlight = null;
            AdornerLayer.GetAdornerLayer(adorner.AdornedElement)?.Remove(adorner);
        }
    }

    private void OnCategorySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CategoryList.SelectedItem is SettingsCenterCategory category && !ReferenceEquals(category, _center.SelectedCategory))
        {
            _watch(_center.SelectCategoryAsync(category));
        }
    }

    private void OnPageSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PageList.SelectedItem is SettingsCenterPageEntry page && !ReferenceEquals(page, _center.SelectedPage))
        {
            _watch(_center.SelectPageAsync(page));
        }
    }

    private void OnResultClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SettingsSearchResult result })
        {
            _watch(_center.OpenResultAsync(result));
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 快捷鍵頁錄製中的按鍵一律交給頁面
        if (Dialogs.IsOpen || _center.CurrentPage is ShortcutsPage { RecordingRow: not null })
        {
            return;
        }

        // Ctrl+E 與 Ctrl+F 回到搜尋（與主視窗的搜尋相同的按鍵）
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.E or Key.F)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
            return;
        }

        // 搜尋框中的 Esc 先清除文字
        if (e.Key == Key.Escape && SearchBox.IsKeyboardFocusWithin && _center.SearchText.Length > 0)
        {
            _center.SearchText = string.Empty;
            e.Handled = true;
        }
    }

    private async Task ConfirmAndCloseAsync()
    {
        try
        {
            // 沒有需要確認的事時確認會同步完成；先讓這次的關閉事件結束，關閉事件中再呼叫 Close 會被忽略，視窗就關不掉
            await Task.Yield();
            if (await _center.ConfirmCloseAsync())
            {
                _closeAllowed = true;
                Close();
            }
        }
        finally
        {
            _closing = false;
        }
    }

    /// <summary>在項目外圍畫一個圓角外框，短暫標示搜尋或深連結找到的項目。</summary>
    private sealed class ItemHighlightAdorner : Adorner
    {
        private readonly Pen _pen;

        public ItemHighlightAdorner(UIElement adorned, Brush brush)
            : base(adorned)
        {
            _pen = new Pen(brush, 2);
            _pen.Freeze();
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            var bounds = new Rect(AdornedElement.RenderSize);
            bounds.Inflate(4, 4);
            drawingContext.DrawRoundedRectangle(null, _pen, bounds, 6, 6);
        }
    }
}
