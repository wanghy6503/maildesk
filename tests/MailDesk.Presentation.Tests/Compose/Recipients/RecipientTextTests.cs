using System.Collections;
using System.Globalization;
using System.Resources;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Compose.Recipients;
using static MailDesk.Presentation.Tests.Compose.Recipients.Recipients;

namespace MailDesk.Presentation.Tests.Compose.Recipients;

public sealed class RecipientTextTests
{
    [Theory]
    [InlineData(null, "ming@example.com", "ming@example.com")]
    [InlineData("Wang Ming", "ming@example.com", "Wang Ming <ming@example.com>")]
    [InlineData("Wang, Ming", "ming@example.com", "\"Wang, Ming\" <ming@example.com>")]
    [InlineData("Ming \"MW\" Wang", "ming@example.com", "\"Ming \\\"MW\\\" Wang\" <ming@example.com>")]
    [InlineData("ming@example.org", "ming@example.com", "\"ming@example.org\" <ming@example.com>")]
    public void Formatted_text_parses_back_to_the_same_name_and_address(string? name, string address, string expected)
    {
        string text = RecipientText.Format(new EmailAddress(name, address));

        Assert.Equal(expected, text);
        AddressToken parsed = Assert.Single(AddressParser.Parse(text));
        Assert.Equal((name, address, true), (parsed.DisplayName, parsed.Address, parsed.IsValid));
    }

    [Fact]
    public void A_list_is_joined_with_commas()
    {
        Assert.Equal(
            "a@example.com, B <b@example.org>",
            RecipientText.FormatList([Address("a@example.com"), Address("b@example.org", "B")]));
    }

    [Fact]
    public void The_clipboard_payload_round_trips_names_and_invalid_text()
    {
        EmailAddress[] addresses = [Address("ming@example.com", "Wang, \"Ming\""), Address("not valid")];

        IReadOnlyList<EmailAddress>? read = RecipientText.Deserialize(RecipientText.Serialize(addresses));

        Assert.Equal(addresses, read);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"address\":\"a@example.com\"}")]
    [InlineData("[{\"name\":\"A\"}]")]
    [InlineData("[{\"address\":\"\"}]")]
    [InlineData("[1]")]
    public void A_foreign_payload_with_the_same_format_name_is_ignored(string payload)
    {
        Assert.Null(RecipientText.Deserialize(payload));
    }

    [Fact]
    public void English_resources_have_the_same_keys_and_placeholders_as_the_default_resources()
    {
        var resources = new ResourceManager(typeof(RecipientStrings).FullName!, typeof(RecipientStrings).Assembly);
        ResourceSet neutral = resources.GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: false)!;
        ResourceSet english = resources.GetResourceSet(CultureInfo.GetCultureInfo("en"), createIfNotExists: true, tryParents: false)!;

        Dictionary<string, string> neutralEntries = neutral.Cast<DictionaryEntry>().ToDictionary(entry => (string)entry.Key, entry => (string)entry.Value!);
        Dictionary<string, string> englishEntries = english.Cast<DictionaryEntry>().ToDictionary(entry => (string)entry.Key, entry => (string)entry.Value!);

        Assert.NotEmpty(neutralEntries);
        Assert.Equal(neutralEntries.Keys.Order(), englishEntries.Keys.Order());
        foreach ((string key, string value) in neutralEntries)
        {
            Assert.Equal(Placeholders(value), Placeholders(englishEntries[key]));
        }
    }

    private static string[] Placeholders(string text) =>
        [.. System.Text.RegularExpressions.Regex.Matches(text, @"\{\d+\}").Select(match => match.Value).Order()];
}
