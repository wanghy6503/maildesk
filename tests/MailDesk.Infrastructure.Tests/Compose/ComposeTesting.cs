using System.Globalization;
using System.Text;
using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Compose;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Rendering;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Reading;
using MailDesk.Infrastructure.Tests.Storage;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Compose;

/// <summary>
/// 草稿服務的測試環境：記憶體中的資料庫（寫入立即執行）、暫存的內容檔案區、真正的內文來源、可以切換離線的假伺服器，
/// 以及以固定的台灣繁體中文文字、UTC+8 與固定亂數組成的草稿服務。
/// </summary>
internal sealed class ComposeFixture : IAsyncDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>12 個位元組、開頭是 PNG 簽章的內容；渲染服務依開頭判斷格式。</summary>
    public static readonly byte[] Png = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13];

    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));
    private byte _random;

    public ComposeFixture()
    {
        Directory.CreateDirectory(_scratch);
        Time = new ManualTimeProvider(Start);
        Store = new MailStore(Time);
        Database = new TestStorage(Store);
        Storage = new LockedStorage(Database);
        Drafts = new DraftStore(Store, Time);
        Content = new ContentStore(ProfileLayout.Resolve(_scratch).ContentDirectory, NullLogger<ContentStore>.Instance);
        Server = new FakeServer(Storage, Store, Content);
        Feed = new DraftChangeFeed(NullLogger<DraftChangeFeed>.Instance);
        var bodies = new StorageBodySource(Storage, Storage, Store, Content, new BodyTextDecoder(NullLogger<BodyTextDecoder>.Instance), NullLogger<StorageBodySource>.Instance);
        Worker = new DraftAttachmentWorker(Storage, Storage, Content, Server, Feed, NullLogger<DraftAttachmentWorker>.Instance);
        Formatting = ComposeStrings.Formatting(CultureInfo.GetCultureInfo("zh-TW"), TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8"));
        Composer = new DraftComposer(Storage, Storage, Drafts, bodies, Server, Fill, () => Formatting, NullLogger<DraftComposer>.Instance);
        Service = new DraftService(
            Storage,
            Storage,
            Drafts,
            Composer,
            Worker,
            new DraftQuoteRenderer(Storage, Content, NullLogger<MessageRenderer>.Instance),
            Content,
            Feed,
            Time,
            NullLogger<DraftService>.Instance,
            Fill);
        ScratchDirectory = _scratch;
    }

    public ManualTimeProvider Time { get; }

    public MailStore Store { get; }

    /// <summary>測試用的儲存本身；只能在 <see cref="LockedStorage.Gate"/> 之內使用，附件的處理在另一個執行緒上同時讀寫。</summary>
    public TestStorage Database { get; }

    public LockedStorage Storage { get; }

    public DraftStore Drafts { get; }

    public ContentStore Content { get; }

    public FakeServer Server { get; }

    public DraftChangeFeed Feed { get; }

    public DraftAttachmentWorker Worker { get; }

    public ComposeFormatting Formatting { get; }

    public DraftComposer Composer { get; }

    public DraftService Service { get; }

    public string ScratchDirectory { get; }

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>先等附件的處理在執行緒集區上結束，再釋放只有一條連線的測試用儲存與暫存目錄。</summary>
    public async ValueTask DisposeAsync()
    {
        await Worker.WhenIdleAsync();
        Database.Dispose();
        if (Directory.Exists(_scratch))
        {
            Directory.Delete(_scratch, recursive: true);
        }
    }

    public Task<T> WriteAsync<T>(Func<IWriteTransaction, T> work) => Storage.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, work, Token);

    public T Scalar<T>(string sql, object? parameters = null)
    {
        lock (Storage.Gate)
        {
            return Database.Connection.ExecuteScalar<T>(sql, parameters)!;
        }
    }

    public List<T> Query<T>(string sql, object? parameters = null)
    {
        lock (Storage.Gate)
        {
            return Database.Connection.Query<T>(sql, parameters).AsList();
        }
    }

    /// <summary>以從頭計算核對整個資料庫。</summary>
    public void AssertConsistent()
    {
        lock (Storage.Gate)
        {
            List<string> problems = MailOracle.Verify(Database.Connection);
            Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
        }
    }

    /// <summary>不使用標籤的帳號（收件匣、草稿、寄件備份）；選擇性加上別名身分與預設簽名。</summary>
    public async Task<ComposeAccount> AccountAsync(string address = "me@example.com", string displayName = "Me")
    {
        return await WriteAsync(t =>
        {
            AccountId account = Store.AddAccount(t, new NewAccount(address, displayName, AccountProvider.Imap));
            FolderId inbox = Store.UpsertCollection(t, account, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox);
            FolderId drafts = Store.UpsertCollection(t, account, CollectionKind.Folder, "Drafts", "/", CollectionRole.Drafts);
            Store.UpsertCollection(t, account, CollectionKind.Folder, "Sent", "/", CollectionRole.Sent);
            long identity = t.Connection.ExecuteScalar<long>("SELECT id FROM identity WHERE account_id = @id", new { id = account.Value }, t.Transaction);
            return new ComposeAccount(account, address, new IdentityId(identity), inbox, drafts);
        });
    }

    /// <summary>為身分設定預設簽名。</summary>
    public Task<SignatureId> SignatureAsync(IdentityId identity, string html, string text) =>
        WriteAsync(t =>
        {
            long id = t.Connection.ExecuteScalar<long>(
                "INSERT INTO signature (name, document, html, text, created_at, updated_at) VALUES ('Default', '{}', @html, @text, 0, 0) RETURNING id",
                new { html, text },
                t.Transaction);
            t.Connection.Execute("UPDATE identity SET signature_id = @id WHERE id = @identity", new { id, identity = identity.Value }, t.Transaction);
            return new SignatureId(id);
        });

    /// <summary>
    /// 一封收到的郵件：HTML 內文（部分 1）、內嵌圖片（部分 2，Content-ID <c>logo@example.net</c>）與 PDF 附件（部分 3）。
    /// 內容放在假伺服器上，還沒有下載。
    /// </summary>
    public async Task<StoredMessage> ReceivedAsync(ComposeAccount account, string html, long uid = 1, string subject = "Quarterly report", string? cc = null)
    {
        StoredMessage stored = await WriteAsync(t =>
        {
            var message = new IncomingMessage
            {
                MessageIdHeader = $"<source{uid}@example.net>",
                References = ["<root@example.net>"],
                Subject = subject,
                Addresses = new MessageAddresses
                {
                    From = [new EmailAddress("Alice Chen", "alice@example.net")],
                    To = [new EmailAddress("Me", account.Address), new EmailAddress(null, "bob@example.org")],
                    Cc = cc is null ? [] : [new EmailAddress(null, cc)],
                },
                Date = Start,
                ReceivedAt = Start,
                Parts =
                [
                    new MessagePart("1", "text/html", PartRole.Body) { Charset = "utf-8" },
                    new MessagePart("2", "image/png", PartRole.Inline) { ContentId = "<logo@example.net>", FileName = "logo.png", Size = Png.Length },
                    new MessagePart("3", "application/pdf", PartRole.Attachment) { FileName = "report.pdf", Size = 4 },
                ],
            };
            StoredMessage written = Store.WriteMessage(t, account.Id, message);
            Store.UpsertPlacement(t, written.Id, account.Inbox, 1, uid, PlacementFlagSet.None);
            return written;
        });
        Server.Put(stored.Id, "1", Encoding.UTF8.GetBytes(html));
        Server.Put(stored.Id, "2", Png);
        Server.Put(stored.Id, "3", "%PDF"u8.ToArray());
        Server.PutRaw(stored.Id, Encoding.UTF8.GetBytes("Subject: Quarterly report\r\n\r\nraw"));
        return stored;
    }

    /// <summary>每個位元組依序遞增的亂數，Message-ID 與 Content-ID 因此可以預期但不重複。</summary>
    private void Fill(Span<byte> buffer)
    {
        for (int i = 0; i < buffer.Length; i++)
        {
            buffer[i] = _random++;
        }
    }
}

