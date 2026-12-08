using MailDesk.Core.Contacts;
using MailDesk.Infrastructure.Contacts.VCard;
using static MailDesk.Infrastructure.Tests.Contacts.VCard.VCardSamples;

namespace MailDesk.Infrastructure.Tests.Contacts.VCard;

/// <summary>
/// 聯絡人欄位與 vCard 的對應：讀出每個欄位；寫回時每一種欄位的新增、修改、刪除只改動對應的屬性，其他行不變；
/// 新卡片的產生與讀回。
/// </summary>
public sealed class VCardContactsTests
{
    private static readonly ContactCard AppleCard = new()
    {
        DisplayName = "王小明",
        Name = new ContactName { Family = "王", Given = "小明" },
        Nickname = "阿明",
        Emails = [new("ming@example.com", ContactEmailKind.Work), new("wang@example.org", ContactEmailKind.Home)],
        Phones = [new("+886 912 345 678", ContactPhoneKind.Mobile), new("02-2345-6789", ContactPhoneKind.Work)],
        Addresses =
        [
            new ContactPostalAddress { Street = "信義路一段 1 號\n5 樓", City = "台北市", PostalCode = "100", Country = "台灣", Kind = ContactAddressKind.Home },
            new ContactPostalAddress { Street = "1 Main St", City = "Springfield", Region = "IL", PostalCode = "62701", Country = "USA", Kind = ContactAddressKind.Work },
        ],
        Urls = ["https://example.com/ming"],
        Organization = "範例公司",
        Department = "研發部",
        JobTitle = "資深工程師",
        Birthday = new ContactBirthday(1985, 4, 12),
        Note = "第一行\n第二行，含逗號, 與分號;",
        HasPhoto = true,
    };

    private static readonly ContactCard ModernCard = new()
    {
        DisplayName = "Amy Chen",
        Name = new ContactName { Family = "Chen", Given = "Amy", Middle = "Lee", Prefix = "Dr.", Suffix = "PhD" },
        Emails = [new("amy.chen@example.net", ContactEmailKind.Home), new("amy@example.com", ContactEmailKind.Work)],
        Phones = [new("+1-202-555-0100", ContactPhoneKind.Mobile), new("+1-202-555-0199", ContactPhoneKind.Fax)],
        Addresses = [new ContactPostalAddress { Street = "1 Main St", City = "Springfield", Region = "IL", PostalCode = "62701", Country = "USA", Kind = ContactAddressKind.Work }],
        Urls = ["https://example.org/amy"],
        Organization = "Contoso",
        Department = "Sales",
        JobTitle = "Manager",
        Birthday = new ContactBirthday(null, 2, 29),
        Note = "Likes, a lot",
        HasPhoto = true,
    };

