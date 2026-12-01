using System.Windows;
using System.Windows.Media;

namespace MailDesk.DesignSystem.Theming;

/// <summary>
/// 把 WPF-UI 調色盤的鍵指向 MailDesk 的色彩 token，讓沒有改寫樣式的 WPF-UI 控制項使用 MailDesk 的強調色、文字色、選取色與焦點色。
/// WPF-UI 的筆刷多半在載入主題字典時就以靜態方式取用色彩鍵，只覆寫色彩鍵不會影響它們，所以筆刷鍵也逐一覆寫。
/// WPF-UI 的色彩鍵無法在 XAML 中以動態參考指向另一個鍵，因此橋接字典由主題服務依目前的實際色值建立。
/// 清單項目的滑過與選取共用同一個 WPF-UI 鍵，橋接後選取會變成滑過的底色，所以那個鍵不在橋接範圍內。
/// </summary>
public static class WpfUiBridge
{
    /// <summary>WPF-UI 的色彩鍵（<see cref="Color"/>）與對應的 token。</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> ColorKeys { get; } =
    [
        new("SystemAccentColor", "Accent.Fill"),
        new("SystemAccentColorPrimary", "Accent.Fill"),
        new("SystemAccentColorSecondary", "Accent.FillHover"),
        new("SystemAccentColorTertiary", "Accent.FillPressed"),
        new("AccentFillColorDefault", "Accent.Fill"),
        new("AccentFillColorSecondary", "Accent.FillHover"),
        new("AccentFillColorTertiary", "Accent.FillPressed"),
        new("TextOnAccentFillColorPrimary", "Text.OnAccent"),
        new("TextFillColorPrimary", "Text.Primary"),
        new("TextFillColorSecondary", "Text.Secondary"),
        new("TextFillColorTertiary", "Text.Tertiary"),
        new("TextFillColorDisabled", "Text.Disabled"),
    ];

