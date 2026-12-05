using System.Text.RegularExpressions;
using MailDesk.Core.Compose;

namespace MailDesk.Core.Tests.Compose;

public sealed partial class DraftMessageIdTests
{
    [Fact]
    public void Message_id_is_26_lowercase_base32_characters_at_the_identity_domain()
    {
        string id = DraftMessageId.Create("Me@Example.COM", buffer => Random.Shared.NextBytes(buffer));

        Assert.Matches(Format(), id);
        Assert.EndsWith("@example.com>", id, StringComparison.Ordinal);
        Assert.DoesNotContain("me@", id, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Zero_bits_map_to_a_and_one_bits_map_to_7()
    {
        Assert.Equal("<aaaaaaaaaaaaaaaaaaaaaaaaaa@example.com>", DraftMessageId.Create("me@example.com", buffer => buffer.Clear()));
        Assert.Equal("<77777777777777777777777777@example.com>", DraftMessageId.Create("me@example.com", buffer => buffer.Fill(0xFF)));
    }

    [Fact]
    public void Bits_are_taken_most_significant_first()
    {
        // 0x08 0x86 ... 的前 15 位元是 00001 00010 00011，依序是 b、c、d
        string id = DraftMessageId.Create("me@example.com", buffer =>
        {
            buffer.Clear();
            buffer[0] = 0x08;
            buffer[1] = 0x86;
        });

        Assert.StartsWith("<bcd", id, StringComparison.Ordinal);
    }

    [Fact]
    public void Different_random_bytes_give_different_ids()
    {
        byte seed = 0;
        HashSet<string> ids = [.. Enumerable.Range(0, 100).Select(_ => DraftMessageId.Create("me@example.com", buffer => buffer.Fill(++seed)))];

        Assert.Equal(100, ids.Count);
    }

    [Fact]
    public void International_domain_is_converted_to_its_ascii_form()
    {
        string id = DraftMessageId.Create("我@例子.測試", buffer => buffer.Clear());

        Assert.Equal("<aaaaaaaaaaaaaaaaaaaaaaaaaa@xn--fsqu00a.xn--g6w251d>", id);
        Assert.Equal("xn--bcher-kva.example", DraftMessageId.AsciiDomainOf("a@Bücher.example"));
    }

    [Theory]
    [InlineData("no-domain")]
    [InlineData("user@")]
    public void Address_without_a_domain_is_rejected(string address)
    {
        Assert.Throws<ArgumentException>(() => DraftMessageId.Create(address, buffer => buffer.Clear()));
    }

    [Theory]
    [InlineData("<abc@Example.com>", "example.com")]
    [InlineData(" <abc@xn--fsqu00a.xn--g6w251d> ", "xn--fsqu00a.xn--g6w251d")]
    [InlineData("abc@example.com", null)]
    [InlineData("<abc>", null)]
    [InlineData("<@example.com>", null)]
    [InlineData("<abc@>", null)]
    public void Domain_of_a_message_id_is_read_back(string messageId, string? domain)
    {
        Assert.Equal(domain, DraftMessageId.DomainOf(messageId));
    }

    [GeneratedRegex("^<[a-z2-7]{26}@[a-z0-9.-]+>$")]
    private static partial Regex Format();
}
