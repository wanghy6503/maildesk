using System.Text;
using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Storage.Search;

/// <summary>
/// 全文索引測試的環境：<see cref="TestStorage"/> 依序登錄郵件儲存與全文索引兩個交易參與者，
/// 內容檔案寫在暫存目錄中的內容檔案區。
/// </summary>
internal sealed class SearchFixture : IDisposable
{
    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));

    static SearchFixture() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public SearchFixture()
    {
        Directory.CreateDirectory(_scratch);
        Time = new ManualTime(MailFixture.Start);
        Store = new MailStore(Time);
        Content = new ContentStore(Path.Combine(_scratch, "content"), NullLogger<ContentStore>.Instance);
        Index = new SearchIndex(Content);
        Storage = new TestStorage(Store, Index);
    }

    public ManualTime Time { get; }

    public MailStore Store { get; }

    public ContentStore Content { get; }

    public SearchIndex Index { get; }

    public TestStorage Storage { get; }

    public SqliteConnection Connection => Storage.Connection;

    public string ContentDirectory => Path.Combine(_scratch, "content");

    public Task<T> WriteAsync<T>(Func<IWriteTransaction, T> work) =>
        Storage.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, work, TestContext.Current.CancellationToken);

    public Task WriteAsync(Action<IWriteTransaction> work) =>
        Storage.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, work, TestContext.Current.CancellationToken);

    /// <summary>新增帳號與它的收件匣。</summary>
    public async Task<(AccountId Account, FolderId Inbox)> SetupAsync(string address = "me@example.com")
    {
        AccountId account = await WriteAsync(t => Store.AddAccount(t, new NewAccount(address, "Me", AccountProvider.Imap)));
        FolderId inbox = await WriteAsync(t => Store.UpsertCollection(t, account, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox));
        return (account, inbox);
    }

    /// <summary>寫入郵件並在同一個交易中加入一份副本。</summary>
    public Task<StoredMessage> DeliverAsync(AccountId account, FolderId folder, IncomingMessage message, long uid) =>
        WriteAsync(t =>
        {
            StoredMessage stored = Store.WriteMessage(t, account, message);
            Store.UpsertPlacement(t, stored.Id, folder, 1, uid, PlacementFlagSet.None);
            return stored;
        });

    /// <summary>把內容寫入內容檔案區，再在一個交易中參照為郵件的部分內容（就像同步下載了這個部分）。</summary>
    public async Task<ContentHash> DownloadAsync(MessageId message, string section, byte[] content)
    {
        StoredContent stored = await Content.WriteAsync(content, TestContext.Current.CancellationToken);
        await WriteAsync(t => Store.WritePartContent(t, message, section, stored.Hash.Value, stored.Length));
        return stored.Hash;
    }

    public Task<ContentHash> DownloadAsync(MessageId message, string section, string text) =>
        DownloadAsync(message, section, Encoding.UTF8.GetBytes(text));

    /// <summary>以最小查詢函式查詢，回傳郵件識別碼。</summary>
    public long[] Find(string text, int limit = 10_000) =>
        [.. SearchQuery.FindMessages(Connection, null, text, limit).Select(m => m.Value)];

    /// <summary>某個索引中所有的 rowid，由小到大。</summary>
    public long[] Rowids(string table) =>
        [.. Connection.Query<long>(table switch
        {
            "search_unigram" => "SELECT rowid FROM search_unigram ORDER BY rowid",
            "search_trigram" => "SELECT rowid FROM search_trigram ORDER BY rowid",
            _ => throw new ArgumentOutOfRangeException(nameof(table), table, null),
        })];

    public long[] MessageIds() => [.. Connection.Query<long>("SELECT id FROM message ORDER BY id")];

    /// <summary>在寫入交易中直接執行 SQL，模擬寫入路徑之外的資料變動。</summary>
    public static void Execute(IWriteTransaction transaction, string sql, object? parameters = null) =>
        transaction.Connection.Execute(sql, parameters, transaction.Transaction);

    public string PathOf(ContentHash hash) => Path.Combine(ContentDirectory, hash.Value[..2], hash.Value);

    public void Dispose()
    {
        Storage.Dispose();
        Directory.Delete(_scratch, recursive: true);
    }
}

/// <summary>建立內文部分的輔助方法。</summary>
internal static class SearchMail
{
    public static readonly MessagePart[] PlainBody = [new MessagePart("1", "text/plain", PartRole.Body) { Charset = "utf-8" }];

    public static readonly MessagePart[] HtmlBody = [new MessagePart("1", "text/html", PartRole.Body) { Charset = "utf-8" }];

    public static MessagePart[] Body(string contentType, string? charset) => [new MessagePart("1", contentType, PartRole.Body) { Charset = charset }];
}
