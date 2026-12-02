using System.Windows;
using System.Windows.Controls;
using MailDesk.DesignSystem.Controls;
using static MailDesk.Gallery.Pages.Controls.ControlParts;
using static MailDesk.Gallery.Pages.Controls.StateTable;
using static MailDesk.Gallery.Pages.Foundations.PageParts;
using MdButton = MailDesk.DesignSystem.Controls.Button;
using ToggleSwitch = Wpf.Ui.Controls.ToggleSwitch;

namespace MailDesk.Gallery.Pages.Controls;

/// <summary>飛出視窗。</summary>
[GalleryPage("controls-flyout", "基礎控制項", "飛出視窗", Order = 250)]
public sealed class FlyoutPage : UserControl
{
    public FlyoutPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header("飛出視窗", "附著在觸發控制項旁的浮動表面：Surface.Raised、Border.Default 外框、Surface 圓角與陰影。開啟時焦點移進內容，點擊外部或按 Esc 關閉，關閉後焦點回到觸發的控制項。"));

        root.Children.Add(Section("外觀"));
        MdButton trigger = Styled(new MdButton { Content = "檢視選項" }, "Md.Button.Standard");
        trigger.Margin = new Thickness(0, 0, 0, 4);
        root.Children.Add(trigger);
        // 與飛出視窗相同：浮動表面內再留 12 DIP 的內距
        root.Children.Add(Surface(new Border { Padding = new Thickness(12), Child = Options() }, 280));
        root.Children.Add(Note("飛出視窗是彈出視窗，離屏截圖看不到；這裡以相同的浮動表面樣式（Md.FloatingSurface）直接畫在觸發按鈕下方。"));

        root.Children.Add(Section("實際操作"));
        MdButton live = Styled(new MdButton { Content = "開啟飛出視窗" }, "Md.Button.Standard");
        var flyout = new Flyout { PlacementTarget = live, Content = Options() };
        live.Click += (_, _) => flyout.IsOpen = true;
        var host = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        host.Children.Add(live);
        host.Children.Add(flyout);
        root.Children.Add(host);
        root.Children.Add(RealInputOnly("開啟、點擊外部或 Esc 關閉，以及焦點回到按鈕"));

        Content = root;
    }

    private static StackPanel Options()
    {
        var panel = new StackPanel();
        panel.Children.Add(Text("閱讀窗格", "BodyStrong"));
        panel.Children.Add(new ToggleSwitch { Content = "顯示摘要", IsChecked = true, Margin = new Thickness(0, 8, 0, 0) });
        panel.Children.Add(new ToggleSwitch { Content = "依討論串分組", Margin = new Thickness(0, 4, 0, 0) });
        return panel;
    }
}
