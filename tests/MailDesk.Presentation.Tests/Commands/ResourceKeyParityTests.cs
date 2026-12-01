using System.Collections;
using System.Globalization;
using System.Resources;
using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Tests.Commands;

public sealed class ResourceKeyParityTests
{
    // 命令系統、命令面板與快捷鍵速查各自擁有的資源檔
    public static TheoryData<string> ResourceNames =>
    [
        "MailDesk.Presentation.Commands.CommandStrings",
        "MailDesk.Presentation.CommandPalette.CommandPaletteStrings",
        "MailDesk.Presentation.ShortcutHelp.ShortcutHelpStrings",
    ];

    [Theory]
    [MemberData(nameof(ResourceNames))]
    public void English_resources_define_exactly_the_same_keys_as_the_default_resources(string baseName)
    {
        ResourceManager resources = new(baseName, typeof(CommandRegistry).Assembly);

        string[] defaultKeys = Keys(resources, CultureInfo.InvariantCulture);
        string[] englishKeys = Keys(resources, CultureInfo.GetCultureInfo("en"));

        Assert.NotEmpty(defaultKeys);
        Assert.Equal(defaultKeys, englishKeys);
    }

    private static string[] Keys(ResourceManager resources, CultureInfo culture)
    {
        // 不往上層文化尋找：只比較這個文化自己的資源檔
        ResourceSet set = resources.GetResourceSet(culture, createIfNotExists: true, tryParents: false)
            ?? throw new InvalidOperationException($"No resources for '{culture.Name}' in '{resources.BaseName}'.");
        return [.. set.Cast<DictionaryEntry>().Select(entry => (string)entry.Key).Order(StringComparer.Ordinal)];
    }
}
