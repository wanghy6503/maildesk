using System.Globalization;
using System.Text;
using Dapper;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Contacts;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Search;

namespace MailDesk.Infrastructure.Tests.Contacts;

/// <summary>
/// 本機聯絡人的測試環境：建立在本機搜尋的測試環境之上（寫入郵件時全文索引同步更新，近期往來的討論串因此找得到），
/// 收件者歷史直接寫入資料表；匯入的備用編碼是 Big5，排序與文化無關。
/// </summary>
internal sealed class ContactFixture : IDisposable
{
    public ContactFixture()
    {
        Book = new StorageContactBook(Mail.Storage, Mail.Storage, Mail.MailTime, Encoding.GetEncoding(950), CultureInfo.InvariantCulture);
        Book.Changed += (_, _) => Changes++;
    }

    public LocalSearchFixture Mail { get; } = new();

    public StorageContactBook Book { get; }

    /// <summary><see cref="IContactBook.Changed"/> 引發的次數。</summary>
    public int Changes { get; private set; }

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>在帳號的收件者歷史中寫入一個位址；最後往來時間是基準時刻之後的分鐘數。</summary>
    public void History(AccountId account, string address, string? name, long sent = 0, long received = 1, int minute = 0) =>
        Mail.Execute(
            """
            INSERT INTO recipient (account_id, address, display_name, sent_count, received_count, last_seen_at)
            VALUES (@account, @address, @name, @sent, @received, @seenAt)
            """,
            new { account = account.Value, address, name, sent, received, seenAt = MailFixture.Start.AddMinutes(minute).ToUnixTimeMilliseconds() });

    public Task<Contact> CreateAsync(string name, params string[] addresses) =>
        Book.CreateAsync(new ContactFields { DisplayName = name, EmailAddresses = addresses }, Token);

    public Task<IReadOnlyList<ContactSummary>> ListAsync(string search = "", bool includeHidden = false) =>
        Book.ListAsync(search, includeHidden, Token);

    public int ContactCount => Mail.Storage.Connection.ExecuteScalar<int>("SELECT count(*) FROM contact");

    public Task<ContactImportResult> ImportAsync(string vcard) => Book.ImportVCardAsync(Encoding.UTF8.GetBytes(vcard), Token);

    public void Dispose() => Mail.Dispose();
}
