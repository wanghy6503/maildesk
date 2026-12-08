using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MailDesk.DesignSystem.Tests.Mail;
using DatePicker = MailDesk.DesignSystem.Controls.DatePicker;

namespace MailDesk.DesignSystem.Tests.Accessibility;

/// <summary>
/// 日期選擇器樣板中的文字框與開啟月曆的按鈕要有名稱：基底的這兩個部件沒有名稱，螢幕助讀程式只能念出控制項類型。
/// </summary>
public sealed class DatePickerNameTests
{
    [Fact]
    public void The_text_box_takes_the_picker_name_and_the_calendar_button_has_its_own()
    {
        (string text, string button) = WpfThread.Invoke(_ =>
        {
            var picker = new DatePicker { Width = 200 };
            AutomationProperties.SetName(picker, "Date");
            MailTestHost.Layout(picker, width: 200);
            return (
                AutomationProperties.GetName(MailTestHost.Part<FrameworkElement>(picker, "PART_TextBox")),
                AutomationProperties.GetName(MailTestHost.Part<Button>(picker, "PART_Button")));
        });

        Assert.Equal("Date", text);
        Assert.False(string.IsNullOrWhiteSpace(button));
    }
}