    /// <summary>Apple 的 3.0 卡片上的每一種變更：說明、變更、刪除的行、新增的行。</summary>
    public static TheoryData<string, Func<ContactCard, ContactCard>, string[], string[]> AppleChanges => new()
    {
        { "display name changed", card => card with { DisplayName = "王大明" }, ["FN:王小明"], ["FN:王大明"] },
        { "display name cleared keeps an empty FN", card => card with { DisplayName = string.Empty }, ["FN:王小明"], ["FN:"] },
        { "given name changed", card => card with { Name = card.Name with { Given = "大明" } }, ["N:王;小明;;;"], ["N:王;大明;;;"] },
        { "structured name cleared keeps N in 3.0", card => card with { Name = ContactName.Empty }, ["N:王;小明;;;"], ["N:;;;;"] },
        { "nickname removed", card => card with { Nickname = string.Empty }, ["NICKNAME:阿明"], [] },
        {
            "grouped email changed keeps its parameters",
            card => card with { Emails = [new("ming@example.net", ContactEmailKind.Work), card.Emails[1]] },
            ["item1.EMAIL;type=INTERNET;type=WORK;type=pref:ming@example.com"],
            ["item1.EMAIL;type=INTERNET;type=WORK;type=pref:ming@example.net"]
        },
        {
            "home email becomes work",
            card => card with { Emails = [card.Emails[0], card.Emails[1] with { Kind = ContactEmailKind.Work }] },
            ["EMAIL;type=INTERNET;type=HOME:wang@example.org"],
            ["EMAIL;TYPE=INTERNET,WORK:wang@example.org"]
        },
        {
            "grouped email removed with its label",
            card => card with { Emails = [card.Emails[1]] },
            ["item1.EMAIL;type=INTERNET;type=WORK;type=pref:ming@example.com", "item1.X-ABLabel:_$!<Work>!$_"],
            []
        },
        {
            "email added",
            card => card with { Emails = [.. card.Emails, new("new@example.net")] },
            [],
            ["EMAIL;TYPE=INTERNET:new@example.net"]
        },
        {
            "primary email swapped moves the preference mark",
            card => card with { Emails = [card.Emails[1], card.Emails[0]] },
            ["item1.EMAIL;type=INTERNET;type=WORK;type=pref:ming@example.com", "EMAIL;type=INTERNET;type=HOME:wang@example.org"],
            ["EMAIL;TYPE=INTERNET,HOME,PREF:wang@example.org", "item1.EMAIL;TYPE=INTERNET,WORK:ming@example.com"]
        },
        {
            "phone with an unknown parameter changed keeps the parameter",
            card => card with { Phones = [card.Phones[0], new("02-2345-0000", ContactPhoneKind.Work)] },
            ["TEL;type=WORK;type=VOICE;X-CUSTOM=keep:02-2345-6789"],
            ["TEL;type=WORK;type=VOICE;X-CUSTOM=keep:02-2345-0000"]
        },
        {
            "mobile phone becomes home",
            card => card with { Phones = [card.Phones[0] with { Kind = ContactPhoneKind.Home }, card.Phones[1]] },
            ["TEL;type=CELL;type=VOICE;type=pref:+886 912 345 678"],
            ["TEL;TYPE=VOICE,pref,HOME:+886 912 345 678"]
        },
        { "phone removed", card => card with { Phones = [card.Phones[1]] }, ["TEL;type=CELL;type=VOICE;type=pref:+886 912 345 678"], [] },
        { "phone added", card => card with { Phones = [.. card.Phones, new("02-8765-4321", ContactPhoneKind.Fax)] }, [], ["TEL;TYPE=FAX:02-8765-4321"] },
        {
            "grouped address removed with its label",
            card => card with { Addresses = [card.Addresses[0]] },
            ["item3.ADR;type=WORK:;;1 Main St;Springfield;IL;62701;USA", "item3.X-ABLabel:辦公室"],
            []
        },
        {
            "address city changed keeps the other parts and its companion",
            card => card with { Addresses = [card.Addresses[0] with { City = "新北市" }, card.Addresses[1]] },
            ["item2.ADR;type=HOME;type=pref:;;信義路一段 1 號\\n5 樓;台北市;;100;台灣"],
            ["item2.ADR;type=HOME;type=pref:;;信義路一段 1 號\\n5 樓;新北市;;100;台灣"]
        },
        {
            "address added",
            card => card with { Addresses = [.. card.Addresses, new ContactPostalAddress { Street = "2 Side Rd", City = "Springfield" }] },
            [],
            ["ADR:;;2 Side Rd;Springfield;;;"]
        },
        {
            "grouped url changed",
            card => card with { Urls = ["https://example.com/wang"] },
            ["item4.URL;type=pref:https://example.com/ming"],
            ["item4.URL;type=pref:https://example.com/wang"]
        },
        {
            "grouped url removed with its label",
            card => card with { Urls = [] },
            ["item4.URL;type=pref:https://example.com/ming", "item4.X-ABLabel:_$!<HomePage>!$_"],
            []
        },
        { "url added", card => card with { Urls = [.. card.Urls, "https://example.org/a,b;c"] }, [], ["URL:https://example.org/a,b;c"] },
        { "company changed", card => card with { Organization = "新公司" }, ["ORG:範例公司;研發部"], ["ORG:新公司;研發部"] },
        { "department removed", card => card with { Department = string.Empty }, ["ORG:範例公司;研發部"], ["ORG:範例公司;"] },
        { "company and department removed", card => card with { Organization = string.Empty, Department = string.Empty }, ["ORG:範例公司;研發部"], [] },
        { "job title changed", card => card with { JobTitle = "經理" }, ["TITLE:資深工程師"], ["TITLE:經理"] },
        { "job title removed", card => card with { JobTitle = string.Empty }, ["TITLE:資深工程師"], [] },
        { "birthday changed", card => card with { Birthday = new ContactBirthday(1990, 1, 2) }, ["BDAY;value=date:1985-04-12"], ["BDAY:1990-01-02"] },
        {
            "birthday without a year uses the apple form in 3.0",
            card => card with { Birthday = new ContactBirthday(null, 4, 12) },
            ["BDAY;value=date:1985-04-12"],
            ["BDAY;X-APPLE-OMIT-YEAR=1604:1604-04-12"]
        },
        { "birthday removed", card => card with { Birthday = null }, ["BDAY;value=date:1985-04-12"], [] },
        {
            "note changed",
            card => card with { Note = "新的備註\n第二行; 含分號" },
            ["NOTE:第一行\\n第二行，含逗號\\, 與分號\\;"],
            ["NOTE:新的備註\\n第二行\\; 含分號"]
        },
        { "note removed", card => card with { Note = string.Empty }, ["NOTE:第一行\\n第二行，含逗號\\, 與分號\\;"], [] },
        {
            "photo removed",
            card => card with { HasPhoto = false },
            ["PHOTO;ENCODING=b;TYPE=JPEG:/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0aHBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPC4zNDL/"],
            []
        },
        {
            "several fields at once",
            card => card with { JobTitle = "經理", Nickname = "小明", Phones = [card.Phones[1]] },
            ["NICKNAME:阿明", "TITLE:資深工程師", "TEL;type=CELL;type=VOICE;type=pref:+886 912 345 678"],
            ["NICKNAME:小明", "TITLE:經理"]
        },
    };

