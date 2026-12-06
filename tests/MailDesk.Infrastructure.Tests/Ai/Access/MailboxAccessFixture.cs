using System.Text;
using Dapper;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Compose.Recipients;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Ai.Access;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Rendering;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Identities;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Storage.Reading;
using MailDesk.Infrastructure.Storage.Search;
using MailDesk.Infrastructure.Tests.Conversion;
using MailDesk.Infrastructure.Tests.Rendering;
using MailDesk.Infrastructure.Tests.Storage;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Search;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Ai.Access;

/// <summary>測試用的一封郵件：寫入時依欄位建立 MIME 結構；有內文時同時下載內文，附件有內容時也下載。</summary>
internal sealed record TestMail(string Subject)
{
    public EmailAddress From { get; init; } = new("Alice", "alice@example.com");

    public EmailAddress[] To { get; init; } = [new(null, "me@example.com")];

    public EmailAddress[] Cc { get; init; } = [];

    public string? Body { get; init; }

    public bool Html { get; init; }

    /// <summary>附件：檔名、類型，以及已下載時的內容（沒有內容表示尚未下載）。</summary>
    public (string Name, string ContentType, string? Content)[] Attachments { get; init; } = [];

    /// <summary>收信時間：基準時刻之後的分鐘數。</summary>
    public int Minute { get; init; }

    public string? MessageId { get; init; }

    /// <summary>回覆的郵件的 Message-ID；歸入它的討論串。</summary>
    public string? InReplyTo { get; init; }

    public PlacementFlagSet Flags { get; init; } = PlacementFlagSet.Seen;
}

/// <summary>
/// 存取政策與信箱工具的測試環境：記憶體中的郵件資料庫（郵件儲存與全文索引都是交易參與者）、暫存目錄中的內容檔案區、
/// 記憶體中的設定、真正的討論串、內文與文字服務，以及記錄呼叫的假的提案入口與收件者建議。本機時區固定為 UTC+8。
/// </summary>
internal sealed class MailboxAccessFixture : IDisposable
{
    public static readonly DateTimeOffset Start = MailFixture.Start;

