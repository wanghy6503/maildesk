using System.Windows;
using System.Windows.Controls;
using MailDesk.DesignSystem.Interaction;
using static MailDesk.Gallery.Pages.Controls.ControlParts;
using static MailDesk.Gallery.Pages.Foundations.PageParts;
using MdButton = MailDesk.DesignSystem.Controls.Button;

namespace MailDesk.Gallery.Pages.Controls;

/// <summary>鍵盤焦點框在各種底色上的樣子，以及畫在列內側的變體。</summary>
[GalleryPage("controls-focus", "基礎控制項", "鍵盤焦點框", Order = 200)]
public sealed class FocusPage : UserControl
{
    public FocusPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header(
            "鍵盤焦點框",
            "外圈 2 DIP 的 Accent.Fill，與控制項之間留 1 DIP，露出所在的表面，所以在任何底色上都看得見。只在鍵盤操作時顯示；這一頁以 InteractionState.Preview 強制顯示。"));

        root.Children.Add(Section("在不同的表面上"));
        var surfaces = new WrapPanel();
        foreach ((string label, string surface) in new[]
        {
            ("內容表面", "Surface.Content"),
            ("視窗底色", "Surface.Window"),
            ("次要區塊", "Surface.Subtle"),
            ("選取底色", "Surface.Selected"),
        })
        {
            var panel = new StackPanel { Margin = new Thickness(24) };
            panel.Children.Add(Text(label, "Caption", "Text.Secondary"));
            panel.Children.Add(Focused(Styled(new MdButton { Content = "標準", Margin = new Thickness(0, 12, 0, 12) }, "Md.Button.Standard")));
            panel.Children.Add(Focused(Styled(new MdButton { Content = "主要", Margin = new Thickness(0, 0, 0, 12) }, "Md.Button.Primary")));
            panel.Children.Add(Focused(Styled(new MdButton { Content = "隱約" }, "Md.Button.Subtle")));

            var box = new Border { Child = panel, Margin = new Thickness(0, 0, 12, 12) };
            box.SetResourceReference(Border.BackgroundProperty, $"Md.Brush.{surface}");
            surfaces.Children.Add(box);
        }

        root.Children.Add(surfaces);

        root.Children.Add(Section("畫在列的內側"));
        root.Children.Add(Text("清單與樹狀的列使用 Md.FocusRing.Inset，焦點框不會被相鄰的列遮住。", "Body", "Text.Secondary"));
        var list = new StackPanel { Width = 280, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };
        list.Children.Add(new ListBoxItem { Content = "收件匣" });
        list.Children.Add(Focused(new ListBoxItem { Content = "已加星號（鍵盤焦點）" }));
        list.Children.Add(Focused(new ListBoxItem { Content = "草稿（已選取且有焦點）", IsSelected = true }));
        list.Children.Add(new ListBoxItem { Content = "寄件備份" });
        root.Children.Add(list);

        root.Children.Add(Section("給其他元件使用"));
        root.Children.Add(Text(
            "自己寫樣板的元件放一個套用 Md.FocusRing（或 Md.FocusRing.Inset）的 Border，以 InteractionState.IsFocusVisible 觸發顯示；沿用其他樣板的控制項把 FocusVisualStyle 設為 Md.FocusVisual（或 Md.FocusVisual.Inset）。系統與 WPF-UI 的預設焦點樣式已換成 Md.FocusVisual。",
            "Body",
            "Text.Secondary"));

        Content = root;
    }

    private static T Focused<T>(T element)
        where T : FrameworkElement
    {
        InteractionState.SetPreview(element, InteractionPreview.Focus);
        return element;
    }
}
