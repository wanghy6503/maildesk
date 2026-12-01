using System.Collections;
using System.Globalization;
using System.Resources;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Tests.Feedback;

public sealed class FeedbackResourceTests
{
    [Fact]
    public void English_resources_define_exactly_the_same_keys_as_the_default_resources()
    {
        ResourceManager resources = new("MailDesk.Presentation.Feedback.FeedbackStrings", typeof(ToastService).Assembly);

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
