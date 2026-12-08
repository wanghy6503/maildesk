using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Unicode;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Contacts;

namespace MailDesk.Infrastructure.Tests.Contacts;

/// <summary>vCard 的匯入（以位址合併到既有的手動聯絡人、不建立重複、略過沒有位址的卡片）與匯出（全部或選取、依清單的順序）。</summary>
public sealed class ContactTransferTests : IDisposable
{
    /// <summary>各種系統字碼頁中常見的名稱；測試取第一個能以系統字碼頁寫出、又不是合法 UTF-8 的。</summary>
    private static readonly string[] SampleNames =
    [
        "林美玲", "山田花子", "김민지", "Zoë Brontë", "Žofie Dvořáková", "Жанна Петрова", "Ελένη", "Ayşe Yılmaz", "שרה", "ليلى", "สมศรี", "Nguyễn Thị",
    ];

    private readonly ContactFixture _fixture = new();

    private static CancellationToken Token => ContactFixture.Token;

    private StorageContactBook Book => _fixture.Book;

    [Fact]
    public async Task Importing_creates_contacts_merges_cards_by_address_and_skips_cards_without_an_address()
    {
        Contact amy = await Book.CreateAsync(
            new ContactFields { EmailAddresses = ["amy@example.com"], PhoneNumbers = ["02-1234 5678"], Company = "Old Co" },
            Token);
        int changesBefore = _fixture.Changes;

        ContactImportResult result = await _fixture.ImportAsync(
            "BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Amy Chen\r\nEMAIL:AMY@example.com\r\nEMAIL:amy.chen@example.org\r\nTEL:0212345678\r\nTEL:0912 000 111\r\nORG:New Co\r\nTITLE:Lead\r\nEND:VCARD\r\n" +
            "BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Bob\r\nEMAIL:bob@example.com\r\nEND:VCARD\r\n" +
            "BEGIN:VCARD\r\nVERSION:3.0\r\nFN:No Mail\r\nTEL:123\r\nEMAIL:not-an-address\r\nEND:VCARD\r\n" +
            "BEGIN:VCARD\r\nVERSION:4.0\r\nFN:Bob Again\r\nEMAIL:BOB@example.com\r\nNOTE:second card\r\nEND:VCARD\r\n");

        Assert.Equal(new ContactImportResult(Cards: 4, Created: 1, Updated: 2, Unchanged: 0, Skipped: 1), result);
        Assert.Equal(2, _fixture.ContactCount);
        Assert.Equal(changesBefore + 1, _fixture.Changes);

        ContactFields merged = (await Book.GetDetailsAsync(ContactKey.Manual(amy.Id), Token))!.Contact!.Fields;
        Assert.Equal(
            new ContactFields
            {
                DisplayName = "Amy Chen",
                EmailAddresses = ["amy@example.com", "amy.chen@example.org"],
                PhoneNumbers = ["02-1234 5678", "0912 000 111"],
                Company = "Old Co",
                JobTitle = "Lead",
            },
            merged);
        ContactSummary bob = (await _fixture.ListAsync("bob")).Single();
        Assert.Equal("Bob", bob.Title);
        Assert.Equal("second card", (await Book.GetDetailsAsync(bob.Key, Token))!.Contact!.Fields.Note);
    }

    [Fact]
    public async Task Importing_the_same_file_again_creates_no_duplicates()
    {
        const string Vcard =
            "BEGIN:VCARD\r\nVERSION:3.0\r\nFN:王小明\r\nEMAIL:ming@example.com\r\nTEL:0912345678\r\nEND:VCARD\r\n" +
            "BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Amy\r\nEMAIL:amy@example.com\r\nEND:VCARD\r\n";

        ContactImportResult first = await _fixture.ImportAsync(Vcard);
        int changes = _fixture.Changes;
        ContactImportResult second = await _fixture.ImportAsync(Vcard);

        Assert.Equal(new ContactImportResult(2, 2, 0, 0, 0), first);
        Assert.Equal(new ContactImportResult(2, 0, 0, 2, 0), second);
        Assert.Equal(2, _fixture.ContactCount);
        Assert.Equal(changes, _fixture.Changes);
    }

    [Fact]
    public async Task A_card_with_addresses_of_two_contacts_merges_into_the_first_one_it_names_and_moves_no_address()
    {
        Contact amy = await _fixture.CreateAsync("Amy", "amy@example.com");
        Contact bob = await _fixture.CreateAsync("Bob", "bob@example.com");

        ContactImportResult result = await _fixture.ImportAsync(
            "BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Both\r\nEMAIL:bob@example.com\r\nEMAIL:amy@example.com\r\nEMAIL:new@example.com\r\nEND:VCARD\r\n");

        Assert.Equal(new ContactImportResult(1, 0, 1, 0, 0), result);
        Assert.Equal(["bob@example.com", "new@example.com"], (await Book.GetDetailsAsync(ContactKey.Manual(bob.Id), Token))!.Contact!.Fields.EmailAddresses);
        Assert.Equal(["amy@example.com"], (await Book.GetDetailsAsync(ContactKey.Manual(amy.Id), Token))!.Contact!.Fields.EmailAddresses);
        Assert.Equal("Bob", (await Book.GetDetailsAsync(ContactKey.Manual(bob.Id), Token))!.Contact!.Fields.DisplayName);
    }