/// <summary>測試帳號。</summary>
internal sealed record ComposeAccount(AccountId Id, string Address, IdentityId Identity, FolderId Inbox, FolderId Drafts);

/// <summary>
/// 假的伺服器：記得每封郵件各部分與原始內容的位元組，線上時下載就寫進內容檔案區與資料庫（與真正的下載一樣），
/// 離線時回報需要連線。
/// </summary>
internal sealed class FakeServer(LockedStorage storage, MailStore store, ContentStore content) : IMessageContentService
{
    private readonly Dictionary<(long Message, string Section), byte[]> _parts = [];
    private readonly Dictionary<long, byte[]> _raw = [];

    public bool Online { get; set; } = true;

    public int Requests { get; private set; }

    public void Put(MessageId message, string section, byte[] bytes) => _parts[(message.Value, section)] = bytes;

    public void PutRaw(MessageId message, byte[] bytes) => _raw[message.Value] = bytes;

    public async Task<IReadOnlyList<MessageContentResult>> RequestBodiesAsync(BodyRequest request, CancellationToken cancellationToken = default)
    {
        Requests++;
        var results = new List<MessageContentResult>();
        foreach (MessageId message in request.Messages)
        {
            if (!Online)
            {
                results.Add(new MessageContentResult(message, ContentOutcome.NeedsConnection));
                continue;
            }

            foreach (string section in storage.Query<string>(
                "SELECT section FROM message_part WHERE message_id = @id AND role IN ('body', 'inline') AND content_hash IS NULL",
                new { id = message.Value }))
            {
                await DownloadAsync(message, section, cancellationToken);
            }

            results.Add(new MessageContentResult(message, ContentOutcome.Completed));
        }

        return results;
    }

