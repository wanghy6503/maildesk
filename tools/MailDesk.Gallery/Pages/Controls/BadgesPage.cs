using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MailDesk.DesignSystem.Controls;
using static MailDesk.Gallery.Pages.Controls.ControlParts;
using static MailDesk.Gallery.Pages.Controls.StateTable;
using static MailDesk.Gallery.Pages.Foundations.PageParts;

namespace MailDesk.Gallery.Pages.Controls;

/// <summary>數量徽章的三種外觀與數量的顯示規則。</summary>
[GalleryPage("controls-badges", "基礎控制項", "徽章", Order = 260)]
public sealed class BadgesPage : UserControl
{
    private static readonly int[] Counts = [0, 3, 42, 999, 1000, 12345];

    public BadgesPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header("徽章", "Pill 圓角、Caption 字級。超過 999 顯示「999+」；數量為 0 時不顯示。「需要注意」的變體使用強調色；圓點變體只表示「有東西」。"));

        root.Children.Add(Section("數量"));
        root.Children.Add(Counted(BadgeKind.Count));
        root.Children.Add(Section("需要注意"));
        root.Children.Add(Counted(BadgeKind.Attention));

        root.Children.Add(Section("在導覽項目中"));
        var nav = new StackPanel { Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
        nav.Children.Add(NavItem("收件匣", new Badge { Count = 1284 }));
        nav.Children.Add(NavItem("需要處理", new Badge { Count = 7, Kind = BadgeKind.Attention }));
        var dot = new Badge { Kind = BadgeKind.Dot };
        AutomationProperties.SetName(dot, "有新的郵件");
        nav.Children.Add(NavItem("個人", dot));
        root.Children.Add(nav);
        root.Children.Add(Note("徽章不能取得焦點；輔助技術讀到的名稱預設是畫面上的數字，圓點變體由使用處提供名稱。"));

        Content = root;
    }

    private static WrapPanel Counted(BadgeKind kind) =>
        Row([.. Counts.Select(count =>
        {
            var panel = new StackPanel();
            panel.Children.Add(Text($"{count}", "Caption", "Text.Tertiary"));
            var badge = new Badge { Count = count, Kind = kind, Margin = new Thickness(0, 4, 0, 0) };
            panel.Children.Add(badge);
            if (count == 0)
            {
                panel.Children.Add(Text("（不顯示）", "Caption", "Text.Tertiary"));
            }

            return (UIElement)panel;
        })]);

    private static ListBoxItem NavItem(string label, Badge badge)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(badge, 1);
        grid.Children.Add(badge);
        return new ListBoxItem { Content = grid };
    }
}
