using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MailDesk.Presentation.Contacts;

namespace MailDesk.Desktop.Contacts;

/// <summary>
/// 聯絡人的檢視；資料與動作都在 <see cref="ContactsViewModel"/>。這裡只決定右側顯示詳情、表單、多選的說明或沒有選取的說明，
/// 把清單的多選回報給 ViewModel，並提供清單區域的預設焦點。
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
    }

    /// <summary>區域取得焦點時的預設元素：表單開啟時是表單的第一個欄位；否則是選取的列，沒有時是第一列，清單是空的時是搜尋欄。</summary>
    public bool FocusDefault()
    {
        if (Editor.Visibility == Visibility.Visible)
        {
            return DisplayNameBox.Focus();
        }

        object? item = List.SelectedItem ?? (List.Items.Count > 0 ? List.Items[0] : null);
        if (item is not null)
        {
            List.ScrollIntoView(item);
            List.UpdateLayout();
            if (List.ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem container && container.Focus())
            {
                return true;
            }
        }

        return SearchBox.Focus();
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
        if (e.PropertyName is nameof(ContactsViewModel.Detail) or nameof(ContactsViewModel.Editor) or nameof(ContactsViewModel.IsMultipleSelection) or null or "")
        {
            UpdatePanels();
        }

        // 表單開啟時把焦點移到第一個欄位；等版面套用之後才能取得焦點
        if (e.PropertyName == nameof(ContactsViewModel.Editor) && sender is ContactsViewModel { Editor: not null })
        {
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, () => DisplayNameBox.Focus());
        }
    }

    private void UpdatePanels()
    {
        var contacts = DataContext as ContactsViewModel;
        bool editing = contacts?.Editor is not null;
        bool multiple = !editing && contacts?.IsMultipleSelection == true;
        bool detail = !editing && !multiple && contacts?.Detail is not null;
        Editor.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        MultipleSelection.Visibility = multiple ? Visibility.Visible : Visibility.Collapsed;
        Detail.Visibility = detail ? Visibility.Visible : Visibility.Collapsed;
        NoSelection.Visibility = editing || multiple || detail ? Visibility.Collapsed : Visibility.Visible;
        NoInteractions.Visibility = contacts?.Detail is { Interactions.Count: > 0 } ? Visibility.Collapsed : Visibility.Visible;
        NoThreads.Visibility = contacts?.Detail is { Threads.Count: > 0 } ? Visibility.Collapsed : Visibility.Visible;
    }
}
