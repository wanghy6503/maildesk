using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using MailDesk.DesignSystem.Mail;

namespace MailDesk.DesignSystem.Tests.Mail;

/// <summary>郵件元件的 XAML 只使用設計系統的 token；資源檔的中英文版本一致。</summary>
public sealed partial class MailMarkupTests
{
    // 確實需要的例外，逐一說明原因
    private static readonly Dictionary<string, string> AllowedResourceReferences = new(StringComparer.Ordinal)
    {
        // 搜尋建議清單沿用清單控制項的樣式，只覆寫底色與外框；這是樣式的型別鍵，不是調色盤
        ["{StaticResource {x:Type ListBox}}"] = "basing the suggestion list on the list control style",

        // 一排篩選條件的項目樣式以篩選條件自己的樣式為基礎，只加上間距
        ["{StaticResource {x:Type mail:FilterChip}}"] = "basing the filter bar item style on the filter chip style",
    };

    private static readonly string MailFolder = Repository.PathOf("src/MailDesk.DesignSystem/Mail");

    [Fact]
    public void Mail_xaml_has_no_hard_coded_colors()
    {
        string[] named = [.. typeof(Colors).GetProperties(BindingFlags.Public | BindingFlags.Static).Select(property => property.Name)];
        List<string> violations = [];
        foreach ((string file, XAttribute attribute) in Attributes())
        {
            string value = attribute.Value.Trim();
            if (HexColor().IsMatch(value))
            {
                violations.Add($"{file}: {attribute.Name.LocalName}=\"{value}\" is a color literal.");
            }

            // 透明只用來讓空白的區域也能接收滑鼠，不是可見的顏色
            if (value != nameof(Colors.Transparent) && named.Contains(value, StringComparer.OrdinalIgnoreCase) && attribute.Name.LocalName is not ("Content" or "Symbol" or "Text"))
            {
                violations.Add($"{file}: {attribute.Name.LocalName}=\"{value}\" is a named color.");
            }
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Mail_xaml_references_only_design_system_resource_keys()
    {
        List<string> violations = [];
        foreach ((string file, XAttribute attribute) in Attributes())
        {
            string value = attribute.Value;
            if (AllowedResourceReferences.ContainsKey(value) || !value.Contains("Resource ", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (Match match in ResourceReference().Matches(value))
            {
                if (!match.Groups["key"].Value.StartsWith("Md.", StringComparison.Ordinal))
                {
                    violations.Add($"{file}: {value} does not use a design system key.");
                }
            }
        }

        foreach ((string file, XAttribute attribute) in Attributes().Where(pair => pair.Attribute.Value.Contains("SystemColors", StringComparison.Ordinal)))
        {
            violations.Add($"{file}: {attribute.Value} uses a system color directly.");
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Every_design_system_key_used_by_mail_xaml_exists()
    {
        string[] keys = [.. Attributes()
            .SelectMany(pair => ResourceReference().Matches(pair.Attribute.Value))
            .Select(match => match.Groups["key"].Value)
            .Where(key => key.StartsWith("Md.", StringComparison.Ordinal))
            .Distinct()];

        string[] missing = WpfThread.Invoke(_ => keys.Where(key => Application.Current.TryFindResource(key) is null).ToArray());

        Assert.NotEmpty(keys);
        Assert.Empty(missing);
    }

    [Fact]
    public void English_and_default_resources_have_the_same_keys_and_resolve_in_both_cultures()
    {
        string[] neutral = Keys("MailStrings.resx");
        string[] english = Keys("MailStrings.en.resx");
        Assert.Equal(neutral.Order(StringComparer.Ordinal), english.Order(StringComparer.Ordinal));

        (string Chinese, string English)[] texts = WpfThread.Invoke(_ =>
        {
            CultureInfo original = CultureInfo.CurrentUICulture;
            try
            {
                return neutral.Select(key =>
                {
                    CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-TW");
                    string chinese = MailStrings.Get(key);
                    CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
                    return (chinese, MailStrings.Get(key));
                }).ToArray();
            }
            finally
            {
                CultureInfo.CurrentUICulture = original;
            }
        });

        // 兩種語言都取得到文字，而且英文版真的是另一份翻譯
        Assert.All(texts, pair => Assert.False(string.IsNullOrWhiteSpace(pair.Chinese) || string.IsNullOrWhiteSpace(pair.English)));
        Assert.Contains(texts, pair => pair.Chinese == "未讀" && pair.English == "Unread");
    }

    private static string[] Keys(string file) =>
        [.. XDocument.Load(Path.Combine(MailFolder, file)).Root!.Elements("data").Select(data => (string)data.Attribute("name")!)];

    private static IEnumerable<(string File, XAttribute Attribute)> Attributes() =>
        Directory.EnumerateFiles(MailFolder, "*.xaml")
            .SelectMany(file => XDocument.Load(file).Descendants().Attributes().Select(attribute => (Path.GetFileName(file), attribute)));

    [GeneratedRegex(@"^#[0-9A-Fa-f]{3,8}$", RegexOptions.CultureInvariant)]
    private static partial Regex HexColor();

    [GeneratedRegex(@"\{(?:Dynamic|Static)Resource\s+(?<key>[^}\s]+)\}", RegexOptions.CultureInvariant)]
    private static partial Regex ResourceReference();
}
