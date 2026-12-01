using System.Globalization;
using System.Resources;

namespace MailDesk.DesignSystem.Feedback;

/// <summary>
/// 回饋元件本身固有的輔助名稱，例如關閉按鈕的名稱。元件顯示的內容文字由呼叫端提供，不在這裡。
/// 語言依目前執行緒的介面文化決定；XAML 以 <c>x:Static</c> 取用。
/// </summary>
public static class FeedbackText
{
    private static readonly ResourceManager Resources = new(typeof(FeedbackText).FullName!, typeof(FeedbackText).Assembly);

    public static string CloseToast => Get(nameof(CloseToast));

    public static string DismissNotification => Get(nameof(DismissNotification));

    public static string CountdownProgress => Get(nameof(CountdownProgress));

    public static string ShowActivity => Get(nameof(ShowActivity));

    private static string Get(string key) =>
        Resources.GetString(key, CultureInfo.CurrentUICulture)
        ?? throw new MissingManifestResourceException($"The resource '{key}' is not defined in '{Resources.BaseName}'.");
}
