using System.Security.Cryptography;
using System.Text;
using MailDesk.Infrastructure.Storage.Content;

namespace MailDesk.Infrastructure.Tests.Storage.Content;

public sealed class ContentHashTests
{
    private const string Valid = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    [Fact]
    public void Sixty_four_lowercase_hexadecimal_characters_are_accepted_unchanged()
    {
        Assert.True(ContentHash.TryParse(Valid, out ContentHash hash));
        Assert.Equal(Valid, hash.Value);
        Assert.Equal(hash, ContentHash.Parse(Valid));
    }

    public static TheoryData<string?, string> InvalidValues => new()
    {
        { null, "null" },
        { "", "empty" },
        { Valid.ToUpperInvariant(), "uppercase" },
        { Valid[..63], "63 characters" },
        { Valid + "0", "65 characters" },
        { "g" + Valid[1..], "a non-hexadecimal letter" },
        { "../" + Valid[3..], "a parent directory segment" },
        { ".." + Valid[2..], "two dots" },
        { "ab/" + Valid[3..], "a forward slash" },
        { "ab\\" + Valid[3..], "a backslash" },
        { " " + Valid[1..], "a space" },
        { "C:" + Valid[2..], "a drive prefix" },
    };

    [Theory]
    [MemberData(nameof(InvalidValues))]
    public void Strings_that_are_not_exactly_sixty_four_lowercase_hexadecimal_characters_are_rejected(string? value, string reason)
    {
        Assert.False(ContentHash.TryParse(value, out _), $"A value with {reason} must be rejected.");
        if (value is not null)
        {
            Assert.Throws<FormatException>(() => ContentHash.Parse(value));
        }
    }

    [Fact]
    public void Digest_is_formatted_as_lowercase_hexadecimal()
    {
        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes("abc"));

        ContentHash hash = ContentHash.FromSha256(digest);

        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", hash.Value);
        Assert.Throws<ArgumentException>(() => ContentHash.FromSha256(digest.AsSpan(0, 31)));
    }

    [Fact]
    public void Uninitialized_hash_cannot_be_used_as_an_address()
    {
        ContentHash hash = default;

        Assert.Throws<InvalidOperationException>(() => hash.Value);
        Assert.NotEqual(ContentHash.Parse(Valid), hash);
    }

    [Fact]
    public void Short_form_is_the_first_eight_characters()
    {
        Assert.Equal("e3b0c442", ContentHash.Parse(Valid).ToShortString());
    }
}