    /// <summary>4.0 卡片上與 3.0 寫法不同的變更。</summary>
    public static TheoryData<string, Func<ContactCard, ContactCard>, string[], string[]> ModernChanges => new()
    {
        { "structured name cleared removes N in 4.0", card => card with { Name = ContactName.Empty }, ["N:Chen;Amy;Lee;Dr.;PhD"], [] },
        { "suffix removed", card => card with { Name = card.Name with { Suffix = string.Empty } }, ["N:Chen;Amy;Lee;Dr.;PhD"], ["N:Chen;Amy;Lee;Dr.;"] },
        { "nickname added", card => card with { Nickname = "Ames" }, [], ["NICKNAME:Ames"] },
        {
            "primary email swapped moves the preference parameter",
            card => card with { Emails = [card.Emails[1], card.Emails[0]] },
            ["EMAIL;TYPE=work:amy@example.com", "EMAIL;TYPE=home;PREF=1:amy.chen@example.net"],
            ["EMAIL;TYPE=work;PREF=1:amy@example.com", "EMAIL;TYPE=home:amy.chen@example.net"]
        },
        { "email added", card => card with { Emails = [.. card.Emails, new("x@example.org", ContactEmailKind.Home)] }, [], ["EMAIL;TYPE=home:x@example.org"] },
        {
            "phone given as a tel uri changed becomes text",
            card => card with { Phones = [new("+1 202 555 0101", ContactPhoneKind.Mobile), card.Phones[1]] },
            ["TEL;VALUE=uri;TYPE=\"voice,cell\":tel:+1-202-555-0100"],
            ["TEL;TYPE=\"voice,cell\":+1 202 555 0101"]
        },
        {
            "fax becomes pager",
            card => card with { Phones = [card.Phones[0], card.Phones[1] with { Kind = ContactPhoneKind.Pager }] },
            ["TEL;TYPE=fax:+1-202-555-0199"],
            ["TEL;TYPE=pager:+1-202-555-0199"]
        },
        {
            "address changed drops its label",
            card => card with { Addresses = [card.Addresses[0] with { Street = "2 Main St" }] },
            ["ADR;TYPE=work;LABEL=\"1 Main St\\nSpringfield\":;;1 Main St;Springfield;IL;62701;USA"],
            ["ADR;TYPE=work:;;2 Main St;Springfield;IL;62701;USA"]
        },
        {
            "address kind changed keeps the label",
            card => card with { Addresses = [card.Addresses[0] with { Kind = ContactAddressKind.Home }] },
            ["ADR;TYPE=work;LABEL=\"1 Main St\\nSpringfield\":;;1 Main St;Springfield;IL;62701;USA"],
            ["ADR;TYPE=home;LABEL=\"1 Main St\\nSpringfield\":;;1 Main St;Springfield;IL;62701;USA"]
        },
        { "department changed keeps the third unit", card => card with { Department = "Marketing" }, ["ORG:Contoso;Sales;West"], ["ORG:Contoso;Marketing;West"] },
        {
            "company and department cleared keep the third unit",
            card => card with { Organization = string.Empty, Department = string.Empty },
            ["ORG:Contoso;Sales;West"],
            ["ORG:;;West"]
        },
        { "birthday with a year", card => card with { Birthday = new ContactBirthday(1990, 1, 2) }, ["BDAY:--0229"], ["BDAY:19900102"] },
        { "birthday without a year", card => card with { Birthday = new ContactBirthday(null, 4, 12) }, ["BDAY:--0229"], ["BDAY:--0412"] },
        { "photo given as a url removed", card => card with { HasPhoto = false }, ["PHOTO:https://example.com/amy.jpg"], [] },
    };

