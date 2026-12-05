using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using MailDesk.Presentation.ActivityDetails;

namespace MailDesk.Desktop.ActivityDetails;

/// <summary>
/// 活動明細中「等待送出的變更」這一段的檢視；資料與動作都在 <see cref="ActivityViewModel"/>，
/// 這裡只在沒有任何變更時顯示說明。
/// </summary>
internal sealed partial class ActivityDetailsView : UserControl
{
    public ActivityDetailsView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is ActivityViewModel old)
        {
            old.PropertyChanged -= OnViewModelChanged;
        }

        if (e.NewValue is ActivityViewModel current)
        {
            current.PropertyChanged += OnViewModelChanged;
        }

        UpdateEmpty();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ActivityViewModel.HasItems) or null or "")
        {
            UpdateEmpty();
        }
    }

    private void UpdateEmpty() =>
        Empty.Visibility = DataContext is ActivityViewModel { HasItems: true } ? Visibility.Collapsed : Visibility.Visible;
}
