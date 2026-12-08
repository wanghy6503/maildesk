using System.Globalization;
using System.Text;
using Dapper;
using MailDesk.Core.Contacts;
using MailDesk.Infrastructure.Contacts;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Contacts;

/// <summary>
/// 通訊錄的移轉：原本的手動聯絡人移到「這台電腦」（識別碼 1），六個欄位無損地轉成新的欄位形式（位址與電話的順序、引號、多行的備註、中文），
/// 識別碼沿用、已刪除的識別碼不重新使用，隱藏的位址不變。
/// </summary>
public sealed class AddressBookMigrationTests : IDisposable
{
    private const int Version = 23;

    private readonly StorageScratch _scratch = new();

    [Fact]
    public void The_migration_is_version_twenty_three()
    {
        Assert.Contains(StorageSchema.Migrations, m => m.Version == Version && m.Name == "address_books");
    }

    [Fact]
    public async Task Existing_manual_contacts_move_to_this_computer_without_losing_any_field()
    {
        ContactFields first = new()
        {
            DisplayName = "王小明 \"小明\"",
            EmailAddresses = ["ming@example.com", "Ming.Wang@Example.org", "m@example.net"],
            PhoneNumbers = ["+886 2 1234 5678", "0912-345-678"],
            Company = "範例公司",
            JobTitle = "工程師",
            Note = "第一行\n第二行 \"引號\"\n",
        };
        ContactFields second = new() { DisplayName = string.Empty, EmailAddresses = ["solo@example.com"] };
        PrepareVersion22([first, second, new ContactFields { DisplayName = "Deleted", EmailAddresses = ["gone@example.com"] }]);
        using (SqliteConnection connection = _scratch.Connections.OpenWriteConnection())
        {
            connection.Execute("DELETE FROM contact WHERE id = 3");
            connection.Execute("INSERT INTO contact_hidden (address, hidden_at) VALUES ('hidden@example.com', 5)");
        }

        MigrationResult result = _scratch.Runner(StorageSchema.Migrations).Migrate();

        Assert.Equal(Version - 1, result.PreviousVersion);
        using StorageWriter writer = _scratch.Writer();
        using StorageReader reader = _scratch.Reader();
        var book = new StorageContactBook(reader, writer, TimeProvider.System, Encoding.UTF8, CultureInfo.InvariantCulture);
        CancellationToken token = TestContext.Current.CancellationToken;
        Contact migrated = (await book.GetDetailsAsync(ContactKey.Manual(new ContactId(1)), token))!.Contact!;
        Assert.Equal(first.Normalize(), migrated.Fields);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_000), migrated.CreatedAt);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(2_000), migrated.ModifiedAt);
        Assert.Equal(second.Normalize(), (await book.GetDetailsAsync(ContactKey.Manual(new ContactId(2)), token))!.Contact!.Fields);
        ContactEntry entry = (await book.GetContactAsync(new ContactId(1), token))!;
        Assert.Equal(AddressBookId.ThisComputer, entry.AddressBook);
        Assert.Equal(ContactCard.FromFields(first).Normalize(), entry.Card);
        Assert.All(entry.Card.Emails, email => Assert.Equal(ContactEmailKind.Other, email.Kind));

        AddressBook thisComputer = Assert.Single(await book.ListAddressBooksAsync(token));
        Assert.Equal((AddressBookId.ThisComputer, AddressBookSource.ThisComputer, (Core.Mailbox.AccountId?)null), (thisComputer.Id, thisComputer.Source, thisComputer.Account));

        Contact created = await book.CreateAsync(new ContactFields { EmailAddresses = ["new@example.com"] }, token);
        Assert.Equal(4, created.Id.Value);
        using SqliteConnection read = _scratch.Connections.OpenReadConnection();
        Assert.Equal("[\"ming@example.com\",\"ming.wang@example.org\",\"m@example.net\"]", read.ExecuteScalar<string>("SELECT emails FROM contact WHERE id = 1"));
        Assert.Equal(1, read.ExecuteScalar<int>("SELECT count(*) FROM contact_hidden WHERE address = 'hidden@example.com'"));
    }

    [Fact]
    public void An_empty_profile_gets_only_the_address_book_on_this_computer()
    {
        _scratch.WithDatabase([.. StorageSchema.Migrations.Where(m => m.Version < Version)]);

        _scratch.Runner(StorageSchema.Migrations).Migrate();

        using SqliteConnection read = _scratch.Connections.OpenReadConnection();
        Assert.Equal((1L, "local", (long?)null), read.QuerySingle<(long, string, long?)>("SELECT id, source, account_id FROM address_book"));
        Assert.Equal(0, read.ExecuteScalar<int>("SELECT count(*) FROM contact"));
    }

    public void Dispose() => _scratch.Dispose();

    /// <summary>建立第 22 版的資料庫並以當時的欄位寫入聯絡人，識別碼從 1 開始，建立與修改的時間是 1 秒與 2 秒。</summary>
    private void PrepareVersion22(IEnumerable<ContactFields> contacts)
    {
        _scratch.WithDatabase([.. StorageSchema.Migrations.Where(m => m.Version < Version)]);
        using SqliteConnection connection = _scratch.Connections.OpenWriteConnection();
        foreach (ContactFields fields in contacts)
        {
            ContactFields normalized = fields.Normalize();
            connection.Execute(
                """
                INSERT INTO contact (display_name, emails, phones, company, job_title, note, created_at, modified_at)
                VALUES (@name, @emails, @phones, @company, @title, @note, 1000, 2000)
                """,
                new
                {
                    name = normalized.DisplayName,
                    emails = System.Text.Json.JsonSerializer.Serialize(normalized.EmailAddresses),
                    phones = System.Text.Json.JsonSerializer.Serialize(normalized.PhoneNumbers),
                    company = normalized.Company,
                    title = normalized.JobTitle,
                    note = normalized.Note,
                });
        }
    }
}
