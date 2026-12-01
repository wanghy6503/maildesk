using System.Collections;
using System.Globalization;
using System.Resources;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;

namespace MailDesk.Presentation.Tests.Mailbox;

public sealed class ResourceParityTests
{
    public static TheoryData<Type> ResourceOwners() => [typeof(MailboxStrings), typeof(ReadingStrings)];

    [Theory]
    [MemberData(nameof(ResourceOwners))]
    public void English_resources_have_exactly_the_same_keys_as_the_default_resources(Type owner)
    {
        var resources = new ResourceManager(owner.FullName!, owner.Assembly);

        SortedSet<string> neutral = Keys(resources, CultureInfo.InvariantCulture);
        SortedSet<string> english = Keys(resources, CultureInfo.GetCultureInfo("en"));

        Assert.NotEmpty(neutral);
        Assert.Equal(neutral, english);
    }

    [Theory]
    [MemberData(nameof(ResourceOwners))]
    public void English_resources_keep_the_same_placeholders(Type owner)
    {
        var resources = new ResourceManager(owner.FullName!, owner.Assembly);
        ResourceSet neutral = resources.GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: false)!;
        ResourceSet english = resources.GetResourceSet(CultureInfo.GetCultureInfo("en"), createIfNotExists: true, tryParents: false)!;

        foreach (DictionaryEntry entry in neutral)
        {
            string key = (string)entry.Key;
            Assert.Equal(Placeholders((string)entry.Value!), Placeholders(english.GetString(key)!));
        }
    }

    private static SortedSet<string> Keys(ResourceManager resources, CultureInfo culture)
    {
        ResourceSet set = resources.GetResourceSet(culture, createIfNotExists: true, tryParents: false)
            ?? throw new InvalidOperationException($"No resources for '{culture.Name}'.");
        return [.. set.Cast<DictionaryEntry>().Select(entry => (string)entry.Key)];
    }

    private static SortedSet<string> Placeholders(string text) =>
        [.. System.Text.RegularExpressions.Regex.Matches(text, @"\{\d+\}").Select(match => match.Value)];
}
