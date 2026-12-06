using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using MailDesk.DesignSystem.Mail;
using MailDesk.Presentation.Ai.Triage;

namespace MailDesk.Desktop.Ai.Triage;

/// <summary>「智慧整理」分頁的檢視；資料與流程都在 ViewModel。端點是遠端時，提醒以警示的樣式呈現。</summary>
internal sealed partial class SmartTriagePageView : UserControl
{
    private SmartTriagePageViewModel? _page;

    public SmartTriagePageView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_page is not null)
        {
            _page.PropertyChanged -= OnPageChanged;
        }

        _page = e.NewValue as SmartTriagePageViewModel;
        if (_page is not null)
        {
            _page.PropertyChanged += OnPageChanged;
        }

        UpdateSeverity();
    }

    private void OnPageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SmartTriagePageViewModel.IsRemote) or nameof(SmartTriagePageViewModel.CanEnable) or null or "")
        {
            UpdateSeverity();
        }
    }

    private void UpdateSeverity() =>
        EndpointNote.Severity = _page is { IsRemote: true } || _page is { CanEnable: false } ? NoticeSeverity.Warning : NoticeSeverity.Info;
}
