using System.Windows.Automation;
using System.Windows.Input;
using MdButton = MailDesk.DesignSystem.Controls.Button;

namespace MailDesk.DesignSystem.Tests.Controls;

public sealed class BusyButtonTests
{
    [Fact]
    public void A_busy_button_keeps_its_width_and_does_not_fire_again()
    {
        (double idleWidth, double busyWidth, int clicks, int commands, string status, bool focusable) = WpfThread.Invoke(_ =>
        {
            var button = new PressableButton { Content = "Send to all recipients" };
            int clickCount = 0;
            int commandCount = 0;
            button.Click += (_, _) => clickCount++;
            button.Command = new CountingCommand(() => commandCount++);
            Layout.Host(button);
            double idle = button.ActualWidth;

            button.IsBusy = true;
            button.UpdateLayout();
            button.Press();
            return (idle, button.ActualWidth, clickCount, commandCount, AutomationProperties.GetItemStatus(button), button.Focusable && button.IsEnabled);
        });

        Assert.Equal(idleWidth, busyWidth);
        Assert.Equal(0, clicks);
        Assert.Equal(0, commands);
        Assert.False(string.IsNullOrEmpty(status));
        Assert.True(focusable);
    }

    [Fact]
    public void A_button_that_is_no_longer_busy_fires_and_clears_its_status()
    {
        (int clicks, string status) = WpfThread.Invoke(_ =>
        {
            var button = new PressableButton { Content = "Send" };
            int clickCount = 0;
            button.Click += (_, _) => clickCount++;
            Layout.Host(button);
            button.IsBusy = true;
            button.IsBusy = false;
            button.Press();
            return (clickCount, AutomationProperties.GetItemStatus(button));
        });

        Assert.Equal(1, clicks);
        Assert.Equal(string.Empty, status);
    }

    // 以按鈕自己的點擊路徑觸發：滑鼠、鍵盤與輔助技術的叫用最後都經過它
    private sealed class PressableButton : MdButton
    {
        public PressableButton() => SetResourceReference(StyleProperty, "Md.Button.Standard");

        public void Press() => OnClick();
    }

    private sealed class CountingCommand(Action executed) : ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter) => executed();
    }
}