    [Fact]
    public async Task Exporting_everything_writes_manual_contacts_and_visible_harvested_addresses_in_list_order()
    {
        (AccountId work, _) = await _fixture.Mail.AccountAsync();
        _fixture.History(work, "bob@example.com", "Bob");
        _fixture.History(work, "carol@example.com", "Carol");
        await Book.HideAsync("carol@example.com", Token);
        var amyFields = new ContactFields
        {
            DisplayName = "Amy Chen",
            EmailAddresses = ["amy@example.com", "amy@example.org"],
            PhoneNumbers = ["+886 2 1234 5678"],
            Company = "Contoso; Asia",
            JobTitle = "Lead",
            Note = "第一行\n第二行",
        };
        Contact amy = await Book.CreateAsync(amyFields, Token);

        ContactExport all = await Book.ExportVCardAsync(null, Token);
        ContactExport selected = await Book.ExportVCardAsync([ContactKey.Harvested("carol@example.com"), ContactKey.Manual(amy.Id), ContactKey.Manual(new ContactId(99))], Token);

        Assert.Equal(2, all.Count);
        Assert.Equal(
            [amyFields, new ContactFields { DisplayName = "Bob", EmailAddresses = ["bob@example.com"] }],
            VCardReader.Read(all.Content, Encoding.UTF8));
        Assert.Equal(2, selected.Count);
        Assert.Equal(["Amy Chen", "Carol"], VCardReader.Read(selected.Content, Encoding.UTF8).Select(card => card.DisplayName));
        Assert.Contains("\r\n", Encoding.UTF8.GetString(all.Content), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_exported_file_imported_into_an_empty_book_gives_the_same_contacts()
    {
        await Book.CreateAsync(new ContactFields { DisplayName = "王小明", EmailAddresses = ["ming@example.com", "wang@example.org"], PhoneNumbers = ["0912-345-678"], Note = "逗號, 分號; 反斜線 \\" }, Token);
        await Book.CreateAsync(new ContactFields { EmailAddresses = ["nobody@example.com"], Company = "Contoso" }, Token);
        ContactExport export = await Book.ExportVCardAsync(null, Token);
        IReadOnlyList<ContactFields> original = await FieldsAsync(_fixture);

        using var other = new ContactFixture();
        ContactImportResult result = await other.Book.ImportVCardAsync(export.Content, Token);

        Assert.Equal(new ContactImportResult(2, 2, 0, 0, 0), result);
        Assert.Equal(original, await FieldsAsync(other));
    }

    /// <summary>
    /// 沒有 BOM 又不是合法 UTF-8 的檔案以 Windows 系統的 ANSI 字碼頁解碼，不跟著介面語言：
    /// 介面換成另一種語言之後，同一台電腦上舊程式寫出的 vCard 仍然不會變成亂碼。
    /// 介面文化刻意選擇 ANSI 字碼頁與系統不同的語言，跟著文化解碼時名稱就不會相同。
    /// </summary>
    [Fact]
    public async Task A_file_that_is_not_utf8_is_read_with_the_system_ansi_code_page_whatever_the_interface_culture()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The system ANSI code page only exists on Windows.");
        int systemCodePage = (int)GetACP();
        Encoding system = CodePagesEncodingProvider.Instance.GetEncoding(systemCodePage == 65001 ? 1252 : systemCodePage)!;
        string? name = SampleNames.FirstOrDefault(candidate =>
            system.GetString(system.GetBytes(candidate)) == candidate && !Utf8.IsValid(system.GetBytes(candidate)));
        if (name is null)
        {
            Assert.Skip("None of the sample names can be written in the system ANSI code page.");
        }

        byte[] content =
        [
            .. Encoding.ASCII.GetBytes("BEGIN:VCARD\r\nVERSION:3.0\r\nFN:"),
            .. system.GetBytes(name),
            .. Encoding.ASCII.GetBytes("\r\nEMAIL:lin@example.com\r\nEND:VCARD\r\n"),
        ];

        CultureInfo culture = CultureInfo.CurrentCulture;
        CultureInfo uiCulture = CultureInfo.CurrentUICulture;
        StorageContactBook book;
        try
        {
            CultureInfo interfaceCulture = CultureInfo.GetCultureInfo(system.CodePage == 1252 ? "zh-TW" : "en-US");
            CultureInfo.CurrentCulture = interfaceCulture;
            CultureInfo.CurrentUICulture = interfaceCulture;
            book = new StorageContactBook(_fixture.Mail.Storage, _fixture.Mail.Storage, _fixture.Mail.MailTime);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = uiCulture;
        }

        await book.ImportVCardAsync(content, Token);

        Assert.Equal(name, Assert.Single(await _fixture.ListAsync("lin@example.com")).Title);
    }

    public void Dispose() => _fixture.Dispose();

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetACP();

    private static async Task<IReadOnlyList<ContactFields>> FieldsAsync(ContactFixture fixture)
    {
        var fields = new List<ContactFields>();
        foreach (ContactSummary summary in await fixture.ListAsync())
        {
            fields.Add((await fixture.Book.GetDetailsAsync(summary.Key, Token))!.Contact!.Fields);
        }

        return fields;
    }
}
