using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MailDesk.Presentation.Contacts;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Desktop.Contacts;

/// <summary>
/// 聯絡人的檢視；資料與動作都在 <see cref="ContactsViewModel"/>。這裡只決定右側顯示詳情、表單、面板、多選的說明或沒有選取的說明，
/// 把清單的多選回報給 ViewModel，並提供三欄各自的預設焦點：通訊錄與群組是導覽區域、清單是清單區域、詳情是閱讀區域，
/// 所以 F6 的區域循環依序經過三欄。
/// </summary>
internal sealed partial class ContactsView : UserControl
{
    public ContactsView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        List.SelectionChanged += (_, _) =>
        {
            if (DataContext is ContactsViewModel contacts)
            {
                contacts.SetSelection([.. List.SelectedItems.OfType<ContactRowViewModel>().OrderBy(row => List.Items.IndexOf(row))]);
            }
        };
        UpdatePanels();
    }

    /// <summary>通訊錄與群組的窗格（導覽區域）。</summary>
    public FrameworkElement SourcesArea => SourcesPane;

    /// <summary>詳情的窗格（閱讀區域）。</summary>
    public FrameworkElement DetailPane => DetailArea;

    /// <summary>
    /// 把焦點移到一個區域：上次在那個窗格中擁有焦點的元素還在而且可見時回到它，否則用窗格的預設元素。
    /// 不是三欄之一的區域傳回 <see langword="false"/>，由外殼照常處理。
    /// </summary>
    public bool MoveFocusTo(FocusTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        FrameworkElement? pane = target.Region switch
        {
            FocusRegion.Navigation => SourcesPane,
            FocusRegion.List => ListArea,
            FocusRegion.Reading => DetailArea,
            _ => null,
        };
        if (pane is null)
        {
            return false;
        }

        if (target.Element is UIElement { IsVisible: true } element && IsWithin(pane, element) && element.Focus())
        {
            return true;
        }

        return target.Region switch
        {
            FocusRegion.Navigation => FocusSources(),
            FocusRegion.Reading => FocusDetail(),
            _ => FocusDefault(),
        };
    }

    /// <summary>清單區域的預設元素：選取的列，沒有時是第一列，清單是空的時是搜尋欄。</summary>
    public bool FocusDefault()
    {
        object? item = List.SelectedItem ?? (List.Items.Count > 0 ? List.Items[0] : null);
        return item is not null && FocusItem(List, item) || SearchBox.Focus();
    }

    /// <summary>通訊錄與群組窗格的預設元素：選取的項目，沒有時是第一個。</summary>
    public bool FocusSources()
    {
        object? item = SourceList.SelectedItem ?? (SourceList.Items.Count > 0 ? SourceList.Items[0] : null);
        return item is not null && FocusItem(SourceList, item) || SourceList.Focus();
    }

    /// <summary>詳情窗格的預設元素：表單的第一個欄位、面板的第一個控制項、詳情中第一個可以取得焦點的元素，或沒有選取與多選的說明。</summary>
    public bool FocusDetail()
    {
        if (Editor.Visibility == Visibility.Visible)
        {
            return DisplayNameBox.Focus();
        }

        if (NoSelection.Visibility == Visibility.Visible)
        {
            return NoSelection.Focus();
        }

        if (MultipleSelection.Visibility == Visibility.Visible)
        {
            return MultipleSelection.Focus();
        }

        FrameworkElement shown = PanelHost.Visibility == Visibility.Visible ? PanelHost : Detail;
        return shown.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)) && IsKeyboardFocusWithin;
    }

    private static bool FocusItem(ListBox list, object item)
    {
        list.ScrollIntoView(item);
        list.UpdateLayout();
        return list.ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem container && container.Focus();
    }

    private static bool IsWithin(DependencyObject ancestor, DependencyObject? node)
    {
        while (node is not null)
        {
            if (ReferenceEquals(node, ancestor))
            {
                return true;
            }

            node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }

        return false;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is ContactsViewModel old)
        {
            old.PropertyChanged -= OnViewModelChanged;
        }

        if (e.NewValue is ContactsViewModel current)
        {
            current.PropertyChanged += OnViewModelChanged;
        }

        UpdatePanels();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ContactsViewModel.Detail) or nameof(ContactsViewModel.Editor) or nameof(ContactsViewModel.Panel)
            or nameof(ContactsViewModel.IsMultipleSelection) or null or "")
        {
            UpdatePanels();
        }

        // 表單或面板開啟時，焦點已在詳情窗格（或剛按下命令）才把焦點移到它的第一個欄位；資料變動不搶走其他地方的焦點
        if (e.PropertyName is nameof(ContactsViewModel.Editor) or nameof(ContactsViewModel.Panel) && IsKeyboardFocusWithin
            && sender is ContactsViewModel contacts && (contacts.Editor is not null || contacts.Panel is not null))
        {
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, () => FocusDetail());
        }
    }

    private void UpdatePanels()
    {
        var contacts = DataContext as ContactsViewModel;
        bool editing = contacts?.Editor is not null;
        bool panel = !editing && contacts?.Panel is not null;
        bool multiple = !editing && !panel && contacts?.IsMultipleSelection == true;
        bool detail = !editing && !panel && !multiple && contacts?.Detail is not null;
        Editor.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        PanelHost.Visibility = panel ? Visibility.Visible : Visibility.Collapsed;
        MultipleSelection.Visibility = multiple ? Visibility.Visible : Visibility.Collapsed;
        Detail.Visibility = detail ? Visibility.Visible : Visibility.Collapsed;
        NoSelection.Visibility = editing || panel || multiple || detail ? Visibility.Collapsed : Visibility.Visible;
        NoInteractions.Visibility = contacts?.Detail is { Interactions.Count: > 0 } ? Visibility.Collapsed : Visibility.Visible;
        NoThreads.Visibility = contacts?.Detail is { Threads.Count: > 0 } ? Visibility.Collapsed : Visibility.Visible;
    }
}
