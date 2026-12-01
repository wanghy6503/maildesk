using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;
using MailDesk.DesignSystem.Feedback;
using MailDesk.DesignSystem.Theming;
using static MailDesk.DesignSystem.Tests.Feedback.FeedbackTestSupport;

namespace MailDesk.DesignSystem.Tests.Feedback;

public sealed partial class FeedbackStyleTests
{
    private static readonly string FeedbackFolder = Repository.PathOf("src/MailDesk.DesignSystem/Feedback");

    public static TheoryData<string> Dictionaries => [.. DictionaryFiles()];

    [Theory]
    [MemberData(nameof(Dictionaries))]
    public void Every_feedback_dictionary_loads(string file)
    {
        int count = WpfThread.Invoke(_ =>
        {
            var dictionary = new ResourceDictionary { Source = new Uri($"pack://application:,,,/MailDesk.DesignSystem;component/Feedback/{file}") };
            return dictionary.Count + dictionary.MergedDictionaries.Count;
        });

        Assert.True(count > 0);
    }

    [Fact]
    public void The_entry_dictionary_merges_every_feedback_dictionary()
    {
        XDocument entry = XDocument.Load(Path.Combine(FeedbackFolder, "Feedback.xaml"));
        string[] merged = [.. entry.Descendants().Attributes("Source").Select(source => Path.GetFileName(source.Value)).Order(StringComparer.Ordinal)];

        Assert.Equal([.. DictionaryFiles().Where(file => file != "Feedback.xaml")], merged);
    }

    /// <summary>
    /// 元件只建立一次，再依序切換三種主題：每個元件的關鍵表面與文字都要等於當下主題的 token，證明樣式已套用而且以動態資源即時更新。
    /// </summary>
    [Fact]
    public void Every_component_applies_its_style_and_follows_the_light_dark_and_high_contrast_themes()
    {
        List<string> mismatches = WpfThread.Invoke(theme =>
        {
            AppearanceSettings original = theme.Settings;
            var toast = new Toast { Message = "Archived", ActionText = "Undo" };
            var bar = new NotificationBar
            {
                ItemsSource = new[] { new NotificationBarItem { Id = "offline", Kind = NotificationKind.Warning, Title = "Offline", Message = "Changes are sent later." } },
            };
            var dialogHost = new DialogHost();
            var status = new ShellStatusBar { StatusText = "Syncing", DetailText = "120 conversations" };
            var badge = new AttentionBadge { Count = 3 };
            var panel = new StackPanel { Children = { toast, bar, dialogHost, status, badge } };
            Window window = ShowWindow(panel, 640, 640);
            List<string> mismatches = [];
            try
            {
                foreach (ThemePreference preference in new[] { ThemePreference.Light, ThemePreference.Dark, ThemePreference.HighContrast })
                {
                    theme.Apply(original with { Theme = preference });
                    window.UpdateLayout();

                    Check(mismatches, preference, "toast surface", Find<Border>(toast).Background, "Surface.Inverse");
                    Check(mismatches, preference, "toast message", Find<TextBlock>(toast).Foreground, "Text.Inverse");
                    Check(mismatches, preference, "toast action", ((Control)toast.Template.FindName("PART_Action", toast)).Foreground, "Text.Inverse");
                    Check(mismatches, preference, "warning notification", Find<Border>(bar, border => border.Name == "Card").Background, "Status.Warning.Surface");
                    Check(mismatches, preference, "dialog surface", ((Border)dialogHost.Template.FindName("Surface", dialogHost)).Background, "Surface.Raised");
                    Check(mismatches, preference, "dialog scrim", Find<Border>((DependencyObject)dialogHost.Template.FindName("PART_Overlay", dialogHost)).Background, "Surface.Scrim");
                    Check(mismatches, preference, "status text", Find<TextBlock>(status, text => text.Text == "Syncing").Foreground, "Text.Secondary");
                    Check(mismatches, preference, "attention badge", Find<Border>(badge, border => border.Child is TextBlock).Background, "Status.Danger.Fill");
                }
            }
            finally
            {
                theme.Apply(original);
                window.Close();
            }

            return mismatches;
        });

        Assert.True(mismatches.Count == 0, string.Join(Environment.NewLine, mismatches));
    }

    [Fact]
    public void Feedback_xaml_contains_no_hard_coded_colors()
    {
        HashSet<string> namedColors = [.. typeof(Colors).GetProperties().Select(property => property.Name).Where(name => name != nameof(Colors.Transparent))];
        List<string> violations = [];
        foreach (string file in Directory.GetFiles(FeedbackFolder, "*.xaml"))
        {
            foreach (XAttribute attribute in XDocument.Load(file, LoadOptions.SetLineInfo).Descendants().Attributes())
            {
                string value = attribute.Value.Trim();
                if (ColorCode().IsMatch(value) || namedColors.Contains(value))
                {
                    violations.Add($"{Path.GetFileName(file)}({((System.Xml.IXmlLineInfo)attribute).LineNumber}): {attribute.Name.LocalName}=\"{value}\"");
                }
            }
        }

        Assert.True(violations.Count == 0, "Use Md.* tokens instead of colors:" + Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    [Theory]
    [InlineData("#FFF")]
    [InlineData("#80FFFFFF")]
    [InlineData("sc#1,0,0,0")]
    public void The_color_scan_recognises_color_codes(string value) => Assert.Matches(ColorCode(), value);

    [Fact]
    public void English_resources_define_exactly_the_same_keys_as_the_default_resources()
    {
        var resources = new ResourceManager(typeof(FeedbackText).FullName!, typeof(FeedbackText).Assembly);

        string[] defaultKeys = Keys(resources, CultureInfo.InvariantCulture);
        string[] englishKeys = Keys(resources, CultureInfo.GetCultureInfo("en"));

        Assert.NotEmpty(defaultKeys);
        Assert.Equal(defaultKeys, englishKeys);
    }

    private static void Check(List<string> mismatches, ThemePreference preference, string part, Brush? actual, string token)
    {
        Color expected = Token(token);
        Color? color = (actual as SolidColorBrush)?.Color;
        if (color != expected)
        {
            mismatches.Add($"{preference} {part}: expected {token} {expected}, found {color?.ToString(CultureInfo.InvariantCulture) ?? actual?.GetType().Name ?? "nothing"}");
        }
    }

    private static string[] DictionaryFiles() =>
        [.. Directory.GetFiles(FeedbackFolder, "*.xaml").Select(file => Path.GetFileName(file)).Order(StringComparer.Ordinal)];

    private static string[] Keys(ResourceManager resources, CultureInfo culture)
    {
        ResourceSet set = resources.GetResourceSet(culture, createIfNotExists: true, tryParents: false)
            ?? throw new InvalidOperationException($"No resources for '{culture.Name}' in '{resources.BaseName}'.");
        return [.. set.Cast<DictionaryEntry>().Select(entry => (string)entry.Key).Order(StringComparer.Ordinal)];
    }

    [GeneratedRegex(@"^(#[0-9A-Fa-f]{3,8}|sc#.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex ColorCode();
}