    public async Task<ContentOutcome> DownloadPartAsync(
        MessageId message,
        string section,
        Stream destination,
        IProgress<ContentDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Requests++;
        string? hash = storage.Query<string?>(
            "SELECT content_hash FROM message_part WHERE message_id = @id AND section = @section", new { id = message.Value, section }).SingleOrDefault();
        if (hash is null)
        {
            if (!Online)
            {
                return ContentOutcome.NeedsConnection;
            }

            if (!_parts.ContainsKey((message.Value, section)))
            {
                return ContentOutcome.NotFound;
            }

            hash = await DownloadAsync(message, section, cancellationToken);
        }

        await CopyAsync(hash, destination, cancellationToken);
        return ContentOutcome.Completed;
    }

    public async Task<RawExportResult> ExportRawAsync(
        MessageId message,
        Stream destination,
        IProgress<ContentDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Requests++;
        string? hash = storage.Query<string?>("SELECT raw_content_hash FROM message WHERE id = @id", new { id = message.Value }).SingleOrDefault();
        if (hash is null)
        {
            if (!Online || !_raw.TryGetValue(message.Value, out byte[]? raw))
            {
                return new RawExportResult(Online ? ContentOutcome.NotFound : ContentOutcome.NeedsConnection, []);
            }

            StoredContent stored = await content.WriteAsync(raw, cancellationToken);
            await storage.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.Sync, t => store.WriteRawContent(t, message, stored.Hash.Value), cancellationToken);
            hash = stored.Hash.Value;
        }

        await CopyAsync(hash, destination, cancellationToken);
        return new RawExportResult(ContentOutcome.Completed, []);
    }

    private async Task<string> DownloadAsync(MessageId message, string section, CancellationToken cancellationToken)
    {
        StoredContent stored = await content.WriteAsync(_parts[(message.Value, section)], cancellationToken);
        await storage.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.Sync,
            t => store.WritePartContent(t, message, section, stored.Hash.Value, stored.Length),
            cancellationToken);
        return stored.Hash.Value;
    }

    private async Task CopyAsync(string hash, Stream destination, CancellationToken cancellationToken)
    {
        Assert.True(content.TryOpenRead(ContentHash.Parse(hash), out Stream? stream));
        await using (stream)
        {
            await stream.CopyToAsync(destination, cancellationToken);
        }
    }
}

/// <summary>
/// 把測試用的儲存的每一次讀寫放進同一個鎖：測試用的儲存只有一條連線、在呼叫端的執行緒上立即執行，
/// 而附件的處理在執行緒集區上與測試同時讀寫。
/// </summary>
internal sealed class LockedStorage(TestStorage inner) : IStorageWriter, IStorageReader
{
    public Lock Gate { get; } = new();

    public Task<T> ExecuteAsync<T>(WritePriority priority, ChangeOrigin origin, Func<IWriteTransaction, T> work, CancellationToken cancellationToken = default)
    {
        lock (Gate)
        {
            return inner.ExecuteAsync(priority, origin, work, cancellationToken);
        }
    }

    public Task<T> ReadAsync<T>(Func<SqliteConnection, SqliteTransaction, T> query, CancellationToken cancellationToken = default)
    {
        lock (Gate)
        {
            return inner.ReadAsync(query, cancellationToken);
        }
    }

    public List<T> Query<T>(string sql, object? parameters = null)
    {
        lock (Gate)
        {
            return inner.Connection.Query<T>(sql, parameters).AsList();
        }
    }
}

/// <summary>讀出編輯器文件（JSON）中的節點，斷言因此與 JSON 的跳脫方式無關。</summary>
internal static class EditorDocument
{
    /// <summary>最上層第一個種類為 <paramref name="type"/> 的節點的屬性；沒有時為 <see langword="null"/>。</summary>
    public static Dictionary<string, string>? Attributes(string? document, string type)
    {
        using var json = System.Text.Json.JsonDocument.Parse(document ?? "{}");
        foreach (System.Text.Json.JsonElement node in json.RootElement.GetProperty("content").EnumerateArray())
        {
            if (node.GetProperty("type").GetString() == type)
            {
                return node.GetProperty("attrs").EnumerateObject()
                    .Where(p => p.Value.ValueKind is System.Text.Json.JsonValueKind.String or System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False)
                    .ToDictionary(p => p.Name, p => p.Value.ValueKind == System.Text.Json.JsonValueKind.String ? p.Value.GetString()! : p.Value.GetRawText());
            }
        }

        return null;
    }

    /// <summary>最上層每個段落的文字。</summary>
    public static List<string> Paragraphs(string? document)
    {
        using var json = System.Text.Json.JsonDocument.Parse(document ?? "{}");
        return
        [
            .. json.RootElement.GetProperty("content").EnumerateArray()
                .Where(node => node.GetProperty("type").GetString() == "paragraph")
                .Select(node => node.TryGetProperty("content", out System.Text.Json.JsonElement texts)
                    ? string.Concat(texts.EnumerateArray().Select(t => t.GetProperty("text").GetString()))
                    : string.Empty),
        ];
    }
}
