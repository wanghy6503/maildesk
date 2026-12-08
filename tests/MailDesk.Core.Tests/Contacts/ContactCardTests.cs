using System.Globalization;
using MailDesk.Core.Contacts;

namespace MailDesk.Core.Tests.Contacts;

/// <summary>聯絡人的完整欄位：保存的形式、顯示名稱的推導、變更的欄位與套用、與手動聯絡人欄位的互轉。</summary>
public sealed class ContactCardTests
{
    private static readonly CultureInfo Chinese = CultureInfo.GetCultureInfo("zh-TW");
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");

    /// <summary>每個欄位都有值的聯絡人。</summary>
    private static readonly ContactCard Full = new()
    {
        DisplayName = "王小明",
        Name = new ContactName { Prefix = "Dr.", Given = "小明", Middle = "M", Family = "王", Suffix = "Jr." },
        Nickname = "阿明",
        Emails = [new("ming@example.com", ContactEmailKind.Work), new("wang@example.org", ContactEmailKind.Home)],
        Phones = [new("0912-345-678", ContactPhoneKind.Mobile), new("02-2345-6789", ContactPhoneKind.Work)],
        Addresses = [new ContactPostalAddress { Street = "信義路一段 1 號\n5 樓", City = "台北市", Region = "台灣", PostalCode = "100", Country = "TW", Kind = ContactAddressKind.Home }],
        Urls = ["https://example.com/ming"],
        Organization = "範例公司",
        Department = "研發部",
        JobTitle = "工程師",
        Birthday = new ContactBirthday(1985, 4, 12),
        Note = "第一行\n第二行",
        HasPhoto = true,
    };

    /// <summary>每個欄位都與 <see cref="Full"/> 不同的聯絡人。</summary>
    private static readonly ContactCard Other = new()
    {
        DisplayName = "Amy Chen",
        Name = new ContactName { Given = "Amy", Family = "Chen" },
        Nickname = "A",
        Emails = [new("amy@example.net")],
        Phones = [new("+1 202 555 0100", ContactPhoneKind.Fax)],
        Addresses = [new ContactPostalAddress { Street = "1 Main St", City = "Springfield", Kind = ContactAddressKind.Work }],
        Urls = ["https://example.net/amy", "https://example.org/amy"],
        Organization = "Contoso",
        Department = "Sales",
        JobTitle = "Manager",
        Birthday = new ContactBirthday(null, 2, 29),
        Note = "note",
        HasPhoto = false,
    };

    public static TheoryData<ContactCardFields, Func<ContactCard, ContactCard>> SingleFieldChanges => new()
    {
        { ContactCardFields.DisplayName, card => card with { DisplayName = "王大明" } },
        { ContactCardFields.Name, card => card with { Name = card.Name with { Middle = string.Empty } } },
        { ContactCardFields.Nickname, card => card with { Nickname = string.Empty } },
        { ContactCardFields.Emails, card => card with { Emails = [card.Emails[1], card.Emails[0]] } },
        { ContactCardFields.Emails, card => card with { Emails = [card.Emails[0] with { Kind = ContactEmailKind.Home }, card.Emails[1]] } },
        { ContactCardFields.Phones, card => card with { Phones = [card.Phones[0]] } },
        { ContactCardFields.Addresses, card => card with { Addresses = [card.Addresses[0] with { PostalCode = "110" }] } },
        { ContactCardFields.Urls, card => card with { Urls = [.. card.Urls, "https://example.org/x"] } },
        { ContactCardFields.Organization, card => card with { Organization = "另一家公司" } },
        { ContactCardFields.Department, card => card with { Department = string.Empty } },
        { ContactCardFields.JobTitle, card => card with { JobTitle = "經理" } },
        { ContactCardFields.Birthday, card => card with { Birthday = new ContactBirthday(null, 4, 12) } },
        { ContactCardFields.Birthday, card => card with { Birthday = null } },
        { ContactCardFields.Note, card => card with { Note = "第一行" } },
        { ContactCardFields.Photo, card => card with { HasPhoto = false } },
    };

    public static TheoryData<ContactCardFields> EveryField =>
        new(Enum.GetValues<ContactCardFields>().Where(flag => flag is not ContactCardFields.None and not ContactCardFields.All));

