using System.Globalization;
using System.Windows;
using System.Windows.Markup;
using MailDesk.Presentation.Localization;

namespace MailDesk.Desktop;

/// <summary>應用程式層級的資源。啟動流程由進入點控制，這裡不指定啟動視窗。</summary>
public partial class App : Application
{
    /// <summary>
    /// 應用程式物件在介面文化決定之後才建立，所以在這裡讓格式化跟著介面文化：
    /// 程式碼中的日期、時間與數字，以及 WPF 元素的語言（繫結的 <c>StringFormat</c>、日期選擇器的月份與星期名稱）。
    /// WPF 元素的語言預設是 en-US，不會自動跟隨執行緒的文化，必須改寫屬性的預設值。
    /// </summary>
    public App()
    {
        CultureInfo culture = InterfaceCulture.UseForFormatting(CultureInfo.CurrentUICulture);
        // 語言是繼承的屬性：改寫最上層元素的預設值，視窗內的元素與文字都跟著繼承
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(culture.IetfLanguageTag)));
    }
}