    /// <summary>WPF-UI 的筆刷鍵（<see cref="SolidColorBrush"/>）與對應的 token。</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> BrushKeys { get; } =
    [
        // 強調色
        new("SystemAccentBrush", "Accent.Fill"),
        new("SystemAccentColorBrush", "Accent.Fill"),
        new("SystemAccentColorPrimaryBrush", "Accent.Fill"),
        new("SystemAccentColorSecondaryBrush", "Accent.FillHover"),
        new("SystemAccentColorTertiaryBrush", "Accent.FillPressed"),
        new("SystemFillColorAttentionBrush", "Accent.Fill"),
        new("AccentFillColorDefaultBrush", "Accent.Fill"),
        new("AccentFillColorSecondaryBrush", "Accent.FillHover"),
        new("AccentFillColorTertiaryBrush", "Accent.FillPressed"),
        new("AccentFillColorSelectedTextBackgroundBrush", "Accent.Fill"),
        new("AccentTextFillColorPrimaryBrush", "Accent.Text"),
        new("AccentTextFillColorSecondaryBrush", "Accent.Text"),
        new("AccentTextFillColorTertiaryBrush", "Accent.Text"),
        new("TextOnAccentFillColorPrimaryBrush", "Text.OnAccent"),
        new("TextOnAccentFillColorSelectedTextBrush", "Text.OnAccent"),

        // 文字
        new("TextFillColorPrimaryBrush", "Text.Primary"),
        new("TextFillColorSecondaryBrush", "Text.Secondary"),
        new("TextFillColorTertiaryBrush", "Text.Tertiary"),
        new("TextFillColorDisabledBrush", "Text.Disabled"),
        new("WindowForeground", "Text.Primary"),
        new("WindowBackground", "Surface.Window"),
        new("ApplicationBackgroundBrush", "Surface.Window"),

        // 按鈕
        new("AccentButtonBackground", "Accent.Fill"),
        new("AccentButtonBackgroundPointerOver", "Accent.FillHover"),
        new("AccentButtonBackgroundPressed", "Accent.FillPressed"),
        new("AccentButtonForeground", "Text.OnAccent"),
        new("AccentButtonForegroundPointerOver", "Text.OnAccent"),
        new("AccentButtonForegroundPressed", "Text.OnAccent"),
        new("ButtonForeground", "Text.Primary"),
        new("ButtonForegroundPointerOver", "Text.Primary"),
        new("ButtonForegroundPressed", "Text.Secondary"),
        new("HyperlinkButtonForeground", "Accent.Text"),
        new("HyperlinkButtonForegroundPointerOver", "Accent.Text"),
        new("HyperlinkButtonForegroundPressed", "Accent.Text"),

        // 切換按鈕、核取方塊、選項按鈕、切換開關
        new("ToggleButtonForeground", "Text.Primary"),
        new("ToggleButtonBackgroundChecked", "Accent.Fill"),
        new("ToggleButtonBackgroundCheckedPressed", "Accent.FillPressed"),
        new("ToggleButtonForegroundChecked", "Text.OnAccent"),
        new("CheckBoxForeground", "Text.Primary"),
        new("CheckBoxCheckBackgroundFillChecked", "Accent.Fill"),
        new("CheckBoxCheckBackgroundFillCheckedPointerOver", "Accent.FillHover"),
        new("CheckBoxCheckBackgroundFillCheckedPressed", "Accent.FillPressed"),
        new("CheckBoxCheckGlyphForeground", "Text.OnAccent"),
        new("RadioButtonForeground", "Text.Primary"),
        new("RadioButtonOuterEllipseCheckedStroke", "Accent.Fill"),
        new("RadioButtonOuterEllipseCheckedStrokePointerOver", "Accent.FillHover"),
        new("RadioButtonCheckGlyphFill", "Text.OnAccent"),
        new("ToggleSwitchContentForeground", "Text.Primary"),
        new("ToggleSwitchFillOn", "Accent.Fill"),
        new("ToggleSwitchFillOnPointerOver", "Accent.FillHover"),
        new("ToggleSwitchFillOnPressed", "Accent.FillPressed"),
        new("ToggleSwitchStrokeOn", "Accent.Fill"),
        new("ToggleSwitchStrokeOnPointerOver", "Accent.FillHover"),
        new("ToggleSwitchStrokeOnPressed", "Accent.FillPressed"),
        new("ToggleSwitchKnobFillOn", "Text.OnAccent"),
        new("ToggleSwitchKnobFillOnPointerOver", "Text.OnAccent"),
        new("ToggleSwitchKnobFillOnPressed", "Text.OnAccent"),

        // 文字框與下拉清單
        new("TextControlForeground", "Text.Primary"),
        new("TextControlPlaceholderForeground", "Text.Tertiary"),
        new("TextControlFocusedBorderBrush", "Accent.Fill"),
        new("ComboBoxForeground", "Text.Primary"),
        new("ComboBoxBorderBrushFocused", "Accent.Fill"),
        new("ComboBoxItemForeground", "Text.Primary"),
        new("ComboBoxItemForegroundSelected", "Text.OnSelected"),
        new("ComboBoxItemBackgroundSelected", "Surface.Selected"),
        new("ComboBoxItemPillFillBrush", "Accent.Fill"),

        // 清單、樹狀與導覽
        new("ListViewItemForeground", "Text.Primary"),
        new("ListViewItemPillFillBrush", "Accent.Fill"),
        new("ListBoxItemForeground", "Text.Primary"),
        new("ListBoxItemSelectedBackgroundThemeBrush", "Surface.Selected"),
        new("ListBoxItemSelectedForegroundThemeBrush", "Text.OnSelected"),
        new("TreeViewItemForeground", "Text.Primary"),
        new("TreeViewItemBackgroundSelected", "Surface.Selected"),
        new("TreeViewItemSelectionIndicatorForeground", "Accent.Fill"),
        new("NavigationViewItemForeground", "Text.Primary"),
        new("NavigationViewItemForegroundPointerOver", "Text.Primary"),
        new("NavigationViewItemForegroundLeftFluent", "Text.Primary"),
        new("NavigationViewItemForegroundPointerOverLeftFluent", "Text.Primary"),
        new("NavigationViewItemBackgroundSelected", "Surface.Selected"),
        new("NavigationViewItemBackgroundSelectedLeftFluent", "Surface.Selected"),
        new("NavigationViewSelectionIndicatorForeground", "Accent.Fill"),

        // 進度、滑桿與焦點
        new("ProgressBarForeground", "Accent.Fill"),
        new("ProgressRingForegroundThemeBrush", "Accent.Fill"),
        new("SliderThumbBackground", "Accent.Fill"),
        new("SliderThumbBackgroundPointerOver", "Accent.FillHover"),
        new("KeyboardFocusBorderColorBrush", "Accent.Fill"),
    ];

    /// <summary>依目前的實際色值建立橋接字典。</summary>
    public static ResourceDictionary Create(IReadOnlyDictionary<string, Color> colors)
    {
        var dictionary = new ResourceDictionary();
        foreach ((string key, string token) in ColorKeys)
        {
            dictionary[key] = colors[token];
        }

        foreach ((string key, string token) in BrushKeys)
        {
            var brush = new SolidColorBrush(colors[token]);
            brush.Freeze();
            dictionary[key] = brush;
        }

        return dictionary;
    }
}