    [Fact]
    public void Normalizing_trims_every_value_drops_blank_entries_and_unifies_line_breaks()
    {
        var card = new ContactCard
        {
            DisplayName = "  王小明 ",
            Name = new ContactName { Given = " 小明 ", Family = "王 " },
            Nickname = " 阿明",
            Emails = [new(" ming@example.com ", ContactEmailKind.Work), new("  "), new(string.Empty)],
            Phones = [new(" "), new(" 02-1234 5678 ", ContactPhoneKind.Home)],
            Addresses =
            [
                new ContactPostalAddress { Street = " 1 Main St\r\nApt 2 ", City = " Springfield ", Kind = ContactAddressKind.Work },
                new ContactPostalAddress { Street = " ", Kind = ContactAddressKind.Home },
            ],
            Urls = [" https://example.com ", ""],
            Organization = " Contoso ",
            Department = " Sales ",
            JobTitle = " Engineer ",
            Note = "  first\r\nsecond\rthird  ",
        };

        Assert.Equal(
            new ContactCard
            {
                DisplayName = "王小明",
                Name = new ContactName { Given = "小明", Family = "王" },
                Nickname = "阿明",
                Emails = [new("ming@example.com", ContactEmailKind.Work)],
                Phones = [new("02-1234 5678", ContactPhoneKind.Home)],
                Addresses = [new ContactPostalAddress { Street = "1 Main St\nApt 2", City = "Springfield", Kind = ContactAddressKind.Work }],
                Urls = ["https://example.com"],
                Organization = "Contoso",
                Department = "Sales",
                JobTitle = "Engineer",
                Note = "first\nsecond\nthird",
            },
            card.Normalize());
    }

    [Fact]
    public void Normalizing_keeps_duplicate_addresses_and_is_idempotent()
    {
        var card = new ContactCard { Emails = [new("a@example.com"), new("A@example.com"), new("a@example.com")] };

        Assert.Equal(card, card.Normalize());
        Assert.Equal(Full.Normalize(), Full.Normalize().Normalize());
    }

    [Theory]
    [InlineData("zh-TW", "王", "小明", "王小明")]
    [InlineData("zh-CN", "王", "小明", "王小明")]
    [InlineData("zh-TW", "Chen", "Amy", "Chen Amy")]
    [InlineData("zh-TW", "王", "", "王")]
    [InlineData("zh-TW", "", "小明", "小明")]
    [InlineData("en-US", "王", "小明", "小明 王")]
    [InlineData("en-US", "Chen", "Amy", "Amy Chen")]
    [InlineData("en-US", "Chen", "", "Chen")]
    [InlineData("", "Gump", "Forrest", "Forrest Gump")]
    public void An_empty_display_name_is_made_of_the_structured_name_in_the_order_of_the_culture(string culture, string family, string given, string expected)
    {
        var card = new ContactCard { Name = new ContactName { Prefix = "Dr.", Given = given, Middle = "M", Family = family, Suffix = "Jr." } };

        Assert.Equal(expected, card.ResolveDisplayName(CultureInfo.GetCultureInfo(culture)));
    }

    [Fact]
    public void Without_a_display_name_or_a_name_the_nickname_the_company_and_the_primary_address_are_used_in_turn()
    {
        var card = new ContactCard
        {
            Name = new ContactName { Prefix = "Dr." },
            Nickname = "阿明",
            Organization = "Contoso",
            Emails = [new("first@example.com"), new("second@example.com")],
        };

        Assert.Equal("阿明", card.ResolveDisplayName(Chinese));
        Assert.Equal("Contoso", (card with { Nickname = " " }).ResolveDisplayName(English));
        Assert.Equal("first@example.com", (card with { Nickname = string.Empty, Organization = string.Empty }).ResolveDisplayName(English));
        Assert.Equal(string.Empty, ContactCard.Empty.ResolveDisplayName(English));
    }

    [Fact]
    public void A_display_name_wins_over_every_other_field()
    {
        Assert.Equal("王小明", Full.ResolveDisplayName(English));
        Assert.Equal("Amy Chen", (Full with { DisplayName = " Amy Chen " }).ResolveDisplayName(Chinese));
    }

