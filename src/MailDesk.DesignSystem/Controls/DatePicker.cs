using System.Windows;
using System.Windows.Automation;
using System.Windows.Data;

namespace MailDesk.DesignSystem.Controls;

/// <summary>
/// 日期選擇器。
/// </summary>
/// <remarks>
/// 與基底相同，另外讓樣板中的文字框與開啟月曆的按鈕有名稱：基底的這兩個部件沒有名稱，
/// 螢幕助讀程式只能念出「編輯」與「按鈕」。文字框沿用選擇器自己的名稱。
/// </remarks>
public class DatePicker : System.Windows.Controls.DatePicker
{
    public DatePicker()
    {
        // 應用程式層級以基底型別為索引鍵的樣式不會自動套用到衍生的型別，因此明確指向同一個樣式
        SetResourceReference(StyleProperty, typeof(System.Windows.Controls.DatePicker));
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (GetTemplateChild("PART_TextBox") is UIElement text)
        {
            BindingOperations.SetBinding(
                text,
                AutomationProperties.NameProperty,
                new Binding { Source = this, Path = new PropertyPath(AutomationProperties.NameProperty) });
        }

        if (GetTemplateChild("PART_Button") is UIElement button)
        {
            AutomationProperties.SetName(button, ControlStrings.ChooseDate);
        }
    }
}
