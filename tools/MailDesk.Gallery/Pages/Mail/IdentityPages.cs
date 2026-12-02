using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MailDesk.DesignSystem.Mail;
using static MailDesk.Gallery.Pages.Foundations.PageParts;
using static MailDesk.Gallery.Pages.Mail.MailPageParts;

namespace MailDesk.Gallery.Pages.Mail;

/// <summary>頭像的三種尺寸、縮寫規則、八種識別色與圖片。</summary>
[GalleryPage("mail-avatar", "郵件元件", "頭像", Order = 300)]
public sealed class AvatarPage : UserControl
{
    public AvatarPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header(
            "頭像",
            "有圖片時顯示圖片；沒有時顯示名稱的第一個字（中文取第一個字，拉丁文字取第一個字母並大寫，沒有名稱時取地址的第一個字元）與識別色。"
            + "高對比主題改為文字色的外框。輔助技術略過頭像。"));

        (string Label, string? Name, string? Address)[] people =
        [
            ("中文名稱", "林雅婷", "yating.lin@example.com"),
            ("拉丁文字（小寫開頭）", "christopher hale", "chris.hale@example.com"),
            ("名稱以引號開頭", "\"Mei\" Tanaka", "mei.tanaka@example.com"),
            ("沒有名稱，取地址", null, "zoe.harper@example.com"),
            ("沒有名稱與地址", null, null),
        ];

        foreach (AvatarSize size in Enum.GetValues<AvatarSize>())
        {
            root.Children.Add(Section($"{size}"));
            var samples = people.Select(person => (person.Label, (UIElement)new Avatar
            {
                Size = size,
                DisplayName = person.Name,
                Address = person.Address,
                Identity = Avatar.IdentityFor(person.Address),
            })).ToList();
            samples.Add(("圖片", new Avatar { Size = size, DisplayName = "王小明", ImageSource = Photo(), Identity = 1 }));
            root.Children.Add(Samples([.. samples]));
        }

        root.Children.Add(Section("八種識別色（中型）"));
        root.Children.Add(Samples([.. Enumerable.Range(1, 8).Select(identity => ($"Identity.{identity}", (UIElement)new Avatar { DisplayName = "陳", Identity = identity }))]));
        Content = root;
    }

    /// <summary>以識別色畫出的假照片，代表呼叫端提供的圖片。</summary>
    private DrawingImage Photo()
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing((Brush)FindResource("Md.Brush.Identity.2"), null, new RectangleGeometry(new Rect(0, 0, 40, 40))));
        group.Children.Add(new GeometryDrawing((Brush)FindResource("Md.Brush.Identity.4"), null, new EllipseGeometry(new Point(20, 16), 8, 8)));
        group.Children.Add(new GeometryDrawing((Brush)FindResource("Md.Brush.Identity.4"), null, new EllipseGeometry(new Point(20, 40), 14, 12)));
        return new DrawingImage(group);
    }
}

/// <summary>帳號標記：識別色圓點加名稱，過長時截斷並以工具提示顯示完整名稱。</summary>
[GalleryPage("mail-account-tag", "郵件元件", "帳號標記", Order = 301)]
public sealed class AccountTagPage : UserControl
{
    public AccountTagPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header("帳號標記", "識別色的小圓點加上帳號名稱（Caption）。空間不足時以省略號截斷，完整名稱在工具提示；不會只顯示圓點。"));
        root.Children.Add(Section("八種識別色"));
        root.Children.Add(Samples([.. Enumerable.Range(1, 8).Select(identity => ($"Identity.{identity}", (UIElement)new AccountTag { AccountName = identity % 2 == 0 ? "個人" : "Work", Identity = identity }))]));
        root.Children.Add(Section("寬度受限時截斷（最大寬 120）"));
        root.Children.Add(Samples(
            ("短名稱", new AccountTag { AccountName = "工作", Identity = 1, MaxWidth = 120, HorizontalAlignment = HorizontalAlignment.Left }),
            ("過長的名稱", new AccountTag { AccountName = "研發中心共用信箱（台北辦公室）", Identity = 3, MaxWidth = 120, HorizontalAlignment = HorizontalAlignment.Left }),
            ("過長的英文名稱", new AccountTag { AccountName = "engineering-shared-mailbox@example.com", Identity = 7, MaxWidth = 120, HorizontalAlignment = HorizontalAlignment.Left })));
        Content = root;
    }
}
