using System.Globalization;
using System.Text;
using System.Windows;
using MailDesk.DesignSystem.Theming;
using MailDesk.DesignSystem.Tokens;

namespace MailDesk.TokenGenerator;

/// <summary>產生出來的檔案；路徑相對於存放庫根目錄，以斜線分隔。</summary>
public sealed record GeneratedFile(string Path, string Content);

/// <summary>
/// 由設計 tokens 產生 WPF 資源字典與網頁的 CSS 變數。輸出只取決於來源檔的內容，
/// 測試在記憶體中重新產生並與簽入的檔案逐位元組比對。
/// </summary>
public static class TokenArtifacts
{
    public const string SourcePath = "src/MailDesk.DesignSystem/Tokens/tokens.json";
    public const string XamlDirectory = "src/MailDesk.DesignSystem/Themes/Generated";
    public const string CssPath = "src/web/src/shared/tokens.css";

    private const string Notice = "由設計 tokens 的來源檔產生，不要手動修改；修改來源檔後執行 token 產生器重新產生。";

    private static readonly string[] CssGenericFamilies = ["serif", "sans-serif", "monospace", "system-ui", "cursive", "fantasy"];

    public static IReadOnlyList<GeneratedFile> Generate(DesignTokens tokens) =>
    [
        new($"{XamlDirectory}/Colors.Light.xaml", ColorDictionary(tokens, ThemeVariant.Light)),
        new($"{XamlDirectory}/Colors.Dark.xaml", ColorDictionary(tokens, ThemeVariant.Dark)),
        new($"{XamlDirectory}/Colors.HighContrast.xaml", ColorDictionary(tokens, ThemeVariant.HighContrast)),
        new($"{XamlDirectory}/Tokens.xaml", MetricDictionary(tokens)),
        .. tokens.Densities.Select(density => new GeneratedFile($"{XamlDirectory}/Density.{density.Name}.xaml", DensityDictionary(density))),
        new(CssPath, Css(tokens)),
    ];

    private static string ColorDictionary(DesignTokens tokens, ThemeVariant variant)
    {
        var xaml = new Xaml();
        if (variant == ThemeVariant.HighContrast)
        {
            xaml.Comment(
                "高對比：筆刷以動態資源參考 Windows 的系統色，使用者切換對比主題或系統色時即時更新；",
                "色彩值在載入時讀取系統色，主題服務在系統色改變時重新載入這個字典。寫死色碼的 token 照來源檔。");
        }

        xaml.Open(
            "xmlns:po=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation/options\"",
            "xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\"",
            "mc:Ignorable=\"po\"");
        foreach (ColorToken token in tokens.Colors)
        {
            string value = variant switch
            {
                ThemeVariant.Light => token.Light,
                ThemeVariant.Dark => token.Dark,
                _ => token.HighContrast,
            };

            if (ColorMath.IsColorLiteral(value))
            {
                string color = ColorMath.ToXaml(ColorMath.Parse(value));
                xaml.Line($"<Color x:Key=\"Md.Color.{token.Name}\">{color}</Color>");
                xaml.Line($"<SolidColorBrush x:Key=\"Md.Brush.{token.Name}\" Color=\"{color}\" po:Freeze=\"True\" />");
            }
            else
            {
                string member = TokenColors.SystemColorMembers[value];
                xaml.Line($"<x:Static x:Key=\"Md.Color.{token.Name}\" Member=\"SystemColors.{member}\" />");
                xaml.Line($"<SolidColorBrush x:Key=\"Md.Brush.{token.Name}\" Color=\"{{DynamicResource {{x:Static SystemColors.{member}Key}}}}\" />");
            }
        }

        return xaml.Close();
    }

