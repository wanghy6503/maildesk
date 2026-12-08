using System.Globalization;
using System.Security.Cryptography;
using MailDesk.Core.Contacts;
using MailDesk.Infrastructure.Contacts.CardDav;
using MailDesk.Infrastructure.Contacts.VCard;
using MailDesk.Infrastructure.Dav;
using MailDesk.Integration.Tests.Dav;
using MailDesk.ProtocolTesting.Dav;

namespace MailDesk.Integration.Tests.Contacts;

/// <summary>
/// vCard 引擎產生的三種卡片送到 Radicale 都被接受，讀回時欄位不變：顯示名稱空白而以結構化姓名填入的卡片、
/// 3.0 沒有年份的生日（Apple 的 <c>X-APPLE-OMIT-YEAR</c>），以及兩種形式的群組卡片（Radicale 只宣告 3.0，<c>KIND</c> 放在 3.0 的卡片中）。
/// </summary>
[Collection(RadicaleCollectionDefinition.Name)]
public sealed class RadicaleCardAcceptanceTests(RadicaleFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    private RadicaleServer Server => fixture.Server;

    [Fact]
    public async Task A_card_whose_display_name_was_filled_from_the_structured_name_is_accepted()
    {
        var card = new ContactCard { Name = new ContactName { Given = "Mei", Family = "Lin" }, Emails = [new ContactEmail("mei@example.com")] };
        ContactCard filled = card with { DisplayName = card.ResolveDisplayName(CultureInfo.InvariantCulture) };

        ContactCard readBack = await RoundTripAsync(VCardContacts.Create(filled, VCardVersion.Version30, RandomNumberGenerator.Fill));

        Assert.Equal("Mei Lin", readBack.DisplayName);
        Assert.Equal(filled.Normalize(), readBack);
    }

    [Fact]
    public async Task A_birthday_without_a_year_in_vcard_3_is_accepted_and_read_back_without_a_year()
    {
        var card = new ContactCard { DisplayName = "Leap", Birthday = new ContactBirthday(null, 2, 29) };

        ContactCard readBack = await RoundTripAsync(VCardContacts.Create(card, VCardVersion.Version30, RandomNumberGenerator.Fill));

        Assert.Equal(new ContactBirthday(null, 2, 29), readBack.Birthday);
    }

    [Theory]
    [InlineData(VCardGroupForm.Kind)]
    [InlineData(VCardGroupForm.AddressBookServer)]
    public async Task Group_cards_of_both_forms_are_accepted_and_read_back_as_groups(VCardGroupForm form)
    {
        VCardDocument group = VCardGroups.Create("Team", ["11111111-1111-4111-8111-111111111111"], form, VCardVersion.Version30, RandomNumberGenerator.Fill);

        (VCardContact read, _) = await PutAndReadAsync(group);

        Assert.Equal(form, read.GroupForm);
        Assert.Equal("Team", read.Card.DisplayName);
        Assert.Equal(["11111111-1111-4111-8111-111111111111"], read.MemberUids);
    }

    private async Task<ContactCard> RoundTripAsync(VCardDocument document) => (await PutAndReadAsync(document)).Read.Card;

    private async Task<(VCardContact Read, string Content)> PutAndReadAsync(VCardDocument document)
    {
        DavTestAccount account = Server.CreateAccount();
        Uri book = await Server.CreateAddressBookAsync(account, "contacts", "Contacts", null, _cancellationToken);
        using CardDavClient client = new CardDavService(DavTestSupport.Connector()).Open(Server.BaseUri, account.Basic(), Server.Trusted());

        DavResourceResult created = await client.CreateAsync(book, CardDavClient.NewResourceName(), document.ToText(), _cancellationToken);
        DavResourceResult read = await client.GetAsync(created.Href, _cancellationToken);

        Assert.Equal(DavResourceOutcome.Succeeded, created.Outcome);
        Assert.Equal(DavResourceOutcome.Succeeded, read.Outcome);
        VCardDocument parsed = VCardDocument.Parse(read.Content!).Document!;
        return (VCardContacts.Read(parsed), read.Content!);
    }
}
