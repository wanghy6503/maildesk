using System.Windows;
using System.Windows.Threading;
using MailDesk.DesignSystem.Theming;
using MailDesk.Presentation.LocalArchive;

namespace MailDesk.Desktop.LocalArchive;

/// <summary>
/// 上傳目的地的選擇器：強制回應的視窗，列出有伺服器的帳號的資料夾與標籤。
/// 選定（按「上傳」、Enter 或在清單中按兩下）就關閉；Esc、取消或關閉視窗都是取消。
/// </summary>
internal sealed partial class UploadDestinationWindow
{
    private readonly UploadDestinationPickerViewModel _picker;

    public UploadDestinationWindow(UploadDestinationPickerViewModel picker, ThemeService theme)
    {
        ArgumentNullException.ThrowIfNull(picker);
        ArgumentNullException.ThrowIfNull(theme);
        _picker = picker;
        InitializeComponent();
        DataContext = picker;
        theme.Attach(this);
        Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => Destinations.Focus());
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);

        // 沒有選定就關閉視窗（標題列的關閉、Esc、Alt+F4）也是取消；已經有結果時沒有效果
        _picker.Cancel();
    }

    private void OnUploadClick(object sender, RoutedEventArgs e)
    {
        if (_picker.Confirm())
        {
            Close();
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();

    private void OnDestinationDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_picker.Selected is { } destination)
        {
            _picker.Choose(destination);
            Close();
        }
    }
}
