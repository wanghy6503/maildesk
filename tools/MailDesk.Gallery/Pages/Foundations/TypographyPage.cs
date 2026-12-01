using System.Windows;
using System.Windows.Controls;
using MailDesk.DesignSystem.Tokens;
using static MailDesk.Gallery.Pages.Foundations.PageParts;

namespace MailDesk.Gallery.Pages.Foundations;

/// <summary>每一級字階的 Md.Text 樣式與目前的尺寸、行高與字重（已乘上字級倍率）。</summary>
[GalleryPage("foundations-typography", "基礎", "字階", Order = 110)]
public sealed class TypographyPage : UserControl
{
    private const string Sample = "季度報告已更新，請在週五前回覆 Quarterly report is ready for review";

    private readonly Dictionary<string, TextBlock> _metrics = [];

    public TypographyPage()
    {
        DesignTokens tokens = DesignTokens.Default;
        var root = new StackPanel();
        root.Children.Add(Header("字階", $"介面字族：{string.Join("、", tokens.UiFontFamily)}。中文字元由系統退回正黑體；字重 600 的中文以粗體顯示。"));

        var ramp = new Grid();
        ramp.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        ramp.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foreach (TypeRampStep step in tokens.TypeRamp)
        {
            ramp.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new StackPanel { Margin = new Thickness(0, 0, 16, 20) };
            label.Children.Add(Text($"Md.Text.{step.Name}", "BodyStrong"));
            TextBlock metrics = Text("", "Caption", "Text.Tertiary");
            _metrics[step.Name] = metrics;
            label.Children.Add(metrics);

            TextBlock sample = Text(Sample, step.Name);
            sample.Margin = new Thickness(0, 0, 0, 20);
            Grid.SetRow(label, ramp.RowDefinitions.Count - 1);
            Grid.SetRow(sample, ramp.RowDefinitions.Count - 1);
            Grid.SetColumn(sample, 1);
            ramp.Children.Add(label);
            ramp.Children.Add(sample);
        }

        root.Children.Add(ramp);

        root.Children.Add(Section("等寬字族"));
        root.Children.Add(Text(string.Join("、", tokens.MonoFontFamily), "Caption", "Text.Tertiary"));
        TextBlock mono = Text("Message-ID: <report-2026@example.com>  Ctrl+Shift+F  寄件備份", "Body");
        mono.SetResourceReference(TextBlock.FontFamilyProperty, "Md.Font.Family.Mono");
        root.Children.Add(mono);

        Content = root;
        RefreshOnAppearanceChange(this, Refresh);
    }

    private void Refresh()
    {
        foreach (TypeRampStep step in DesignTokens.Default.TypeRamp)
        {
            double size = (double)FindResource($"Md.Font.{step.Name}.Size");
            double lineHeight = (double)FindResource($"Md.Font.{step.Name}.LineHeight");
            _metrics[step.Name].Text = $"{size:0.#} ／ {lineHeight:0.#} DIP・字重 {step.Weight}";
        }
    }
}
