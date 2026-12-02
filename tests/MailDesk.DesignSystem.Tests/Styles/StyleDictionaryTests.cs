using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MailDesk.DesignSystem.Tests.Controls;
using MailDesk.DesignSystem.Theming;

namespace MailDesk.DesignSystem.Tests.Styles;

public sealed class StyleDictionaryTests
{
    private const string StylesFolder = "src/MailDesk.DesignSystem/Styles";

    public static TheoryData<string> Dictionaries { get; } =
        [.. Directory.GetFiles(Repository.PathOf(StylesFolder), "*.xaml").Select(file => Path.GetFileName(file)).Where(name => name != "Controls.xaml").Order()];

    [Fact]
    public void The_controls_dictionary_merges_every_style_dictionary()
    {
        string[] merged = WpfThread.Invoke(_ =>
        {
            var controls = new ResourceDictionary { Source = Uri("Controls.xaml") };
            return controls.MergedDictionaries.Select(dictionary => dictionary.Source.OriginalString.Split('/')[^1]).ToArray();
        });

        Assert.Equal(Dictionaries.Select(row => (string)row.Data), merged.Order());
    }

    [Theory]
    [MemberData(nameof(Dictionaries))]
    public void Every_style_applies_to_its_control_in_every_theme(string file)
    {
        List<string> applied = WpfThread.Invoke(theme =>
        {
            var dictionary = new ResourceDictionary { Source = Uri(file) };
            List<string> keys = [];
            foreach (ThemePreference preference in new[] { ThemePreference.Light, ThemePreference.Dark, ThemePreference.HighContrast })
            {
                theme.Apply(AppearanceSettings.Default with { Theme = preference });
                foreach (DictionaryEntry entry in dictionary)
                {
                    if (entry.Value is not Style style)
                    {
                        continue;
                    }

                    FrameworkElement element = Create(style.TargetType);
                    element.Style = style;
                    if (element is ToolTip or ContextMenu)
                    {
                        // 只能是彈出視窗根元素的控制項直接量測
                        Layout.Arrange(element);
                    }
                    else
                    {
                        Layout.Host(element);
                    }

                    keys.Add($"{preference}:{entry.Key}");
                }
            }

            return keys;
        });

        Assert.NotEmpty(applied);
    }

    private static Uri Uri(string file) => new($"pack://application:,,,/MailDesk.DesignSystem;component/Styles/{file}", UriKind.Absolute);

    // 樣式的目標型別是抽象型別或介面時，以一個具體的控制項代表
    private static FrameworkElement Create(Type target)
    {
        if (target.IsAbstract || target.IsInterface || target.GetConstructor(Type.EmptyTypes) is null)
        {
            return typeof(ButtonBase).IsAssignableFrom(target) ? new Button() : new Control();
        }

        return (FrameworkElement)Activator.CreateInstance(target)!;
    }
}
