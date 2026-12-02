using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Shapes;

namespace MailDesk.DesignSystem.Mail;

/// <summary>
/// 帳號標記：識別色的小圓點加上帳號名稱。空間不足時名稱以省略號截斷，完整名稱在工具提示；不會只顯示圓點。
/// </summary>
[TemplatePart(Name = DotPart, Type = typeof(Shape))]
public sealed class AccountTag : Control
{
    public static readonly DependencyProperty AccountNameProperty = DependencyProperty.Register(
        nameof(AccountName), typeof(string), typeof(AccountTag), new PropertyMetadata(null));

    public static readonly DependencyProperty IdentityProperty = DependencyProperty.Register(
        nameof(Identity), typeof(int), typeof(AccountTag), new PropertyMetadata(1, OnIdentityChanged), IdentityColors.IsValid);

    private const string DotPart = "PART_Dot";

    private Shape? _dot;

    public string? AccountName
    {
        get => (string?)GetValue(AccountNameProperty);
        set => SetValue(AccountNameProperty, value);
    }

    public int Identity
    {
        get => (int)GetValue(IdentityProperty);
        set => SetValue(IdentityProperty, value);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new NamedAutomationPeer(this, AutomationControlType.Text, () => AccountName);

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _dot = GetTemplateChild(DotPart) as Shape;
        IdentityColors.Apply(_dot, Identity);
    }

    private static void OnIdentityChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var tag = (AccountTag)d;
        IdentityColors.Apply(tag._dot, tag.Identity);
    }
}
