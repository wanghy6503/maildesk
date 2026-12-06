using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Reminders;

namespace MailDesk.Desktop.Reminders;

/// <summary>
/// 以強制回應視窗顯示提醒的選擇器（撰寫檢視的「自訂日期與時間…」：撰寫檢視可能在獨立視窗中，不能用主視窗的覆蓋介面）。
/// 擁有者是目前作用中的視窗，沒有時是主視窗。選擇器關閉（選了、確認或取消）時視窗跟著關閉；Esc 或關閉視窗是取消。
/// 視窗關閉之後才返回。
/// </summary>
internal sealed class ReminderPickerDialog : IOverlayPresenter
{
    public void Show(OverlayViewModel overlay)
    {
        ArgumentNullException.ThrowIfNull(overlay);
        Window? owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive) ?? Application.Current?.MainWindow;
        var view = new ReminderPickerView { DataContext = overlay, Margin = new Thickness(0) };
        var window = new Window
        {
            Content = view,
            Title = (overlay as ReminderPickerViewModel)?.Title ?? string.Empty,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
        };
        window.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "Md.Brush.Surface.Content");
        if (owner is { IsLoaded: true })
        {
            window.Owner = owner;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        void OnOverlayChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!overlay.IsOpen && window.IsVisible)
            {
                window.Close();
            }
        }

        overlay.PropertyChanged += OnOverlayChanged;
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                overlay.Close();
            }
        };
        window.Closed += (_, _) =>
        {
            overlay.PropertyChanged -= OnOverlayChanged;
            overlay.Close();
        };
        window.ShowDialog();
    }
}
