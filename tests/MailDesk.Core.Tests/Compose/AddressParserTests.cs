using MailDesk.Core.Compose;

namespace MailDesk.Core.Tests.Compose;

public sealed class AddressParserTests
{
    public static TheoryData<string, AddressToken[]> Inputs => new()
    {
        { "a@example.com", [new(null, "a@example.com", true)] },
        { "  a@example.com  ", [new(null, "a@example.com", true)] },
        { "Alice <alice@example.com>", [new("Alice", "alice@example.com", true)] },
        { "\"Wang, Alice\" <alice@example.com>", [new("Wang, Alice", "alice@example.com", true)] },
        { "\"Say \\\"hi\\\"\" <a@example.com>", [new("Say \"hi\"", "a@example.com", true)] },
        { "<alice@example.com>", [new(null, "alice@example.com", true)] },
        { "alice@example.com (Alice Wang)", [new("Alice Wang", "alice@example.com", true)] },
        { "王小明 <ming@example.com>", [new("王小明", "ming@example.com", true)] },
        {
            "a@example.com, b@example.org; c@example.net\nd@example.com\r\ne@example.com",
            [
                new(null, "a@example.com", true),
                new(null, "b@example.org", true),
                new(null, "c@example.net", true),
                new(null, "d@example.com", true),
                new(null, "e@example.com", true),
            ]
        },
        { "a@example.com,, ;\n", [new(null, "a@example.com", true)] },
        { "not an address", [new(null, "not an address", false)] },
        { "Alice <alice@example.com", [new(null, "Alice <alice@example.com", false)] },
        { "Alice <alice@example.com> extra", [new(null, "Alice <alice@example.com> extra", false)] },
        { "Alice <>", [new(null, "Alice <>", false)] },
        { "Alice <not-an-address>", [new("Alice", "not-an-address", false)] },
        { "(Alice)", [new(null, "(Alice)", false)] },
        {
            "good@example.com, bad@, \"Unclosed <x@example.com>\nnext@example.com",
            [
                new(null, "good@example.com", true),
                new(null, "bad@", false),
                new(null, "\"Unclosed <x@example.com>", false),
                new(null, "next@example.com", true),
            ]
        },
    };

    [Theory]
    [MemberData(nameof(Inputs))]
    public void Text_is_split_into_address_tokens(string text, AddressToken[] expected)
    {
        Assert.Equal(expected, AddressParser.Parse(text));
    }

    [Theory]
    [InlineData("a@example.com", true)]
    [InlineData("first.last@example.co.uk", true)]
    [InlineData("a+tag@example.com", true)]
    [InlineData("x!#$%&'*+-/=?^_`{|}~@example.com", true)]
    [InlineData("\"quoted\"@example.com", true)]
    [InlineData("\"a@b\"@example.com", true)]
    [InlineData("\"esc\\\"aped\"@example.com", true)]
    [InlineData("user@sub-domain.example.com", true)]
    [InlineData("user@123.example", true)]
    [InlineData("使用者@example.com", true)]
    [InlineData("user@例子.測試", true)]
    [InlineData("user@bücher.example", true)]
    [InlineData("", false)]
    [InlineData("plain", false)]
    [InlineData("@example.com", false)]
    [InlineData("user@", false)]
    [InlineData("user@localhost", false)]
    [InlineData("user@example..com", false)]
    [InlineData("user@.example.com", false)]
    [InlineData("user@example.com.", false)]
    [InlineData("user@-example.com", false)]
    [InlineData("user@example-.com", false)]
    [InlineData("user@exa_mple.com", false)]
    [InlineData("user@[127.0.0.1]", false)]
    [InlineData(".user@example.com", false)]
    [InlineData("user.@example.com", false)]
    [InlineData("us..er@example.com", false)]
    [InlineData("us er@example.com", false)]
    [InlineData("\"us er\"@example.com", false)]
    [InlineData("user @example.com", false)]
    [InlineData("<user@example.com>", false)]
    [InlineData("us<er@example.com", false)]
    [InlineData("a@b@example.com", false)]
    [InlineData("\"unclosed@example.com", false)]
    [InlineData("\"a\"b\"@example.com", false)]
    [InlineData("user(comment)@example.com", false)]
    [InlineData("user@例子", false)]
    public void Address_validity_follows_the_format_rules(string address, bool valid)
    {
        Assert.Equal(valid, AddressValidation.IsValid(address));
    }

    [Theory]
    [InlineData("a@example.com", true)]
    [InlineData("a@例子.測試", true)]
    [InlineData("使用者@example.com", false)]
    [InlineData("josé@example.com", false)]
    public void Ascii_local_part_ignores_the_domain(string address, bool ascii)
    {
        Assert.Equal(ascii, AddressValidation.HasAsciiLocalPart(address));
    }
}