    /// <summary>只有必要屬性的卡片上新增每一種欄位：卡片版本、說明、變更、新增的行。</summary>
    public static TheoryData<string, string, Func<ContactCard, ContactCard>, string[]> MinimalAdditions => new()
    {
        { "4.0", "structured name added", card => card with { Name = new ContactName { Family = "Smith", Given = "Bob" } }, ["N:Smith;Bob;;;"] },
        { "4.0", "nickname added", card => card with { Nickname = "Bobby" }, ["NICKNAME:Bobby"] },
        { "4.0", "email added", card => card with { Emails = [new("bob@example.com", ContactEmailKind.Work)] }, ["EMAIL;TYPE=work:bob@example.com"] },
        { "4.0", "phone added", card => card with { Phones = [new("02-1234-5678", ContactPhoneKind.Mobile)] }, ["TEL;TYPE=cell:02-1234-5678"] },
        { "4.0", "address added", card => card with { Addresses = [new ContactPostalAddress { City = "台北市", Kind = ContactAddressKind.Home }] }, ["ADR;TYPE=home:;;;台北市;;;"] },
        { "4.0", "url added", card => card with { Urls = ["https://example.com/bob"] }, ["URL:https://example.com/bob"] },
        { "4.0", "company only added", card => card with { Organization = "Contoso" }, ["ORG:Contoso"] },
        { "4.0", "department only added", card => card with { Department = "Sales" }, ["ORG:;Sales"] },
        { "4.0", "job title added", card => card with { JobTitle = "Lead" }, ["TITLE:Lead"] },
        { "4.0", "birthday with a year added", card => card with { Birthday = new ContactBirthday(1990, 1, 2) }, ["BDAY:19900102"] },
        { "4.0", "birthday without a year added", card => card with { Birthday = new ContactBirthday(null, 4, 12) }, ["BDAY:--0412"] },
        { "4.0", "note added", card => card with { Note = "Hello\nWorld" }, ["NOTE:Hello\\nWorld"] },
        { "3.0", "structured name added", card => card with { Name = new ContactName { Family = "Smith", Given = "Bob" } }, ["N:Smith;Bob;;;"] },
        { "3.0", "email added", card => card with { Emails = [new("bob@example.com")] }, ["EMAIL;TYPE=INTERNET:bob@example.com"] },
        { "3.0", "phone added", card => card with { Phones = [new("02-1234-5678", ContactPhoneKind.Pager)] }, ["TEL;TYPE=PAGER:02-1234-5678"] },
        { "3.0", "birthday with a year added", card => card with { Birthday = new ContactBirthday(1990, 1, 2) }, ["BDAY:1990-01-02"] },
        { "3.0", "birthday without a year added", card => card with { Birthday = new ContactBirthday(null, 2, 29) }, ["BDAY;X-APPLE-OMIT-YEAR=1604:1604-02-29"] },
    };

    [Theory]
    [MemberData(nameof(MinimalAdditions))]
    public void Adding_a_field_to_a_card_without_it_adds_one_line(string version, string change, Func<ContactCard, ContactCard> edit, string[] added)
    {
        AssertWriteBack(Parse(Minimal40.Replace("VERSION:4.0", "VERSION:" + version, StringComparison.Ordinal)), edit, [], added, change);
    }

    [Fact]
    public void An_apple_card_gives_every_field_its_uid_and_no_group()
    {
        VCardContact contact = VCardContacts.Read(Parse(Apple30));

        Assert.Equal(AppleCard, contact.Card);
        Assert.Equal("4A1F3F56-0C3B-4C6F-9C45-1D2E3F4A5B6C", contact.Uid);
        Assert.False(contact.IsGroup);
        Assert.Null(contact.GroupForm);
        Assert.Empty(contact.MemberUids);
    }

