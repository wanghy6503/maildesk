using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using MailDesk.Presentation.Outbox;

namespace MailDesk.Desktop.Outbox;

/// <summary>
/// 待寄匣的檢視；資料與動作都在 <see cref="OutboxViewModel"/>。這裡只把清單依組分組、在沒有郵件或沒有選取時顯示說明，
/// 並提供清單區域的預設焦點。
/// </summary>
internal sealed partial class OutboxView : UserControl
{
    public OutboxView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    /// <summary>區域取得焦點時的預設元素：選取的列，沒有時是第一列，清單是空的時是清單本身。</summary>
    public bool FocusDefault()
    {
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

        return List.Focus();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is OutboxViewModel old)
        {
            old.PropertyChanged -= OnViewModelChanged;
        }

        if (e.NewValue is OutboxViewModel current)
        {
            current.PropertyChanged += OnViewModelChanged;
            ICollectionView view = CollectionViewSource.GetDefaultView(current.Rows);
            if (view.GroupDescriptions.Count == 0)
            {
                view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(OutboxRowViewModel.GroupTitle)));
            }
        }

        UpdatePlaceholders();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(OutboxViewModel.HasEntries) or nameof(OutboxViewModel.Detail) or null or "")
        {
            UpdatePlaceholders();
        }
    }

    private void UpdatePlaceholders()
    {
        var outbox = DataContext as OutboxViewModel;
        Empty.Visibility = outbox is { HasEntries: true } ? Visibility.Collapsed : Visibility.Visible;
        bool hasDetail = outbox?.Detail is not null;
        Detail.Visibility = hasDetail ? Visibility.Visible : Visibility.Collapsed;
        NoSelection.Visibility = hasDetail ? Visibility.Collapsed : Visibility.Visible;
    }
}
