using Dapper;
using MailDesk.Infrastructure.Tests.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Contacts;

/// <summary>聯絡人資料表的檢查條件：位址是至少一個項目的 JSON 陣列、電話是 JSON 陣列、隱藏的位址是小寫。</summary>
public sealed class ContactSchemaTests
{
    [Theory]
    [InlineData("INSERT INTO contact (display_name, emails, phones, company, job_title, note, created_at, modified_at) VALUES ('A', '[]', '[]', '', '', '', 0, 0)")]
    [InlineData("INSERT INTO contact (display_name, emails, phones, company, job_title, note, created_at, modified_at) VALUES ('A', '\"a@example.com\"', '[]', '', '', '', 0, 0)")]
    [InlineData("INSERT INTO contact (display_name, emails, phones, company, job_title, note, created_at, modified_at) VALUES ('A', '[\"a@example.com\"]', '{}', '', '', '', 0, 0)")]
    [InlineData("INSERT INTO contact (display_name, emails, phones, company, job_title, note, created_at, modified_at) VALUES ('A', 'not json', '[]', '', '', '', 0, 0)")]
    [InlineData("INSERT INTO contact_hidden (address, hidden_at) VALUES ('Amy@example.com', 0)")]
    [InlineData("INSERT INTO contact_hidden (address, hidden_at) VALUES ('', 0)")]
    public void Rows_that_break_an_invariant_are_rejected(string sql)
    {
        using var storage = new TestStorage();

        Assert.Throws<SqliteException>(() => storage.Connection.Execute(sql));
    }

    [Fact]
    public void A_valid_contact_and_hidden_address_are_accepted()
    {
        using var storage = new TestStorage();

        storage.Connection.Execute("INSERT INTO contact (display_name, emails, phones, company, job_title, note, created_at, modified_at) VALUES ('', '[\"a@example.com\"]', '[]', '', '', '', 0, 0)");
        storage.Connection.Execute("INSERT INTO contact_hidden (address, hidden_at) VALUES ('amy@example.com', 0)");

        Assert.Equal(1, storage.Connection.ExecuteScalar<int>("SELECT count(*) FROM contact"));
    }
}
