using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace MailDesk.DesignSystem.Mail;

public enum StatusTagVariant
{
    Neutral,
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>狀態標籤：短文字加可選的圖示，用於「草稿」「待寄」「已排程」這類狀態。</summary>
public sealed class StatusTag : Control
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(StatusTag), new PropertyMetadata(null));

    public static readonly DependencyProperty VariantProperty = DependencyProperty.Register(
        nameof(Variant), typeof(StatusTagVariant), typeof(StatusTag), new PropertyMetadata(StatusTagVariant.Neutral));

    /// <summary>Fluent System Icons 的符號名稱；空白時不顯示圖示。</summary>
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(string), typeof(StatusTag), new PropertyMetadata(null));

    public string? Text { get => (string?)GetValue(TextProperty); set => SetValue(TextProperty, value); }

    public StatusTagVariant Variant { get => (StatusTagVariant)GetValue(VariantProperty); set => SetValue(VariantProperty, value); }

    public string? Icon { get => (string?)GetValue(IconProperty); set => SetValue(IconProperty, value); }

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new NamedAutomationPeer(this, AutomationControlType.Text, ComposeAccessibleName);

    /// <summary>輔助名稱：中性以外的狀態先念出嚴重程度，再念出標籤的文字。</summary>
    private string ComposeAccessibleName() => Variant == StatusTagVariant.Neutral
        ? Text ?? string.Empty
        : MailStrings.Join(
        [
            MailStrings.Get(Variant switch
            {
                StatusTagVariant.Success => "NoticeSuccess",
                StatusTagVariant.Warning => "NoticeWarning",
                StatusTagVariant.Error => "NoticeError",
                _ => "NoticeInfo",
            }),
            Text,
        ]);
}
