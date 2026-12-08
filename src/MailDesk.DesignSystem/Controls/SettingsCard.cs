using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using MailDesk.DesignSystem.Mail;

namespace MailDesk.DesignSystem.Controls;

/// <summary>
/// 一列設定：左側是圖示、標題與說明，右側（<see cref="ContentControl.Content"/>）是調整這項設定的控制項。
/// </summary>
/// <remarks>
/// 卡片本身不能取得焦點，焦點直接到右側的控制項。右側控制項沒有自己的輔助名稱時，
/// 呼叫端把它的 <c>AutomationProperties.LabeledBy</c> 指向卡片，輔助技術就會以標題作為名稱。
/// 卡片在自動化樹中是以標題命名的群組；沒有自己的對等項時，指向它的標籤取不到任何名稱。
/// </remarks>
public class SettingsCard : HeaderedContentControl
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(object), typeof(SettingsCard), new PropertyMetadata(null));

    public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
        nameof(Description), typeof(object), typeof(SettingsCard), new PropertyMetadata(null));

    static SettingsCard()
    {
        FocusableProperty.OverrideMetadata(typeof(SettingsCard), new FrameworkPropertyMetadata(false));
    }

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new NamedAutomationPeer(this, AutomationControlType.Group, () => Header as string);

    /// <summary>標題左側的圖示，通常是 <c>SymbolIcon</c>。</summary>
    public object? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    /// <summary>標題下方的說明文字。</summary>
    public object? Description
    {
        get => GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }
}

/// <summary>
/// 可展開的設定卡片：標題列與 <see cref="SettingsCard"/> 相同，右側可以再放一個控制項（<see cref="HeaderContent"/>），
/// 展開後在下方顯示 <see cref="ContentControl.Content"/>（通常是更多的設定列）。
/// </summary>
/// <remarks>
/// 標題列本身是展開與收合的按鈕，可以用鍵盤取得焦點並以空白鍵或 Enter 切換；輔助技術看到的是可展開的項目。
/// </remarks>
public class SettingsExpander : Expander
{
    public static readonly DependencyProperty IconProperty = SettingsCard.IconProperty.AddOwner(typeof(SettingsExpander));

    public static readonly DependencyProperty DescriptionProperty = SettingsCard.DescriptionProperty.AddOwner(typeof(SettingsExpander));

    public static readonly DependencyProperty HeaderContentProperty = DependencyProperty.Register(
        nameof(HeaderContent), typeof(object), typeof(SettingsExpander), new PropertyMetadata(null));

    public object? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public object? Description
    {
        get => GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    /// <summary>標題列右側、展開箭頭之前的控制項，例如這組設定的總開關。</summary>
    public object? HeaderContent
    {
        get => GetValue(HeaderContentProperty);
        set => SetValue(HeaderContentProperty, value);
    }
}
