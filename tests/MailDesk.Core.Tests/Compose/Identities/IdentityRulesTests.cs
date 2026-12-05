using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Tests.Compose.Identities;

public sealed class IdentityRulesTests
{
    private static readonly AccountId Account = new(1);
    private static readonly SendingIdentity AccountIdentity = new(new IdentityId(1), Account, "me@example.com", "Me", null, null, true, 0, 1);
    private static readonly SendingIdentity Alias = new(new IdentityId(2), Account, "sales@example.com", "Sales", "replies@example.com", new SignatureId(9), false, 1, 3);
    private static readonly SendingIdentity[] Existing = [AccountIdentity, Alias];

    private static IdentityEdit Edit(string address, string name = "", string? replyTo = null, SignatureId? signature = null) => new(address, name, replyTo, signature);

    [Fact]
    public void Normalizing_trims_the_fields_and_treats_a_blank_reply_address_as_none()
    {
        IdentityEdit normalized = IdentityRules.Normalize(Edit("  new@example.com ", "  New  ", "   "));

        Assert.Equal(Edit("new@example.com", "New"), normalized);
    }

    [Fact]
    public void A_new_alias_with_a_valid_unique_address_can_be_saved()
    {
        Assert.Equal(IdentityChangeStatus.Saved, IdentityRules.Validate(Edit("support@example.com", replyTo: "help@example.com"), Existing, current: null));
    }

    [Theory]
    [InlineData("not an address")]
    [InlineData("")]
    [InlineData("missing-domain@")]
    public void An_invalid_address_is_rejected(string address)
    {
        Assert.Equal(IdentityChangeStatus.InvalidAddress, IdentityRules.Validate(Edit(address), Existing, current: null));
    }

    [Theory]
    [InlineData("SALES@example.com")]
    [InlineData("me@EXAMPLE.com")]
    public void An_address_already_used_in_the_account_is_rejected_regardless_of_case(string address)
    {
        Assert.Equal(IdentityChangeStatus.DuplicateAddress, IdentityRules.Validate(Edit(address), Existing, current: null));
    }

    [Fact]
    public void An_identity_keeping_its_own_address_is_not_a_duplicate()
    {
        Assert.Equal(IdentityChangeStatus.Saved, IdentityRules.Validate(Edit("Sales@Example.com", "Renamed"), Existing, Alias));
    }

    [Fact]
    public void The_address_of_the_account_identity_cannot_change()
    {
        Assert.Equal(IdentityChangeStatus.AccountAddressLocked, IdentityRules.Validate(Edit("other@example.com"), Existing, AccountIdentity));
        Assert.Equal(IdentityChangeStatus.Saved, IdentityRules.Validate(Edit("ME@example.com", "Renamed", "r@example.com", new SignatureId(4)), Existing, AccountIdentity));
    }

    [Fact]
    public void An_invalid_reply_address_is_rejected()
    {
        Assert.Equal(IdentityChangeStatus.InvalidReplyTo, IdentityRules.Validate(Edit("support@example.com", replyTo: "nope"), Existing, current: null));
    }

    [Theory]
    [InlineData("sales@example.com", "Sales", "replies@example.com", false)]
    [InlineData("sales2@example.com", "Sales", "replies@example.com", true)]
    [InlineData("sales@example.com", "Sales team", "replies@example.com", true)]
    [InlineData("sales@example.com", "Sales", null, true)]
    public void The_version_changes_with_the_address_name_or_reply_address_but_not_the_signature(string address, string name, string? replyTo, bool expected)
    {
        Assert.Equal(expected, IdentityRules.ChangesVersion(Alias, Edit(address, name, replyTo, new SignatureId(77))));
    }

    [Theory]
    [InlineData("SALES@example.com", false)]
    [InlineData("sales+news@example.com", false)]
    [InlineData("sales2@example.com", true)]
    public void My_addresses_change_only_when_the_equivalent_form_of_the_address_changes(string address, bool expected)
    {
        Assert.Equal(expected, IdentityRules.ChangesMyAddresses(Alias, Edit(address)));
    }
}
