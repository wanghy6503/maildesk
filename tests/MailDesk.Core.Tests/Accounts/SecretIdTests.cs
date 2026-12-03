using System.Text.Json;
using MailDesk.Core.Accounts;

namespace MailDesk.Core.Tests.Accounts;

public sealed class SecretIdTests
{
    [Fact]
    public void New_identifiers_are_32_lowercase_hexadecimal_characters_and_do_not_repeat()
    {
        SecretId[] ids = [.. Enumerable.Range(0, 1000).Select(_ => SecretId.New())];

        Assert.All(ids, id => Assert.Matches("^[0-9a-f]{32}$", id.Value));
        Assert.Equal(ids.Length, ids.Distinct().Count());
    }

    [Fact]
    public void Parsing_the_text_of_an_identifier_gives_an_equal_identifier()
    {
        SecretId id = SecretId.New();

        Assert.Equal(id, SecretId.Parse(id.Value));
        Assert.True(SecretId.TryParse(id.ToString(), out SecretId parsed));
        Assert.Equal(id, parsed);
        Assert.Equal(id.Value[..6], id.LogPrefix);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0123456789abcdef0123456789abcde")]
    [InlineData("0123456789abcdef0123456789abcdef0")]
    [InlineData("0123456789ABCDEF0123456789abcdef")]
    [InlineData(" 0123456789abcdef0123456789abcde")]
    [InlineData("0123456789abcdef0123456789abcdeg")]
    [InlineData("../../../../../../../settings.json")]
    [InlineData("..\\..\\..\\..\\..\\..\\..\\..\\a.txt")]
    [InlineData("0123456789abcdef/123456789abcdef")]
    [InlineData("0123456789abcdef0123456789abcd:x")]
    [InlineData("０123456789abcdef0123456789abcdef")]
    public void Text_that_is_not_exactly_32_lowercase_hexadecimal_characters_is_rejected(string? text)
    {
        Assert.False(SecretId.TryParse(text, out SecretId id));
        Assert.Equal(default, id);
        Assert.Throws<FormatException>(() => SecretId.Parse(text!));
    }

    [Fact]
    public void Default_value_is_not_an_identifier()
    {
        SecretId id = default;

        Assert.Throws<InvalidOperationException>(() => id.Value);
        Assert.Equal(string.Empty, id.ToString());
    }

    [Fact]
    public void Secret_value_never_appears_in_the_text_or_json_of_a_read_result()
    {
        var found = new SecretFound("hunter2");

        Assert.Equal("hunter2", found.Value);
        Assert.DoesNotContain("hunter2", found.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", JsonSerializer.Serialize(found), StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", JsonSerializer.Serialize<SecretReadResult>(found), StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => new SecretFound(string.Empty));
    }
}