    [Fact]
    public void A_version_4_card_orders_emails_by_preference_and_reads_tel_uris_and_a_uid_urn()
    {
        VCardContact contact = VCardContacts.Read(Parse(Modern40));

        Assert.Equal(ModernCard, contact.Card);
        Assert.Equal("5b9c3e9a-1d2e-4f3a-8b4c-6d7e8f9a0b1c", contact.Uid);
    }

    [Fact]
    public void A_version_2_1_card_is_read_with_its_quoted_printable_values()
    {
        string name = QuotedPrintable(Big5.GetBytes("陳;大文"));
        string vcard = $"BEGIN:VCARD\r\nVERSION:2.1\r\nN;CHARSET=BIG5;ENCODING=QUOTED-PRINTABLE:{name}\r\nFN:Chan\\Tai\r\nEMAIL;INTERNET;HOME:chan@example.com\r\nTEL;CELL:0912345678\r\nEND:VCARD\r\n";

        VCardDocument document = Parse(System.Text.Encoding.ASCII.GetBytes(vcard), Big5);
        ContactCard card = VCardContacts.Read(document).Card;

        Assert.Equal(new ContactName { Family = "陳", Given = "大文" }, card.Name);
        Assert.Equal("Chan\\Tai", card.DisplayName);
        Assert.Equal([new ContactEmail("chan@example.com", ContactEmailKind.Home)], card.Emails);
        Assert.Equal([new ContactPhone("0912345678", ContactPhoneKind.Mobile)], card.Phones);
        Assert.Throws<NotSupportedException>(() => VCardContacts.Apply(document, card, card with { Note = "x" }));
    }

    [Theory]
    [InlineData("TEL;TYPE=CELL:1", ContactPhoneKind.Mobile)]
    [InlineData("TEL;type=IPHONE;type=CELL:1", ContactPhoneKind.Mobile)]
    [InlineData("TEL;TYPE=WORK,FAX:1", ContactPhoneKind.Fax)]
    [InlineData("TEL;TYPE=\"home,fax\":1", ContactPhoneKind.Fax)]
    [InlineData("TEL;TYPE=CELL,WORK:1", ContactPhoneKind.Mobile)]
    [InlineData("TEL;TYPE=PAGER:1", ContactPhoneKind.Pager)]
    [InlineData("TEL;TYPE=WORK,VOICE:1", ContactPhoneKind.Work)]
    [InlineData("TEL;TYPE=HOME:1", ContactPhoneKind.Home)]
    [InlineData("TEL;TYPE=MAIN:1", ContactPhoneKind.Other)]
    [InlineData("TEL:1", ContactPhoneKind.Other)]
    public void Phone_kinds_come_from_the_types(string line, ContactPhoneKind expected)
    {
        ContactCard card = VCardContacts.Read(Parse($"BEGIN:VCARD\r\nVERSION:3.0\r\nFN:A\r\n{line}\r\nEND:VCARD\r\n")).Card;

        Assert.Equal(expected, Assert.Single(card.Phones).Kind);
    }

    [Theory]
    [InlineData("BDAY:19850412", 1985, 4, 12)]
    [InlineData("BDAY:1985-04-12", 1985, 4, 12)]
    [InlineData("BDAY;VALUE=date-time:1985-04-12T10:00:00Z", 1985, 4, 12)]
    [InlineData("BDAY:19850412T100000", 1985, 4, 12)]
    [InlineData("BDAY:--0412", null, 4, 12)]
    [InlineData("BDAY:--04-12", null, 4, 12)]
    [InlineData("BDAY;X-APPLE-OMIT-YEAR=1604:1604-04-12", null, 4, 12)]
    [InlineData("BDAY;X-APPLE-OMIT-YEAR=1604:1604-02-29", null, 2, 29)]
    [InlineData("BDAY:1604-04-12", 1604, 4, 12)]
    public void Birthdays_are_read_with_and_without_a_year(string line, int? year, int month, int day)
    {
        ContactCard card = VCardContacts.Read(Parse($"BEGIN:VCARD\r\nVERSION:3.0\r\nFN:A\r\n{line}\r\nEND:VCARD\r\n")).Card;

        Assert.Equal(new ContactBirthday(year, month, day), card.Birthday);
    }