    public static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("Test/Plus8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");

    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));
    private int _messages;
    private long _uid;

    static MailboxAccessFixture() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public MailboxAccessFixture()
    {
        Directory.CreateDirectory(_scratch);
        MailTime = new ManualTime(Start);
        Store = new MailStore(MailTime);
        Content = new ContentStore(Path.Combine(_scratch, "content"), NullLogger<ContentStore>.Instance);
        Operations = new OperationLog(MailTime);
        Storage = new TestStorage(Store, new SearchIndex(Content));
        Clock = new ManualTimeProvider(Start);
        Time = new ZonedTime(Clock, Zone);
        Policy = new MailboxAccessPolicy(Settings, Storage, NullLogger<MailboxAccessPolicy>.Instance);
        Audit = new AiAccessAuditStore(Storage, Storage, Time);
        var decoder = new BodyTextDecoder(NullLogger<BodyTextDecoder>.Instance);
        Reader = new CountingReader(Storage);
        Threads = new StorageThreadReader(Reader, Storage, Store, Content, NullLogger<StorageThreadReader>.Instance, decoder);
        Tools = new MailboxTools(
            Policy,
            Reader,
            Storage,
            NoSearchTextNormalizer.Instance,
            null,
            Threads,
            new StorageBodySource(Reader, Storage, Store, Content, decoder, NullLogger<StorageBodySource>.Instance),
            new MessageRenderer(new FakePartContent(), new FakeRemoteImageFetcher(), NullLogger<MessageRenderer>.Instance),
            Content,
            decoder,
            new StorageIdentityDirectory(Reader),
            Contacts,
            Proposals,
            Audit,
            Time,
            NullLogger<MailboxTools>.Instance);
    }

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    public ManualTime MailTime { get; }

    public MailStore Store { get; }

    public ContentStore Content { get; }

    public OperationLog Operations { get; }

    public TestStorage Storage { get; }

    /// <summary>工具與它使用的讀取服務經由它讀取資料庫；計算讀取的次數。</summary>
    public CountingReader Reader { get; }

    /// <summary>政策、工具與稽核的時間；只在測試推進時前進。</summary>
    public ManualTimeProvider Clock { get; }

    public ZonedTime Time { get; }

    public MemorySettingsStore Settings { get; } = new();

    public MailboxAccessPolicy Policy { get; }

    public AiAccessAuditStore Audit { get; }

    public StorageThreadReader Threads { get; }

    public FakeProposalSink Proposals { get; } = new();

    public FakeRecipientSuggestions Contacts { get; } = new();

    public MailboxTools Tools { get; }

    public static AccountGrant Open(AccountId account, params FolderId[] excluded) => new(account, excluded);

    /// <summary>設定一種用戶端的授權。</summary>
    public void Grant(MailboxAccessLevel level, params AccountGrant[] accounts) => Grant(AiClientKind.Assistant, level, accounts);

    public void Grant(AiClientKind client, MailboxAccessLevel level, params AccountGrant[] accounts) =>
        Policy.SetGrant(client, new MailboxGrant(level, accounts));

    /// <summary>以「詢問信箱」助手（或指定的用戶端與工作階段）呼叫一個工具。</summary>
    public Task<MailboxToolResult> InvokeAsync(string tool, string arguments = "{}", AiClientKind client = AiClientKind.Assistant, string session = "s1") =>
        Tools.InvokeAsync(new AiProposalOrigin(client, session, "Test agent"), tool, arguments, Token).AsTask();

    public Task<T> WriteAsync<T>(Func<IWriteTransaction, T> work, ChangeOrigin origin = ChangeOrigin.Sync) =>
        Storage.ExecuteAsync(WritePriority.Sync, origin, work, Token);

    public Task WriteAsync(Action<IWriteTransaction> work, ChangeOrigin origin = ChangeOrigin.Sync) =>
        Storage.ExecuteAsync(WritePriority.Sync, origin, work, Token);

    /// <summary>新增一個不使用標籤的帳號，以及它的收件匣、垃圾郵件與垃圾桶。</summary>
    public async Task<ImapAccount> ImapAccountAsync(string address = "me@example.com", string name = "Me")
    {
        AccountId account = await WriteAsync(t => Store.AddAccount(t, new NewAccount(address, name, AccountProvider.Imap)));
        return new ImapAccount(
            account,
            await CollectionAsync(account, "INBOX", CollectionRole.Inbox),
            await CollectionAsync(account, "Junk", CollectionRole.Junk),
            await CollectionAsync(account, "Trash", CollectionRole.Trash));
    }

    /// <summary>新增一個使用標籤的帳號：所有郵件、垃圾郵件與垃圾桶三個資料夾，以及收件匣標籤。</summary>
    public async Task<LabelAccount> LabelAccountAsync(string address = "me@example.org")
    {
        AccountId account = await WriteAsync(t =>
        {
            AccountId id = Store.AddAccount(t, new NewAccount(address, "Labels", AccountProvider.Gmail));
            Store.SetUsesLabels(t, id, true);
            return id;
        });
        return new LabelAccount(
            account,
            await CollectionAsync(account, "[Gmail]/All Mail", CollectionRole.All),
            await CollectionAsync(account, "[Gmail]/Spam", CollectionRole.Junk),
            await CollectionAsync(account, "[Gmail]/Trash", CollectionRole.Trash),
            await CollectionAsync(account, "INBOX", CollectionRole.Inbox, CollectionKind.Label));
    }

    public Task<FolderId> CollectionAsync(AccountId account, string path, CollectionRole role = CollectionRole.General, CollectionKind kind = CollectionKind.Folder) =>
        WriteAsync(t => Store.UpsertCollection(t, account, kind, path, "/", role));

    /// <summary>寫入郵件並放入資料夾（可以同時帶標籤）；有內文時下載內文並寫入摘要，附件有內容時也下載。</summary>
    public async Task<StoredMessage> DeliverAsync(AccountId account, FolderId folder, TestMail mail, IReadOnlyCollection<FolderId>? labels = null)
    {
        int n = Interlocked.Increment(ref _messages);
        var parts = new List<MessagePart>();
        if (mail.Body is not null)
        {
            parts.Add(new MessagePart("1", mail.Html ? "text/html" : "text/plain", PartRole.Body) { Charset = "utf-8" });
        }

        for (int i = 0; i < mail.Attachments.Length; i++)
        {
            parts.Add(new MessagePart((i + 2).ToString(System.Globalization.CultureInfo.InvariantCulture), mail.Attachments[i].ContentType, PartRole.Attachment)
            {
                FileName = mail.Attachments[i].Name,
                Charset = "utf-8",
                Size = mail.Attachments[i].Content is { } text ? Encoding.UTF8.GetByteCount(text) : 1234,
            });
        }

        DateTimeOffset received = Start.AddMinutes(mail.Minute);
        var message = new IncomingMessage
        {
            MessageIdHeader = mail.MessageId ?? $"<m{n}@example.com>",
            Subject = mail.Subject,
            Addresses = new MessageAddresses { From = [mail.From], To = mail.To, Cc = mail.Cc },
            Date = received,
            ReceivedAt = received,
            InReplyTo = mail.InReplyTo is null ? [] : [mail.InReplyTo],
            Parts = parts,
        };

        StoredContent? body = mail.Body is null ? null : await Content.WriteAsync(Encoding.UTF8.GetBytes(mail.Body), Token);
        var attachments = new List<(string Section, StoredContent Content)>();
        for (int i = 0; i < mail.Attachments.Length; i++)
        {
            if (mail.Attachments[i].Content is { } text)
            {
                attachments.Add(((i + 2).ToString(System.Globalization.CultureInfo.InvariantCulture), await Content.WriteAsync(Encoding.UTF8.GetBytes(text), Token)));
            }
        }

        return await WriteAsync(t =>
        {
            StoredMessage stored = Store.WriteMessage(t, account, message);
            Store.UpsertPlacement(t, stored.Id, folder, 1, ++_uid, mail.Flags);
            if (labels is not null)
            {
                Store.SetLabels(t, stored.Id, labels);
            }

            if (body is { } content && mail.Body is { } text)
            {
                Store.WritePartContent(t, stored.Id, "1", content.Hash.Value, content.Length);
                Store.SetSnippet(t, stored.Id, text[..Math.Min(80, text.Length)]);
            }

            foreach ((string section, StoredContent attachment) in attachments)
            {
                Store.WritePartContent(t, stored.Id, section, attachment.Hash.Value, attachment.Length);
            }

            return stored;
        });
    }

    /// <summary>把郵件的另一份副本放入資料夾（例如同一封郵件也在垃圾郵件中）。</summary>
    public Task<long> CopyAsync(MessageId message, FolderId folder) =>
        WriteAsync(t =>
        {
            long uid = ++_uid;
            Store.UpsertPlacement(t, message, folder, 1, uid, PlacementFlagSet.Seen);
            return uid;
        });

    /// <summary>以已確認的同步結果把郵件從一個資料夾搬到另一個（移除舊副本、加入新副本）。</summary>
    public Task MoveConfirmedAsync(MessageId message, FolderId from, FolderId to) =>
        WriteAsync(t =>
        {
            long uid = t.Connection.ExecuteScalar<long>(
                "SELECT uid FROM placement WHERE message_id = @message AND folder_id = @folder",
                new { message = message.Value, folder = from.Value },
                t.Transaction);
            Assert.True(Store.RemovePlacement(t, from, 1, uid));
            Store.UpsertPlacement(t, message, to, 1, ++_uid, PlacementFlagSet.Seen);
        });

    /// <summary>以使用者的本機操作把郵件搬到另一個資料夾（伺服器還沒有確認，操作是等待中）。</summary>
    public Task<long> MovePendingAsync(AccountId account, MessageId message, FolderId from, FolderId to) =>
        WriteAsync(
            t =>
            {
                long uid = t.Connection.ExecuteScalar<long>(
                    "SELECT uid FROM placement WHERE message_id = @message AND folder_id = @folder",
                    new { message = message.Value, folder = from.Value },
                    t.Transaction);
                return Operations.Append(
                    t,
                    Operations.CreateBatch(t, "Test", 1, OperationSource.User),
                    new PlannedOperation(account, from, new MoveIntent(to), [new OperationTarget(message, new ConfirmedCopy(from, 1, (uint)uid))]));
            },
            ChangeOrigin.LocalAction);

    /// <summary>以使用者的本機操作替郵件加上標籤（伺服器還沒有確認）。</summary>
    public Task<long> LabelPendingAsync(AccountId account, MessageId message, FolderId allMail, FolderId label) =>
        WriteAsync(
            t =>
            {
                long uid = t.Connection.ExecuteScalar<long>(
                    "SELECT uid FROM placement WHERE message_id = @message AND folder_id = @folder",
                    new { message = message.Value, folder = allMail.Value },
                    t.Transaction);
                return Operations.Append(
                    t,
                    Operations.CreateBatch(t, "Test", 1, OperationSource.User),
                    new PlannedOperation(account, allMail, new SetLabelIntent(label, true), [new OperationTarget(message, new ConfirmedCopy(allMail, 1, (uint)uid)) { Previous = false }]));
            },
            ChangeOrigin.LocalAction);

    /// <summary>稽核紀錄，由新到舊。</summary>
    public async Task<IReadOnlyList<AiAccessAuditEntry>> AuditAsync() =>
        (await Audit.ReadAsync(new AiAccessAuditQuery(Limit: AiAccessAuditQuery.MaxLimit), Token)).Entries;

    public void Dispose()
    {
        Storage.Dispose();
        Directory.Delete(_scratch, recursive: true);
    }
}

