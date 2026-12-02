using System.Windows;
using System.Windows.Automation;

namespace MailDesk.DesignSystem.Controls;

/// <summary>
/// 輸入欄位下方的說明文字與錯誤訊息。文字框、密碼框與下拉清單的樣式把它們顯示在欄位下方，
/// 有錯誤訊息時欄位改為錯誤的外觀，並以錯誤訊息取代說明文字。
/// </summary>
/// <remarks>
/// 錯誤訊息同時寫進輔助技術的說明文字，螢幕助讀程式在欄位取得焦點時會讀出；
/// 沒有錯誤時，輔助說明是說明文字。文字都由呼叫端提供。
/// </remarks>
public static class FieldInfo
{
    public static readonly DependencyProperty DescriptionProperty = DependencyProperty.RegisterAttached(
        "Description", typeof(string), typeof(FieldInfo), new PropertyMetadata(null, OnTextChanged));

    public static readonly DependencyProperty ErrorProperty = DependencyProperty.RegisterAttached(
        "Error", typeof(string), typeof(FieldInfo), new PropertyMetadata(null, OnTextChanged));

    private static readonly DependencyPropertyKey HasErrorKey = DependencyProperty.RegisterAttachedReadOnly(
        "HasError", typeof(bool), typeof(FieldInfo), new PropertyMetadata(false));

    private static readonly DependencyPropertyKey MessageKey = DependencyProperty.RegisterAttachedReadOnly(
        "Message", typeof(string), typeof(FieldInfo), new PropertyMetadata(null));

    /// <summary>樣式以這個屬性作為錯誤狀態的觸發條件。</summary>
    public static readonly DependencyProperty HasErrorProperty = HasErrorKey.DependencyProperty;

    /// <summary>欄位下方實際顯示的文字：有錯誤時是錯誤訊息，否則是說明文字；兩者都沒有時為 <see langword="null"/>。</summary>
    public static readonly DependencyProperty MessageProperty = MessageKey.DependencyProperty;

    public static string? GetDescription(DependencyObject element) => (string?)element.GetValue(DescriptionProperty);

    public static void SetDescription(DependencyObject element, string? value) => element.SetValue(DescriptionProperty, value);

    public static string? GetError(DependencyObject element) => (string?)element.GetValue(ErrorProperty);

    public static void SetError(DependencyObject element, string? value) => element.SetValue(ErrorProperty, value);

    public static bool GetHasError(DependencyObject element) => (bool)element.GetValue(HasErrorProperty);

    public static string? GetMessage(DependencyObject element) => (string?)element.GetValue(MessageProperty);

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        string? error = GetError(d);
        bool hasError = !string.IsNullOrWhiteSpace(error);
        string? message = hasError ? error : GetDescription(d);
        if (string.IsNullOrWhiteSpace(message))
        {
            message = null;
        }

        d.SetValue(HasErrorKey, hasError);
        d.SetValue(MessageKey, message);
        if (message is null)
        {
            d.ClearValue(AutomationProperties.HelpTextProperty);
        }
        else
        {
            AutomationProperties.SetHelpText(d, message);
        }
    }
}