    [Theory]
    [InlineData("BDAY;VALUE=text:circa 1800")]
    [InlineData("BDAY:1985-02-30")]
    [InlineData("BDAY:1985-04")]
    [InlineData("BDAY:---12")]
    public void A_birthday_that_cannot_be_read_is_no_birthday_and_stays_untouched(string line)
    {
        VCardDocument document = Parse($"BEGIN:VCARD\r\nVERSION:3.0\r\nFN:A\r\n{line}\r\nNOTE:x\r\nEND:VCARD\r\n");
        ContactCard card = VCardContacts.Read(document).Card;

        VCardDocument changed = VCardContacts.Apply(document, card, card with { Note = "y" });

        Assert.Null(card.Birthday);
        Assert.Contains(line, Lines(changed));
    }

    [Fact]
    public void Blank_values_map_to_no_item_and_are_kept()
    {
        VCardDocument document = Parse("BEGIN:VCARD\r\nVERSION:3.0\r\nFN:A\r\nEMAIL:\r\nEMAIL;TYPE=WORK: a@example.com \r\nTEL: \r\nADR;TYPE=HOME:PO Box 1;;;;;;\r\nURL:\r\nEND:VCARD\r\n");
        ContactCard card = VCardContacts.Read(document).Card;

        VCardDocument changed = VCardContacts.Apply(document, card, card with { Emails = [new("b@example.com", ContactEmailKind.Work)] });

        Assert.Equal([new ContactEmail("a@example.com", ContactEmailKind.Work)], card.Emails);
        Assert.Empty(card.Phones);
        Assert.Empty(card.Addresses);
        Assert.Empty(card.Urls);
        AssertDiff(document, changed, ["EMAIL;TYPE=WORK: a@example.com "], ["EMAIL;TYPE=WORK:b@example.com"]);
    }

    [Theory]
    [MemberData(nameof(AppleChanges))]
    public void Writing_back_a_change_to_an_apple_card_changes_only_the_matching_lines(string change, Func<ContactCard, ContactCard> edit, string[] removed, string[] added)
    {
        AssertWriteBack(Parse(Apple30), edit, removed, added, change);
    }

    [Theory]
    [MemberData(nameof(ModernChanges))]
    public void Writing_back_a_change_to_a_version_4_card_changes_only_the_matching_lines(string change, Func<ContactCard, ContactCard> edit, string[] removed, string[] added)
    {
        AssertWriteBack(Parse(Modern40), edit, removed, added, change);
    }

    [Fact]
    public void Writing_back_without_changes_returns_the_same_card()
    {
        VCardDocument document = Parse(Apple30);
        ContactCard card = VCardContacts.Read(document).Card;

        Assert.Same(document, VCardContacts.Apply(document, card, card));
        Assert.Same(document, VCardContacts.Apply(document, card, card with { JobTitle = " 資深工程師 ", Emails = [.. card.Emails, new(" ")] }));
        Assert.Equal(Apple30, VCardContacts.Apply(document, card, card).ToText().Replace("\r\n ", string.Empty, StringComparison.Ordinal));
    }

    [Fact]
    public void New_values_are_placed_next_to_the_other_values_of_the_field()
    {
        VCardDocument document = Parse(Apple30);
        ContactCard card = VCardContacts.Read(document).Card;

        string[] appended = Lines(VCardContacts.Apply(document, card, card with { Emails = [.. card.Emails, new("last@example.net")] }));
        string[] prepended = Lines(VCardContacts.Apply(document, card, card with { Phones = [new("0800-000-000"), .. card.Phones] }));

        Assert.Equal("EMAIL;TYPE=INTERNET:last@example.net", appended[Array.IndexOf(appended, "EMAIL;type=INTERNET;type=HOME:wang@example.org") + 1]);
        Assert.Equal("TEL:0800-000-000", prepended[Array.IndexOf(prepended, "TEL;type=CELL;type=VOICE;type=pref:+886 912 345 678") - 1]);
    }

    [Fact]
    public void Removing_a_grouped_value_keeps_a_label_still_used_by_another_property_of_the_group()
    {
        VCardDocument document = Parse("BEGIN:VCARD\r\nVERSION:3.0\r\nFN:A\r\nitem1.EMAIL:a@example.com\r\nitem1.TEL:123\r\nitem1.X-ABLabel:shared\r\nEND:VCARD\r\n");
        ContactCard card = VCardContacts.Read(document).Card;

        VCardDocument changed = VCardContacts.Apply(document, card, card with { Emails = [] });

        Assert.Equal(["FN:A", "item1.TEL:123", "item1.X-ABLabel:shared"], Lines(changed));
    }

