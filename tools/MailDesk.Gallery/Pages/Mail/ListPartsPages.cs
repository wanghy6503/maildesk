using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MailDesk.DesignSystem.Interaction;
using MailDesk.DesignSystem.Mail;
using static MailDesk.Gallery.Pages.Foundations.PageParts;
using static MailDesk.Gallery.Pages.Mail.MailPageParts;

namespace MailDesk.Gallery.Pages.Mail;

/// <summary>日期群組標頭的各種群組名稱。</summary>
[GalleryPage("mail-date-header", "郵件元件", "日期群組標頭", Order = 304)]
public sealed class DateGroupHeaderPage : UserControl
{
    public DateGroupHeaderPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header("日期群組標頭", "Caption、Text.Secondary，畫在內容表面上，下方有分隔線。捲動時固定在清單頂端由清單負責。"));
        var list = new StackPanel();
        foreach (string title in new[] { "今天", "昨天", "本週", "上週", "本月", "更早：2026年10月" })
        {
            list.Children.Add(new DateGroupHeader { Title = title });
        }

        root.Children.Add(Pane(list, 380));
        Content = root;
    }
}

/// <summary>篩選條件的每個狀態，以及容納一排篩選條件的列。</summary>
[GalleryPage("mail-filters", "郵件元件", "篩選條件", Order = 305)]
public sealed class FiltersPage : UserControl
{
    public FiltersPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header(
            "篩選條件",
            "Pill 圓角的切換按鈕。未啟用時是外框；啟用時是 Accent.Subtle 底、Accent.Text 文字加勾選圖示。可以附帶數量，超過 999 顯示 999+。"));

        (string Label, InteractionPreview Preview)[] states =
        [
            ("一般", InteractionPreview.None),
            ("滑過", InteractionPreview.Hover),
            ("按下", InteractionPreview.Hover | InteractionPreview.Pressed),
            ("鍵盤焦點", InteractionPreview.Focus),
        ];

        foreach (bool isChecked in new[] { false, true })
        {
            root.Children.Add(Section(isChecked ? "啟用" : "未啟用"));
            root.Children.Add(Samples([.. states.Select(state => (state.Label, (UIElement)Preview(new FilterChip { Content = "未讀", Count = 12, IsChecked = isChecked }, state.Preview)))]));
        }

        root.Children.Add(Section("數量"));
        root.Children.Add(Samples(
            ("沒有數量", new FilterChip { Content = "有附件" }),
            ("3", new FilterChip { Content = "星號", Count = 3 }),
            ("超過 999", new FilterChip { Content = "未讀", Count = 1234, IsChecked = true })));

        root.Children.Add(Section("一排篩選條件（Tab 鍵只停一次，左右方向鍵在其中移動；寬度不足時換行）"));
        var bar = new FilterBar();
        AutomationProperties.SetName(bar, "篩選");
        bar.Items.Add(new FilterChip { Content = "全部", IsChecked = true });
        bar.Items.Add(new FilterChip { Content = "未讀", Count = 12 });
        bar.Items.Add(new FilterChip { Content = "星號", Count = 3 });
        bar.Items.Add(new FilterChip { Content = "有附件" });
        var padded = new Border { Padding = new Thickness(12, 12, 12, 4), Child = bar };
        root.Children.Add(Pane(padded, 380));
        Content = root;
    }
}

/// <summary>狀態標籤的五種變體，有圖示與沒有圖示。</summary>
[GalleryPage("mail-status-tag", "郵件元件", "狀態標籤", Order = 312)]
public sealed class StatusTagPage : UserControl
{
    public StatusTagPage()
    {
        var root = new StackPanel();
        root.Children.Add(Header("狀態標籤", "Caption 的短文字加可選的圖示，Control 圓角。用於「草稿」「待寄」「已排程」這類狀態。"));
        (StatusTagVariant Variant, string Text, string Icon)[] variants =
        [
            (StatusTagVariant.Neutral, "草稿", "Drafts16"),
            (StatusTagVariant.Info, "已排程", "CalendarClock16"),
            (StatusTagVariant.Success, "已寄出", "Checkmark16"),
            (StatusTagVariant.Warning, "待寄", "Clock16"),
            (StatusTagVariant.Error, "寄送失敗", "ErrorCircle16"),
        ];
        root.Children.Add(Section("只有文字"));
        root.Children.Add(Samples([.. variants.Select(v => (v.Variant.ToString(), (UIElement)new StatusTag { Variant = v.Variant, Text = v.Text }))]));
        root.Children.Add(Section("圖示加文字"));
        root.Children.Add(Samples([.. variants.Select(v => (v.Variant.ToString(), (UIElement)new StatusTag { Variant = v.Variant, Text = v.Text, Icon = v.Icon }))]));
        Content = root;
    }
}