/// <summary>不使用標籤的帳號與它的收件匣、垃圾郵件、垃圾桶。</summary>
internal sealed record ImapAccount(AccountId Id, FolderId Inbox, FolderId Junk, FolderId Trash);

/// <summary>使用標籤的帳號與它的所有郵件、垃圾郵件、垃圾桶資料夾，以及收件匣標籤。</summary>
internal sealed record LabelAccount(AccountId Id, FolderId AllMail, FolderId Spam, FolderId Trash, FolderId InboxLabel);

/// <summary>計算讀取次數的讀取端。</summary>
internal sealed class CountingReader(IStorageReader inner) : IStorageReader
{
    private int _reads;

    public int Reads => Volatile.Read(ref _reads);

    public Task<T> ReadAsync<T>(Func<Microsoft.Data.Sqlite.SqliteConnection, Microsoft.Data.Sqlite.SqliteTransaction, T> query, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _reads);
        return inner.ReadAsync(query, cancellationToken);
    }
}

/// <summary>記錄每個提案；狀態可以由測試設定。只有同一個用戶端種類與工作階段才查得到狀態。</summary>
internal sealed class FakeProposalSink : IAiProposalSink
{
    private readonly Dictionary<long, (AiProposalOrigin Origin, AiProposalStatus Status)> _proposals = [];