    [Fact]
    public void Line_breaks_inside_values_never_break_the_line_structure()
    {
        VCardDocument document = Parse(Minimal40);
        ContactCard card = VCardContacts.Read(document).Card;
        ContactCard after = card with { Urls = ["https://example.com/a\nb"], JobTitle = "Lead\r\nEngineer", Phones = [new("1\n2")] };

        VCardDocument changed = VCardContacts.Apply(document, card, after);

        AssertDiff(document, changed, [], [@"TEL:1\n2", @"URL:https://example.com/a\nb", @"TITLE:Lead\nEngineer"]);
        ContactCard read = VCardContacts.Read(Reparse(changed)).Card;
        Assert.Equal(["https://example.com/a\nb"], read.Urls);
        Assert.Equal([new ContactPhone("1\n2")], read.Phones);

        // 跳脫只能表示 \n，所以單行欄位中的 CRLF 讀回時是 \n
        Assert.Equal("Lead\nEngineer", read.JobTitle);
    }

    [Fact]
    public void A_change_applied_on_a_newer_server_version_takes_each_changed_field_whole_and_keeps_the_other_fields_of_the_server()
    {
        VCardDocument original = Parse(Apple30);
        ContactCard before = VCardContacts.Read(original).Card;
        ContactCard after = before with { JobTitle = "經理", Emails = [before.Emails[0]] };
        VCardDocument server = Parse(Apple30
            .Replace("NOTE:第一行\\n第二行，含逗號\\, 與分號\\;", "NOTE:伺服器的備註", StringComparison.Ordinal)
            .Replace("EMAIL;type=INTERNET;type=HOME:wang@example.org\r\n", "EMAIL;type=INTERNET;type=HOME:wang@example.org\r\nEMAIL:other@example.net\r\n", StringComparison.Ordinal));

        VCardDocument merged = VCardContacts.Apply(server, before, after);

        ContactCard result = VCardContacts.Read(merged).Card;
        Assert.Equal("經理", result.JobTitle);
        Assert.Equal("伺服器的備註", result.Note);
        Assert.Equal([before.Emails[0]], result.Emails);
        AssertDiff(server, merged, ["TITLE:資深工程師", "EMAIL;type=INTERNET;type=HOME:wang@example.org", "EMAIL:other@example.net"], ["TITLE:經理"]);
    }

    [Fact]
    public void A_new_version_3_card_has_a_product_id_a_uid_and_every_field_and_reads_back_the_same()
    {
        ContactCard card = AppleCard with { Birthday = new ContactBirthday(null, 2, 29), HasPhoto = false };

        VCardDocument document = VCardContacts.Create(card, VCardVersion.Version30, FixedRandom);

        Assert.Equal(
            "BEGIN:VCARD\r\n" +
            "VERSION:3.0\r\n" +
            "PRODID:-//MailDesk//Contacts//EN\r\n" +
            $"UID:{FixedUuid}\r\n" +
            "FN:王小明\r\n" +
            "N:王;小明;;;\r\n" +
            "NICKNAME:阿明\r\n" +
            "EMAIL;TYPE=INTERNET,WORK:ming@example.com\r\n" +
            "EMAIL;TYPE=INTERNET,HOME:wang@example.org\r\n" +
            "TEL;TYPE=CELL:+886 912 345 678\r\n" +
            "TEL;TYPE=WORK:02-2345-6789\r\n" +
            "ADR;TYPE=HOME:;;信義路一段 1 號\\n5 樓;台北市;;100;台灣\r\n" +
            "ADR;TYPE=WORK:;;1 Main St;Springfield;IL;62701;USA\r\n" +
            "URL:https://example.com/ming\r\n" +
            "ORG:範例公司;研發部\r\n" +
            "TITLE:資深工程師\r\n" +
            "BDAY;X-APPLE-OMIT-YEAR=1604:1604-02-29\r\n" +
            "NOTE:第一行\\n第二行，含逗號\\, 與分號\\;\r\n" +
            "END:VCARD\r\n",
            document.ToText());
        VCardContact read = VCardContacts.Read(Reparse(document));
        Assert.Equal(card, read.Card);
        Assert.Equal(FixedUuid, read.Uid);
    }

