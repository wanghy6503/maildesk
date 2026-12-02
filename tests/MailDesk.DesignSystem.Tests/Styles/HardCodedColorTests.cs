using System.Collections;
using System.Text.RegularExpressions;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;

namespace MailDesk.DesignSystem.Tests.Styles;

/// <summary>
/// 基礎控制項的樣式與控制項只使用設計 token：XAML 中沒有色碼常值，也不直接參考 WPF-UI 調色盤的資源鍵
/// （那些鍵的值由 WPF-UI 決定，只有其中一部分經過橋接字典對應到 MailDesk 的 token）。
/// </summary>
public sealed partial class HardCodedColorTests
{
    private static readonly string[] Folders = ["src/MailDesk.DesignSystem/Styles", "src/MailDesk.DesignSystem/Controls"];

    // 確實需要的例外逐一列在這裡並說明原因；目前沒有任何例外
    private static readonly HashSet<string> AllowedPaletteKeys = [];

    [Fact]
    public void Xaml_contains_no_color_literals()
    {
        List<string> violations = [];
        foreach (string file in XamlFiles())
        {
            string text = File.ReadAllText(file);
            violations.AddRange(ColorLiteral().Matches(text).Select(match => $"{Relative(file)}: {match.Value}"));
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Xaml_does_not_reference_the_wpf_ui_palette()
    {
        HashSet<string> palette = WpfThread.Invoke(_ =>
        {
            HashSet<string> keys = [];
            // WPF-UI 沒有可以直接載入的高對比主題字典（高對比時改用系統色），淺色與深色涵蓋調色盤的鍵
            foreach (ApplicationTheme theme in new[] { ApplicationTheme.Light, ApplicationTheme.Dark })
            {
                var dictionary = new ThemesDictionary { Theme = theme };
                foreach (DictionaryEntry entry in dictionary)
                {
                    if (entry.Key is string key)
                    {
                        keys.Add(key);
                    }
                }
            }

            return keys;
        });
        Assert.NotEmpty(palette);

        List<string> violations = [];
        foreach (string file in XamlFiles())
        {
            foreach (Match match in ResourceReference().Matches(File.ReadAllText(file)))
            {
                string key = match.Groups["key"].Value;
                if (palette.Contains(key) && !AllowedPaletteKeys.Contains(key))
                {
                    violations.Add($"{Relative(file)}: {match.Value}");
                }
            }
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void The_scan_covers_the_style_dictionaries()
    {
        Assert.Contains(XamlFiles(), file => Path.GetFileName(file) == "Buttons.xaml");
    }

    private static string[] XamlFiles() =>
        [.. Folders.Select(Repository.PathOf).Where(Directory.Exists).SelectMany(folder => Directory.GetFiles(folder, "*.xaml", SearchOption.AllDirectories))];

    private static string Relative(string file) => Path.GetRelativePath(Repository.Root, file);

    // 屬性值或元素內容中以 # 開頭的十六進位色碼，例如 "#FF2257D6" 或 >#2257D6<
    [GeneratedRegex("""(?<=["'>]\s*)#[0-9A-Fa-f]{3,8}\b""")]
    private static partial Regex ColorLiteral();

    // {DynamicResource Key}、{StaticResource Key} 與 ResourceKey="Key"
    [GeneratedRegex("""(?:\{(?:DynamicResource|StaticResource)\s+(?:ResourceKey=)?(?<key>[^}\s]+)\s*\}|ResourceKey="(?<key>[^"]+)")""")]
    private static partial Regex ResourceReference();
}
