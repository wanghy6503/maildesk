using MailDesk.Core.Contacts;

namespace MailDesk.Core.Tests.Contacts;

/// <summary>手動聯絡人的欄位：保存的形式、能不能保存的檢查，以及清單的搜尋比對。</summary>
public sealed class ContactValidationTests
{
    private static readonly ContactFields Valid = new()
    {
        DisplayName = "Ming Wang",
        EmailAddresses = ["ming@example.com", "wang@example.org"],
    };

    [Fact]
    public void Normalizing_trims_every_value_drops_blank_entries_and_unifies_line_breaks()
    {
        ContactFields fields = new()
        {
            DisplayName = "  王小明 ",
            EmailAddresses = [" ming@example.com ", "  ", ""],
            PhoneNumbers = ["", " 02-1234 5678 "],
            Company = " Contoso ",
            JobTitle = " Engineer ",
            Note = "  first\r\nsecond\rthird  ",
        };

        ContactFields normalized = fields.Normalize();

        Assert.Equal(
            new ContactFields
            {
                DisplayName = "王小明",
                EmailAddresses = ["ming@example.com"],
                PhoneNumbers = ["02-1234 5678"],
                Company = "Contoso",
                JobTitle = "Engineer",
                Note = "first\nsecond\nthird",
            },
            normalized);
    }

    [Fact]
    public void Fields_are_equal_only_when_every_value_and_the_order_of_the_lists_match()
    {
        Assert.Equal(Valid, Valid with { EmailAddresses = ["ming@example.com", "wang@example.org"] });
        Assert.NotEqual(Valid, Valid with { EmailAddresses = ["wang@example.org", "ming@example.com"] });
        Assert.NotEqual(Valid, Valid with { PhoneNumbers = ["1"] });
    }

    [Fact]
    public void A_contact_with_valid_distinct_addresses_can_be_saved() => Assert.Empty(ContactValidation.Validate(Valid));

    [Fact]
    public void A_contact_needs_at_least_one_address()
    {
        Assert.Equal([new ContactProblem(ContactProblemKind.NoAddress)], ContactValidation.Validate(Valid with { EmailAddresses = [" ", ""] }));
    }

    [Fact]
    public void Malformed_and_repeated_addresses_are_reported_in_order_once_each()
    {
        IReadOnlyList<ContactProblem> problems = ContactValidation.Validate(Valid with
        {
            EmailAddresses = ["ming@example.com", "not an address", "MING@example.com", "ming@EXAMPLE.com", "@example.org"],
        });

        Assert.Equal(
            [
                new ContactProblem(ContactProblemKind.InvalidAddress, "not an address"),
                new ContactProblem(ContactProblemKind.DuplicateAddress, "MING@example.com"),
                new ContactProblem(ContactProblemKind.InvalidAddress, "@example.org"),
            ],
            problems);
    }

    [Theory]
    [InlineData("wang", true)]
    [InlineData("WANG", true)]
    [InlineData("ＷＡＮＧ", true)]
    [InlineData("ample.or", true)]
    [InlineData("小明", true)]
    [InlineData("  ", true)]
    [InlineData("chen", false)]
    public void Searching_finds_a_substring_of_the_name_or_any_address_after_nfkc_without_case(string query, bool expected)
    {
        var contact = new ContactSummary(ContactKey.Manual(new ContactId(1)), "王小明 Wang", ["ming@example.com", "boss@example.org"], IsHidden: false);

        Assert.Equal(expected, ContactValidation.Matches(contact, query));
    }

    [Fact]
    public void A_fullwidth_name_is_found_by_halfwidth_text()
    {
        var contact = new ContactSummary(ContactKey.Harvested("amy@example.com"), "ＡＭＹ　Ｃｈｅｎ", ["amy@example.com"], IsHidden: false);

        Assert.True(ContactValidation.Matches(contact, "amy chen"));
    }

    [Fact]
    public void A_harvested_key_is_the_lowercase_address_and_a_blank_one_is_rejected()
    {
        ContactKey key = ContactKey.Harvested("  Amy@Example.COM ");

        Assert.Equal("amy@example.com", key.Address);
        Assert.False(key.IsManual);
        Assert.Equal(ContactKey.Harvested("amy@example.com"), key);
        Assert.Throws<ArgumentException>(() => ContactKey.Harvested("  "));
    }

    [Fact]
    public void A_summary_without_a_name_is_titled_by_its_primary_address()
    {
        Assert.Equal("ming@example.com", new ContactSummary(ContactKey.Manual(new ContactId(1)), " ", ["ming@example.com"], false).Title);
        Assert.Equal("Ming", new ContactSummary(ContactKey.Manual(new ContactId(1)), "Ming", ["ming@example.com"], false).Title);
    }
}
