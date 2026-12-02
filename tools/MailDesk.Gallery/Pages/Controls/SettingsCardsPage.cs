using System.Windows;
using System.Windows.Controls;
using MailDesk.DesignSystem.Controls;
using static MailDesk.Gallery.Pages.Controls.StateTable;
using static MailDesk.Gallery.Pages.Foundations.PageParts;
using SymbolIcon = Wpf.Ui.Controls.SymbolIcon;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;
using ToggleSwitch = Wpf.Ui.Controls.ToggleSwitch;

namespace MailDesk.Gallery.Pages.Controls;

/// <summary>設定卡片與可展開的設定卡片。</summary>
[GalleryPage("controls-settings-cards", "基礎控制項", "設定卡片", Order = 265)]
public sealed class SettingsCardsPage : UserControl
{
    private const double CardWidth = 640;

    public SettingsCardsPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header("設定卡片", "一列設定：圖示、標題、說明與右側的控制項。可展開的變體整個標題列是展開按鈕，右側可以再放一個控制項。"));

        root.Children.Add(Section("設定卡片"));
        root.Children.Add(Card(new SettingsCard
        {
            Icon = new SymbolIcon { Symbol = SymbolRegular.Alert24 },
            Header = "新郵件通知",
            Description = "收到新郵件時在桌面右下角顯示通知。",
            Content = new ToggleSwitch { IsChecked = true },
        }));
        var density = new ComboBox { Width = 160, ItemsSource = new[] { "標準", "緊密" }, SelectedIndex = 0 };
        root.Children.Add(Card(new SettingsCard
        {
            Icon = new SymbolIcon { Symbol = SymbolRegular.TextDensity24 },
            Header = "清單密度",
            Description = "緊密模式在同樣的高度中顯示更多郵件，郵件列只有兩行。",
            Content = density,
        }));
        root.Children.Add(Card(new SettingsCard { Header = "沒有圖示與說明的設定", Content = new ToggleSwitch() }));
        root.Children.Add(Card(new SettingsCard
        {
            Icon = new SymbolIcon { Symbol = SymbolRegular.CloudSync24 },
            Header = "背景同步",
            Description = "需要先新增一個帳號。",
            Content = new ToggleSwitch(),
            IsEnabled = false,
        }));

        root.Children.Add(Section("可展開的設定卡片"));
        root.Children.Add(Build(
            [Normal, Hover, Pressed, KeyboardFocus],
            [
                new VariantRow("收合", () => Expander(false)) { PreviewTarget = HeaderToggle },
            ]));
        root.Children.Add(Card(Expander(true)));
        root.Children.Add(Note("展開後下方以分隔線隔開內容；展開箭頭改為向上。標題列的輔助名稱是卡片的標題。"));

        Content = root;
    }

    private static FrameworkElement Card(FrameworkElement card)
    {
        card.Width = CardWidth;
        card.HorizontalAlignment = HorizontalAlignment.Left;
        card.Margin = new Thickness(0, 0, 0, 8);
        return card;
    }

    private static SettingsExpander Expander(bool expanded)
    {
        var body = new StackPanel();
        body.Children.Add(new CheckBox { Content = "附件超過 10 MB 時先詢問", IsChecked = true });
        body.Children.Add(new CheckBox { Content = "只在 Wi-Fi 連線時下載附件" });
        return new SettingsExpander
        {
            Width = expanded ? CardWidth : 250,
            Icon = new SymbolIcon { Symbol = SymbolRegular.Attach24 },
            Header = "附件",
            Description = "附件的下載與預覽方式。",
            HeaderContent = new ToggleSwitch { IsChecked = true },
            Content = body,
            IsExpanded = expanded,
        };
    }

    private static FrameworkElement HeaderToggle(FrameworkElement expander)
    {
        var control = (Control)expander;
        control.ApplyTemplate();
        return (FrameworkElement)control.Template.FindName("HeaderToggle", control);
    }
}
