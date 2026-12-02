using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MailDesk.DesignSystem.Mail;

public enum AvatarSize
{
    Small,
    Medium,
    Large,
}

/// <summary>
/// 圓形頭像：有圖片時顯示圖片，沒有時顯示名稱的第一個字與識別色。
/// 輔助技術略過頭像，名稱由所在的元件讀出。高對比主題中改以文字色畫外框與縮寫，不使用識別色。
/// </summary>
[TemplatePart(Name = CirclePart, Type = typeof(Shape))]
[TemplatePart(Name = PhotoPart, Type = typeof(Shape))]
public sealed class Avatar : Control
{
    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
        nameof(Size), typeof(AvatarSize), typeof(Avatar), new PropertyMetadata(AvatarSize.Medium));

    public static readonly DependencyProperty DisplayNameProperty = DependencyProperty.Register(
        nameof(DisplayName), typeof(string), typeof(Avatar), new PropertyMetadata(null, OnSourceTextChanged));

    public static readonly DependencyProperty AddressProperty = DependencyProperty.Register(
        nameof(Address), typeof(string), typeof(Avatar), new PropertyMetadata(null, OnSourceTextChanged));

    public static readonly DependencyProperty ImageSourceProperty = DependencyProperty.Register(
        nameof(ImageSource), typeof(ImageSource), typeof(Avatar), new PropertyMetadata(null, OnImageSourceChanged));

    /// <summary>識別色 1 到 8，由呼叫端提供；寄件者的識別色可用 <see cref="IdentityFor"/> 由地址算出。</summary>
    public static readonly DependencyProperty IdentityProperty = DependencyProperty.Register(
        nameof(Identity), typeof(int), typeof(Avatar), new PropertyMetadata(IdentityColors.Neutral, OnIdentityChanged), IdentityColors.IsValid);

    private static readonly DependencyPropertyKey InitialsKey = DependencyProperty.RegisterReadOnly(
        nameof(Initials), typeof(string), typeof(Avatar), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty InitialsProperty = InitialsKey.DependencyProperty;

    private const string CirclePart = "PART_Circle";
    private const string PhotoPart = "PART_Photo";

    private Shape? _circle;
    private Shape? _photo;

    public AvatarSize Size
    {
        get => (AvatarSize)GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    public string? DisplayName
    {
        get => (string?)GetValue(DisplayNameProperty);
        set => SetValue(DisplayNameProperty, value);
    }

    public string? Address
    {
        get => (string?)GetValue(AddressProperty);
        set => SetValue(AddressProperty, value);
    }

    public ImageSource? ImageSource
    {
        get => (ImageSource?)GetValue(ImageSourceProperty);
        set => SetValue(ImageSourceProperty, value);
    }

    public int Identity
    {
        get => (int)GetValue(IdentityProperty);
        set => SetValue(IdentityProperty, value);
    }

    /// <summary>顯示的縮寫，由 <see cref="DisplayName"/> 與 <see cref="Address"/> 依 <see cref="InitialsFor"/> 決定。</summary>
    public string Initials => (string)GetValue(InitialsProperty);

    /// <summary>
    /// 縮寫規則：取名稱中第一個文字或數字（中文是第一個字，拉丁文字是第一個字母並轉成大寫）；
    /// 名稱沒有可用的字元時改取地址的第一個文字或數字；兩者都沒有時是空字串。
    /// </summary>
    public static string InitialsFor(string? name, string? address) => FirstSignificant(name) ?? FirstSignificant(address) ?? string.Empty;

    /// <summary>
    /// 由地址決定的識別色，同一個地址（不分大小寫、忽略前後空白）在任何程序、任何版本都得到相同的值。
    /// 以 FNV-1a 雜湊計算，不使用每次執行都不同的 <see cref="string.GetHashCode()"/>。沒有地址時是中性的第 8 色。
    /// </summary>
    public static int IdentityFor(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return IdentityColors.Neutral;
        }

        uint hash = 2166136261;
        foreach (char character in address.Trim().ToLowerInvariant())
        {
            hash = (hash ^ character) * 16777619;
        }

        // FNV 的低位元混合得很差（只由每個字元的低位元決定），取最高的三個位元選色
        return (int)(hash >> 29) + 1;
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _circle = GetTemplateChild(CirclePart) as Shape;
        _photo = GetTemplateChild(PhotoPart) as Shape;
        IdentityColors.Apply(_circle, Identity);
        UpdatePhoto();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new HiddenAutomationPeer(this);

    private static string? FirstSignificant(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        TextElementEnumerator elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            string element = elements.GetTextElement();
            if (char.IsLetterOrDigit(element, 0))
            {
                return element.ToUpperInvariant();
            }
        }

        return null;
    }

    private static void OnSourceTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var avatar = (Avatar)d;
        avatar.SetValue(InitialsKey, InitialsFor(avatar.DisplayName, avatar.Address));
    }

    private static void OnIdentityChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var avatar = (Avatar)d;
        IdentityColors.Apply(avatar._circle, avatar.Identity);
    }

    private static void OnImageSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((Avatar)d).UpdatePhoto();

    private void UpdatePhoto()
    {
        if (_photo is not null)
        {
            _photo.Fill = ImageSource is null ? null : new ImageBrush(ImageSource) { Stretch = Stretch.UniformToFill };
        }
    }
}