    public List<AiProposalRequest> Submitted { get; } = [];

    /// <summary>記錄提案之前執行（例如模擬取消）。</summary>
    public Action<CancellationToken>? BeforeSubmit { get; set; }

    public ValueTask<AiProposalId> SubmitAsync(AiProposalRequest request, CancellationToken cancellationToken)
    {
        BeforeSubmit?.Invoke(cancellationToken);
        Submitted.Add(request);
        var id = new AiProposalId(Submitted.Count);
        _proposals[id.Value] = (request.Origin, AiProposalStatus.Pending);
        return ValueTask.FromResult(id);
    }

    public ValueTask<AiProposalStatus?> GetStatusAsync(AiProposalId id, AiProposalOrigin origin, CancellationToken cancellationToken) =>
        ValueTask.FromResult<AiProposalStatus?>(
            _proposals.TryGetValue(id.Value, out var entry) && entry.Origin.Client == origin.Client && entry.Origin.SessionId == origin.SessionId
                ? entry.Status
                : null);

    public void SetStatus(AiProposalId id, AiProposalStatus status) => _proposals[id.Value] = (_proposals[id.Value].Origin, status);
}

/// <summary>收件者建議：記錄查詢的帳號，傳回預先設定的結果。</summary>
internal sealed class FakeRecipientSuggestions : IRecipientSuggestions
{
    public List<IReadOnlyList<AccountId>> Queries { get; } = [];

    public List<RecipientSuggestion> Results { get; } = [];

    public Task<IReadOnlyList<RecipientSuggestion>> FindAsync(IReadOnlyList<AccountId> accounts, string query, int limit, CancellationToken cancellationToken = default)
    {
        Queries.Add(accounts);
        return Task.FromResult<IReadOnlyList<RecipientSuggestion>>([.. Results.Take(limit)]);
    }
}
