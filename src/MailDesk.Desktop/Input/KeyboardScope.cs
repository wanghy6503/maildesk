using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MailDesk.Presentation.Commands;

namespace MailDesk.Desktop.Input;

/// <summary>
/// 宣告鍵盤焦點所在的作用域與文字輸入。兩個附加屬性都沿著元素樹往下繼承：
/// 在區域的根元素設定 <c>Scope</c>，區域內任何元素擁有焦點時都屬於該區域；沒有設定的地方屬於視窗。
/// 內建的文字輸入控制項會自動辨識；自訂的輸入控制項與網頁區在根元素設定 <c>IsTextInput</c>。
/// </summary>
internal static class KeyboardScope
{
    public static readonly DependencyProperty ScopeProperty = DependencyProperty.RegisterAttached(
        "Scope",
        typeof(CommandScope),
        typeof(KeyboardScope),
        new FrameworkPropertyMetadata(CommandScope.Window, FrameworkPropertyMetadataOptions.Inherits));

    public static readonly DependencyProperty IsTextInputProperty = DependencyProperty.RegisterAttached(
        "IsTextInput",
        typeof(bool),
        typeof(KeyboardScope),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static CommandScope GetScope(DependencyObject element) => (CommandScope)element.GetValue(ScopeProperty);

    public static void SetScope(DependencyObject element, CommandScope value) => element.SetValue(ScopeProperty, value);

    public static bool GetIsTextInput(DependencyObject element) => (bool)element.GetValue(IsTextInputProperty);

    public static void SetIsTextInput(DependencyObject element, bool value) => element.SetValue(IsTextInputProperty, value);

    /// <summary>擁有鍵盤焦點的元素接受文字輸入：文字方塊、密碼方塊、可編輯的下拉方塊，或位於標記為文字輸入的元素之內。</summary>
    public static bool IsTextInput(DependencyObject? focused) => focused switch
    {
        null => false,
        TextBoxBase or PasswordBox => true,
        ComboBox { IsEditable: true } => true,
        _ => GetIsTextInput(focused),
    };
}
