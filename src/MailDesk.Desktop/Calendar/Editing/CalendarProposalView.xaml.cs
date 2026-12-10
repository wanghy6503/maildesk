using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace MailDesk.Desktop.Calendar.Editing;

/// <summary>提議新時間的檢視：資料與行為都在 ViewModel；開啟時焦點在開始日期。</summary>
internal sealed partial class CalendarProposalView : UserControl
{
    public CalendarProposalView()
    {
        InitializeComponent();
        Loaded += (_, _) => Dispatcher.BeginInvoke(() => StartDate.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)), DispatcherPriority.Input);
    }
}