    [Theory]
    [MemberData(nameof(SingleFieldChanges))]
    public void Changing_one_field_reports_exactly_that_field(ContactCardFields field, Func<ContactCard, ContactCard> change)
    {
        ContactCard changed = change(Full);

        Assert.Equal(field, Full.ChangedFields(changed));
        Assert.Equal(field, changed.ChangedFields(Full));
        Assert.NotEqual(Full, changed);
    }

    [Fact]
    public void Equal_cards_report_no_change_and_every_field_differs_from_a_completely_different_card()
    {
        ContactCard copy = Full with { Emails = [.. Full.Emails], Urls = [.. Full.Urls] };

        Assert.Equal(ContactCardFields.None, Full.ChangedFields(copy));
        Assert.Equal(Full, copy);
        Assert.Equal(Full.GetHashCode(), copy.GetHashCode());
        Assert.Equal(ContactCardFields.All, Full.ChangedFields(Other));
    }

    [Theory]
    [MemberData(nameof(EveryField))]
    public void Applying_one_field_takes_only_that_value_from_the_source(ContactCardFields field)
    {
        ContactCard applied = Full.With(Other, field);

        Assert.Equal(field, Full.ChangedFields(applied));
        Assert.Equal(ContactCardFields.All & ~field, applied.ChangedFields(Other));
    }

    [Fact]
    public void Applying_the_changed_fields_of_a_local_edit_onto_a_newer_server_version_keeps_both_sides()
    {
        ContactCard local = Full with { JobTitle = "經理", Phones = [Full.Phones[0]] };
        ContactCard server = Full with { Note = "伺服器改了備註", Organization = "新公司" };

        ContactCard merged = server.With(local, Full.ChangedFields(local));

        Assert.Equal(ContactCardFields.JobTitle | ContactCardFields.Phones, Full.ChangedFields(local));
        Assert.Equal(Full with { JobTitle = "經理", Phones = [Full.Phones[0]], Note = "伺服器改了備註", Organization = "新公司" }, merged);
    }

    [Fact]
    public void Applying_no_fields_or_all_fields_gives_this_card_or_the_source()
    {
        Assert.Equal(Full, Full.With(Other, ContactCardFields.None));
        Assert.Equal(Other, Full.With(Other, ContactCardFields.All));
    }

    [Fact]
    public void The_six_fields_of_a_manual_contact_convert_to_a_card_and_back()
    {
        var fields = new ContactFields
        {
            DisplayName = "王小明",
            EmailAddresses = ["ming@example.com", "wang@example.org"],
            PhoneNumbers = ["0912-345-678"],
            Company = "範例公司",
            JobTitle = "工程師",
            Note = "第一行\n第二行",
        };

        ContactCard card = ContactCard.FromFields(fields);

        Assert.Equal(
            new ContactCard
            {
                DisplayName = "王小明",
                Emails = [new("ming@example.com", ContactEmailKind.Other), new("wang@example.org", ContactEmailKind.Other)],
                Phones = [new("0912-345-678", ContactPhoneKind.Other)],
                Organization = "範例公司",
                JobTitle = "工程師",
                Note = "第一行\n第二行",
            },
            card);
        Assert.Equal(fields, card.ToFields());
    }

    [Fact]
    public void Converting_a_full_card_to_manual_contact_fields_drops_the_extra_fields()
    {
        Assert.Equal(
            new ContactFields
            {
                DisplayName = "王小明",
                EmailAddresses = ["ming@example.com", "wang@example.org"],
                PhoneNumbers = ["0912-345-678", "02-2345-6789"],
                Company = "範例公司",
                JobTitle = "工程師",
                Note = "第一行\n第二行",
            },
            Full.ToFields());
    }

    [Theory]
    [InlineData(null, 2, 29, true)]
    [InlineData(2024, 2, 29, true)]
    [InlineData(2023, 2, 29, false)]
    [InlineData(null, 4, 31, false)]
    [InlineData(null, 13, 1, false)]
    [InlineData(null, 0, 1, false)]
    [InlineData(0, 1, 1, false)]
    [InlineData(1985, 12, 31, true)]
    public void A_birthday_must_be_a_date_that_exists(int? year, int month, int day, bool valid)
    {
        Assert.Equal(valid, ContactBirthday.IsValid(year, month, day));
        if (valid)
        {
            Assert.Equal(new ContactBirthday(year, month, day), new ContactBirthday(year, month, day));
        }
        else
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new ContactBirthday(year, month, day));
        }
    }
}