    private static string MetricDictionary(DesignTokens tokens)
    {
        var xaml = new Xaml();
        xaml.Open(
            "xmlns:sys=\"clr-namespace:System;assembly=System.Runtime\"",
            "xmlns:theming=\"clr-namespace:MailDesk.DesignSystem.Theming\"");

        xaml.Section("字族");
        xaml.Line($"<FontFamily x:Key=\"Md.Font.Family.Ui\">{WpfFamily(tokens.UiFontFamily)}</FontFamily>");
        xaml.Line($"<FontFamily x:Key=\"Md.Font.Family.Mono\">{WpfFamily(tokens.MonoFontFamily)}</FontFamily>");

        xaml.Section("字階：字級倍率 1.0 的尺寸與行高，主題服務依字級倍率覆寫");
        foreach (TypeRampStep step in tokens.TypeRamp)
        {
            xaml.Line($"<sys:Double x:Key=\"Md.Font.{step.Name}.Size\">{Number(step.Size)}</sys:Double>");
            xaml.Line($"<sys:Double x:Key=\"Md.Font.{step.Name}.LineHeight\">{Number(step.LineHeight)}</sys:Double>");
            xaml.Line($"<FontWeight x:Key=\"Md.Font.{step.Name}.Weight\">{WeightName(step.Weight)}</FontWeight>");
        }

        xaml.Section("間距：Md.Space 是長度，Md.Inset 是四邊相同的內距");
        foreach (double step in tokens.SpaceSteps)
        {
            xaml.Line($"<sys:Double x:Key=\"Md.Space.{Number(step)}\">{Number(step)}</sys:Double>");
        }

        foreach (double step in tokens.SpaceSteps)
        {
            xaml.Line($"<Thickness x:Key=\"Md.Inset.{Number(step)}\">{Number(step)}</Thickness>");
        }

        xaml.Section("圓角");
        foreach (NamedValue radius in tokens.Radius)
        {
            xaml.Line($"<CornerRadius x:Key=\"Md.Radius.{radius.Name}\">{Number(radius.Value)}</CornerRadius>");
        }

        xaml.Section("線條、圖示與頭像");
        Doubles(xaml, "Md.Stroke", tokens.Stroke);
        Doubles(xaml, "Md.Icon", tokens.Icon);
        Doubles(xaml, "Md.Avatar", tokens.Avatar);

        xaml.Section("動態");
        foreach (NamedValue duration in tokens.MotionDurations)
        {
            xaml.Line($"<Duration x:Key=\"Md.Motion.{duration.Name}\">0:0:{Number(duration.Value / 1000)}</Duration>");
        }

        foreach (EasingCurve easing in tokens.MotionEasings)
        {
            xaml.Line($"<theming:CubicBezierEasing x:Key=\"Md.Motion.Ease.{easing.Name}\" X1=\"{Number(easing.X1)}\" Y1=\"{Number(easing.Y1)}\" X2=\"{Number(easing.X2)}\" Y2=\"{Number(easing.Y2)}\" />");
        }

        xaml.Section("版面");
        Doubles(xaml, "Md.Layout", tokens.Layout);

        xaml.Section("文字樣式：只設定字族、尺寸、字重與行高，文字色由所在位置決定");
        foreach (TypeRampStep step in tokens.TypeRamp)
        {
            xaml.Line($"<Style x:Key=\"Md.Text.{step.Name}\" TargetType=\"TextBlock\">");
            xaml.Line("  <Setter Property=\"FontFamily\" Value=\"{DynamicResource Md.Font.Family.Ui}\" />");
            xaml.Line($"  <Setter Property=\"FontSize\" Value=\"{{DynamicResource Md.Font.{step.Name}.Size}}\" />");
            xaml.Line($"  <Setter Property=\"FontWeight\" Value=\"{{DynamicResource Md.Font.{step.Name}.Weight}}\" />");
            xaml.Line($"  <Setter Property=\"LineHeight\" Value=\"{{DynamicResource Md.Font.{step.Name}.LineHeight}}\" />");
            xaml.Line("  <Setter Property=\"LineStackingStrategy\" Value=\"BlockLineHeight\" />");
            xaml.Line("</Style>");
        }

        return xaml.Close();
    }

    private static string DensityDictionary(DensityValues density)
    {
        var xaml = new Xaml();
        xaml.Open("xmlns:sys=\"clr-namespace:System;assembly=System.Runtime\"");
        Doubles(xaml, "Md.Density", density.Values);
        return xaml.Close();
    }

    private static string Css(DesignTokens tokens)
    {
        var css = new StringBuilder();
        css.Append("/*\n")
            .Append("  ").Append(Notice).Append('\n')
            .Append("  這是沒有主機時的預設值：主機在頁面載入時與外觀改變時，以目前實際的值覆寫這些變數。\n")
            .Append("  :root 是淺色主題與標準密度、字級倍率 1.0；[data-theme=\"dark\"] 覆寫色彩。\n")
            .Append("*/\n");
        css.Append(CssVariables.ToRule(":root", [
            .. CssVariables.ForColors(tokens, TokenColors.ForTheme(tokens, ThemeVariant.Light)),
            .. CssVariables.ForMetrics(tokens, fontScale: 1.0, tokens.Densities[0].Name),
        ]));
        css.Append('\n');
        css.Append(CssVariables.ToRule("[data-theme=\"dark\"]", CssVariables.ForColors(tokens, TokenColors.ForTheme(tokens, ThemeVariant.Dark))));
        return css.ToString();
    }

    private static void Doubles(Xaml xaml, string prefix, IEnumerable<NamedValue> values)
    {
        foreach (NamedValue value in values)
        {
            xaml.Line($"<sys:Double x:Key=\"{prefix}.{value.Name}\">{Number(value.Value)}</sys:Double>");
        }
    }

    // CSS 的通用字族在 WPF 中沒有意義，WPF 找不到字型時一律退回系統的預設字型
    private static string WpfFamily(IEnumerable<string> families) =>
        string.Join(", ", families.Where(family => !CssGenericFamilies.Contains(family)));

    private static string WeightName(int weight) => weight switch
    {
        100 => nameof(FontWeights.Thin),
        200 => nameof(FontWeights.ExtraLight),
        300 => nameof(FontWeights.Light),
        400 => nameof(FontWeights.Normal),
        500 => nameof(FontWeights.Medium),
        600 => nameof(FontWeights.SemiBold),
        700 => nameof(FontWeights.Bold),
        800 => nameof(FontWeights.ExtraBold),
        900 => nameof(FontWeights.Black),
        _ => throw new NotSupportedException($"Font weight {weight} has no WPF name."),
    };

    private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>以固定格式寫出資源字典：兩個空白縮排、LF 換行、檔尾一個換行。</summary>
    private sealed class Xaml
    {
        private readonly StringBuilder _text = new();

        public void Comment(params string[] lines)
        {
            _text.Append("<!--\n");
            foreach (string line in lines)
            {
                _text.Append("  ").Append(line).Append('\n');
            }

            _text.Append("-->\n");
        }

        public void Open(params string[] namespaces)
        {
            _text.Append("<!-- ").Append(Notice).Append(" -->\n");
            _text.Append("<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"\n");
            _text.Append("                    xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"");
            foreach (string item in namespaces)
            {
                _text.Append("\n                    ").Append(item);
            }

            _text.Append(">\n");
        }

        public void Section(string title) => _text.Append('\n').Append("  <!-- ").Append(title).Append(" -->\n");

        public void Line(string line) => _text.Append("  ").Append(line).Append('\n');

        public string Close() => _text.Append("</ResourceDictionary>\n").ToString();
    }
}