    [Fact]
    public void A_new_version_4_card_uses_lowercase_types_a_uid_urn_and_the_short_birthday()
    {
        ContactCard card = ModernCard with { HasPhoto = false };

        VCardDocument document = VCardContacts.Create(card, VCardVersion.Version40, FixedRandom);

        Assert.Equal(
            "BEGIN:VCARD\r\n" +
            "VERSION:4.0\r\n" +
            "PRODID:-//MailDesk//Contacts//EN\r\n" +
            $"UID:urn:uuid:{FixedUuid}\r\n" +
            "FN:Amy Chen\r\n" +
            "N:Chen;Amy;Lee;Dr.;PhD\r\n" +
            "EMAIL;TYPE=home:amy.chen@example.net\r\n" +
            "EMAIL;TYPE=work:amy@example.com\r\n" +
            "TEL;TYPE=cell:+1-202-555-0100\r\n" +
            "TEL;TYPE=fax:+1-202-555-0199\r\n" +
            "ADR;TYPE=work:;;1 Main St;Springfield;IL;62701;USA\r\n" +
            "URL:https://example.org/amy\r\n" +
            "ORG:Contoso;Sales\r\n" +
            "TITLE:Manager\r\n" +
            "BDAY:--0229\r\n" +
            "NOTE:Likes\\, a lot\r\n" +
            "END:VCARD\r\n",
            document.ToText());
        VCardContact read = VCardContacts.Read(Reparse(document));
        Assert.Equal(card, read.Card);
        Assert.Equal(FixedUuid, read.Uid);
    }

    [Fact]
    public void A_new_card_without_a_name_still_has_fn_and_in_3_0_an_empty_n()
    {
        var card = new ContactCard { Emails = [new("nobody@example.com")], HasPhoto = true };

        string text30 = VCardContacts.Create(card, VCardVersion.Version30, FixedRandom).ToText();
        string text40 = VCardContacts.Create(card, VCardVersion.Version40, FixedRandom).ToText();

        Assert.Contains("\r\nFN:\r\nN:;;;;\r\nEMAIL;TYPE=INTERNET:nobody@example.com\r\nEND:VCARD\r\n", text30, StringComparison.Ordinal);
        Assert.Contains("\r\nFN:\r\nEMAIL:nobody@example.com\r\nEND:VCARD\r\n", text40, StringComparison.Ordinal);
        Assert.Equal(card with { HasPhoto = false }, VCardContacts.Read(Parse(text30)).Card);
    }

    [Fact]
    public void New_cards_get_a_version_4_uuid_from_the_random_source_and_only_3_0_or_4_0()
    {
        string uid = VCardContacts.Read(VCardContacts.Create(ContactCard.Empty, VCardVersion.Version30, buffer => buffer.Fill(0xFF))).Uid!;

        Assert.Equal("ffffffff-ffff-4fff-bfff-ffffffffffff", uid);
        Assert.Throws<ArgumentOutOfRangeException>(() => VCardContacts.Create(ContactCard.Empty, VCardVersion.Version21, FixedRandom));
    }

    private static void AssertWriteBack(VCardDocument document, Func<ContactCard, ContactCard> edit, string[] removed, string[] added, string change)
    {
        ContactCard before = VCardContacts.Read(document).Card;
        ContactCard after = edit(before);

        VCardDocument changed = VCardContacts.Apply(document, before, after);

        (string[] actualRemoved, string[] actualAdded) = Diff(document, changed);
        Assert.True(removed.SequenceEqual(actualRemoved), $"{change}: removed {string.Join(" | ", actualRemoved)}");
        Assert.True(added.SequenceEqual(actualAdded), $"{change}: added {string.Join(" | ", actualAdded)}");
        Assert.Equal(after.Normalize(), VCardContacts.Read(changed).Card);
        Assert.Equal(after.Normalize(), VCardContacts.Read(Reparse(changed)).Card);

        // 沒有改動的行維持原本的相對順序
        string[] kept = [.. Lines(document).Where(line => !removed.Contains(line))];
        Assert.Equal(kept, Lines(changed).Where(line => kept.Contains(line)));
        Assert.Equal("VERSION:" + (document.Version == VCardVersion.Version40 ? "4.0" : "3.0"), changed.ToText().Split("\r\n")[1]);
    }
}
