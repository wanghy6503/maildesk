using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using static MailDesk.Core.Tests.Compose.ComposeFixtures;

namespace MailDesk.Core.Tests.Compose;

public sealed class AddressEquivalenceTests
{
    [Theory]
    [InlineData("a@example.com", "a@example.com")]
    [InlineData("A@Example.COM", "a@example.com")]
    [InlineData("a+news@example.com", "a@example.com")]
    [InlineData("a+news+more@example.com", "a@example.com")]
    [InlineData("  A+X@example.com ", "a@example.com")]
    [InlineData("+tag@example.com", "@example.com")]
    [InlineData("a@b+c.example.com", "a@b+c.example.com")]
    [InlineData("no-at-sign", "no-at-sign")]
    public void Normalize_lowercases_and_drops_the_plus_tag_of_the_local_part(string address, string expected)
    {
        Assert.Equal(expected, AddressEquivalence.Normalize(address));
    }

    [Fact]
    public void Deduplicate_keeps_the_first_address_and_name_of_each_person()
    {
        IReadOnlyList<EmailAddress> result = AddressEquivalence.Deduplicate(
        [
            A("Bob@example.net", "Bob"),
            A("carol@example.net"),
            A("bob+work@example.net", "Robert"),
            A("BOB@EXAMPLE.NET"),
            A("carol@example.net", "Carol"),
        ]);

        Assert.Equal([A("Bob@example.net", "Bob"), A("carol@example.net")], result);
    }

    [Fact]
    public void Me_includes_every_identity_of_every_account_by_equivalence()
    {
        MyAddresses me = Me;

        Assert.True(me.IsMe("me@example.com"));
        Assert.True(me.IsMe("ME+list@Example.com"));
        Assert.True(me.IsMe("sales@example.com"));
        Assert.True(me.IsMe(A("me@example.org")));
        Assert.False(me.IsMe("alice@example.net"));
        Assert.False(MyAddresses.None.IsMe("me@example.com"));
    }
}
