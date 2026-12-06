using System.Text;
using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Lists;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Storage.Search;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Lists;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Storage.Search;

/// <summary>測試用的一封郵件：寫入時依欄位建立 MIME 結構，有內文時同時下載內文並寫入摘要。</summary>
internal sealed record SearchMessage(string Subject)
{
    public string? MessageId { get; init; }

    public EmailAddress From { get; init; } = new(null, "sender@example.com");

    public EmailAddress[] To { get; init; } = [new(null, "me@example.com")];

    public EmailAddress[] Cc { get; init; } = [];

    public EmailAddress[] Bcc { get; init; } = [];

    public string? Body { get; init; }

    public string[] Attachments { get; init; } = [];

    /// <summary>收信時間：基準時刻之後的分鐘數。</summary>
    public int Minute { get; init; }

    public PlacementFlagSet Flags { get; init; } = PlacementFlagSet.Seen;

    /// <summary>回覆的郵件的 Message-ID；歸入它的討論串。</summary>
    public string? InReplyTo { get; init; }

    public long? Size { get; init; }
}

/// <summary>一次搜尋讀出的全部結果與最後的狀態。</summary>
internal sealed record SearchOutcome(IReadOnlyList<ThreadSummary> Items, SearchListStatus Status)
{
    public long[] Ids => [.. Items.Select(i => i.Id.Value)];
}

/// <summary>
/// 本機搜尋的測試環境：<see cref="TestStorage"/> 依序登錄郵件儲存與全文索引兩個交易參與者（所以寫入時索引同步更新），
/// 內容檔案寫在暫存目錄，清單的計時器由手動前進的時間提供，本機時區固定為 UTC+8。
/// </summary>
internal sealed class LocalSearchFixture : IDisposable
{
    public static readonly DateTimeOffset Start = MailFixture.Start;

    /// <summary>固定的本機時區，日期條件的界線因此與執行測試的電腦無關。</summary>
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("Test/Plus8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");

    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));
    private readonly Dictionary<(MessageId Message, FolderId Folder), long> _uids = [];
    private long _uid;
    private int _messages;

    static LocalSearchFixture() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public LocalSearchFixture()
    {
        Directory.CreateDirectory(_scratch);
        MailTime = new ManualTime(Start);
        Store = new MailStore(MailTime);
        Content = new ContentStore(Path.Combine(_scratch, "content"), NullLogger<ContentStore>.Instance);
        Index = new SearchIndex(Content);
        Drafts = new DraftStore(Store, MailTime);
        Operations = new OperationLog(MailTime);
        Storage = new TestStorage(Store, Index);
        Clock = new ManualTimeProvider(Start);
        Time = new ZonedTime(Clock, Zone);
        Marking = new MarkingReader(Storage);
        Reader = new ProbeReader(Marking);
        Source = CreateSource();
    }

    /// <summary>標示讀取的查詢正在執行（不含開始與結束交易的敘述）。</summary>
    public MarkingReader Marking { get; }

    public ManualTime MailTime { get; }

    public MailStore Store { get; }

    public ContentStore Content { get; }

    public SearchIndex Index { get; }

    public DraftStore Drafts { get; }

    public OperationLog Operations { get; }

    public TestStorage Storage { get; }

    /// <summary>清單的計時器（去抖動、時間預算）的時間；只在測試推進時前進。</summary>
    public ManualTimeProvider Clock { get; }

    public ZonedTime Time { get; }

    public ProbeReader Reader { get; }

    public TestNormalizer Normalizer { get; } = new();

    public FakeIndexStatus IndexStatus { get; } = new();

    public ThreadListSource Source { get; private set; }

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>以新的時間預算重新建立清單來源。</summary>
    public ThreadListSource CreateSource(TimeSpan? budget = null)
    {
        Source = new ThreadListSource(Reader, Storage, Time, NullLogger<ThreadListSource>.Instance, Normalizer, IndexStatus)
        {
            SearchTimeBudget = budget ?? TimeSpan.FromSeconds(3),
        };
        return Source;
    }

    /// <summary>讓去抖動的計時器到期；同步的讀取讓重新查詢在返回之前完成。</summary>
    public void Settle() => Clock.Advance(TimeSpan.FromMilliseconds(200));

    public Task<T> WriteAsync<T>(Func<IWriteTransaction, T> work, ChangeOrigin origin = ChangeOrigin.Sync) =>
        Storage.ExecuteAsync(WritePriority.Sync, origin, work, Token);

    public Task WriteAsync(Action<IWriteTransaction> work, ChangeOrigin origin = ChangeOrigin.Sync) =>
        Storage.ExecuteAsync(WritePriority.Sync, origin, work, Token);

    /// <summary>新增帳號與它的收件匣。</summary>
    public async Task<(AccountId Account, FolderId Inbox)> AccountAsync(string address = "me@example.com", string name = "Me", bool usesLabels = false)
    {
        AccountId account = await WriteAsync(t =>
        {
            AccountId id = Store.AddAccount(t, new NewAccount(address, name, usesLabels ? AccountProvider.Gmail : AccountProvider.Imap));
            Store.SetUsesLabels(t, id, usesLabels);
            return id;
        });
        FolderId inbox = await CollectionAsync(account, "INBOX", CollectionRole.Inbox, usesLabels ? CollectionKind.Label : CollectionKind.Folder);
        return (account, inbox);
    }

    public Task<FolderId> CollectionAsync(AccountId account, string path, CollectionRole role = CollectionRole.General, CollectionKind kind = CollectionKind.Folder) =>
        WriteAsync(t => Store.UpsertCollection(t, account, kind, path, "/", role));

    /// <summary>帳號的檢視集合：(星號, 所有郵件)。</summary>
    public (FolderId Starred, FolderId AllMail) Views(AccountId account)
    {
        Dictionary<string, long> views = Storage.Connection.Query<(string, long)>(
            "SELECT role, id FROM folder WHERE account_id = @id AND kind = 'view'", new { id = account.Value }).ToDictionary(r => r.Item1, r => r.Item2);
        return (new FolderId(views["starred"]), new FolderId(views["all_mail"]));
    }

    /// <summary>寫入郵件並放入資料夾；有內文時下載內文並寫入摘要（內文的前 80 個字元），讓索引含有內文。</summary>
    public async Task<StoredMessage> DeliverAsync(AccountId account, FolderId folder, SearchMessage mail, IReadOnlyList<FolderId>? labels = null)
    {
        int n = Interlocked.Increment(ref _messages);
        var parts = new List<MessagePart>();
        if (mail.Body is not null)
        {
            parts.Add(new MessagePart("1", "text/plain", PartRole.Body) { Charset = "utf-8" });
        }

        for (int i = 0; i < mail.Attachments.Length; i++)
        {
            parts.Add(new MessagePart((i + 2).ToString(System.Globalization.CultureInfo.InvariantCulture), "application/octet-stream", PartRole.Attachment) { FileName = mail.Attachments[i] });
        }

        DateTimeOffset received = Start.AddMinutes(mail.Minute);
        var message = new IncomingMessage
        {
            MessageIdHeader = mail.MessageId ?? $"<m{n}@example.com>",
            Subject = mail.Subject,
            Addresses = new MessageAddresses { From = [mail.From], To = mail.To, Cc = mail.Cc, Bcc = mail.Bcc },
            Date = received,
            ReceivedAt = received,
            InReplyTo = mail.InReplyTo is null ? [] : [mail.InReplyTo],
            Parts = parts,
            Size = mail.Size,
        };

        StoredContent? body = mail.Body is null ? null : await Content.WriteAsync(Encoding.UTF8.GetBytes(mail.Body), Token);
        string snippet = mail.Body is null ? string.Empty : mail.Body[..Math.Min(80, mail.Body.Length)];
        return await WriteAsync(t =>
        {
            StoredMessage stored = Store.WriteMessage(t, account, message);
            Place(t, stored.Id, folder, mail.Flags);
            if (labels is not null)
            {
                Store.SetLabels(t, stored.Id, labels);
            }

            if (body is { } content)
            {
                Store.WritePartContent(t, stored.Id, "1", content.Hash.Value, content.Length);
                Store.SetSnippet(t, stored.Id, snippet);
            }

            return stored;
        });
    }

    /// <summary>把郵件的另一份副本放入資料夾。</summary>
    public Task CopyAsync(MessageId message, FolderId folder, PlacementFlagSet flags = PlacementFlagSet.Seen) =>
        WriteAsync(t => Place(t, message, folder, flags));

    /// <summary>移除郵件在資料夾中的副本。</summary>
    public Task RemoveAsync(MessageId message, FolderId folder) =>
        WriteAsync(t => Assert.True(Store.RemovePlacement(t, folder, 1, _uids[(message, folder)])));

    /// <summary>改變郵件在資料夾中的副本的旗標。</summary>
    public Task FlagAsync(MessageId message, FolderId folder, PlacementFlagSet flags, ChangeOrigin origin = ChangeOrigin.Sync) =>
        WriteAsync(t => Store.SetPlacementFlags(t, folder, 1, _uids[(message, folder)], flags), origin);

    public long Uid(MessageId message, FolderId folder) => _uids[(message, folder)];

    /// <summary>以本機操作把郵件從資料夾搬到另一個資料夾（伺服器還沒有確認）。</summary>
    public Task<long> MoveAsync(AccountId account, MessageId message, FolderId from, FolderId to) =>
        WriteAsync(
            t => Operations.Append(
                t,
                Operations.CreateBatch(t, "Test", 1, OperationSource.User),
                new PlannedOperation(account, from, new MoveIntent(to), [new OperationTarget(message, new ConfirmedCopy(from, 1, (uint)_uids[(message, from)]))])),
            ChangeOrigin.LocalAction);

    /// <summary>寫入一份編輯中的新信草稿（它的本機草稿郵件在帳號的草稿集合中）。</summary>
    public Task<DraftId> DraftAsync(AccountId account, string subject, string messageId) =>
        WriteAsync(
            t => Drafts.Create(t, new NewDraft(account, DraftKind.New, messageId, DraftFormat.Html)
            {
                Identity = new IdentityId(t.Connection.ExecuteScalar<long>("SELECT id FROM identity WHERE account_id = @id AND is_account = 1", new { id = account.Value }, t.Transaction)),
                Addresses = new DraftAddresses([new EmailAddress(null, "alice@example.com")], [], []),
                Subject = subject,
                Document = "{}",
            }),
            ChangeOrigin.LocalAction);

    /// <summary>直接寫入一封郵件的變體索引列（簡繁通用的背景工作在其他地方實作）。</summary>
    public Task WriteVariantsAsync(MessageId message, string subject, string body = "", string attachments = "") =>
        WriteAsync(t =>
        {
            t.Connection.Execute(
                "INSERT INTO search_variant_unigram (rowid, subject, body, attachments) VALUES (@id, @s, @b, @a)",
                new { id = message.Value, s = SearchText.Segment(subject), b = SearchText.Segment(body), a = SearchText.Segment(attachments) },
                t.Transaction);
            t.Connection.Execute(
                "INSERT INTO search_variant_trigram (rowid, subject, body, attachments) VALUES (@id, @s, @b, @a)",
                new { id = message.Value, s = SearchText.LatinText(subject), b = SearchText.LatinText(body), a = SearchText.LatinText(attachments) },
                t.Transaction);
        });

    /// <summary>在寫入路徑之外直接執行 SQL（不發布變更集）。</summary>
    public void Execute(string sql, object? parameters = null) => Storage.Connection.Execute(sql, parameters);

    /// <summary>以所有帳號的所有郵件為範圍。</summary>
    public static MailboxView Everywhere(string query) => new(MailboxViewKind.AllMail) { SearchText = query };

    /// <summary>開啟搜尋的檢視並讀完所有結果。</summary>
    public async Task<SearchOutcome> SearchAsync(MailboxView view, int pageSize = 100)
    {
        using var query = (ISearchThreadListQuery)Source.Open(view);
        var items = new List<ThreadSummary>();
        ThreadListPage page = await query.LoadMoreAsync(pageSize, Token);
        items.AddRange(page.Items);
        while (page.HasMore)
        {
            page = await query.LoadMoreAsync(pageSize, Token);
            items.AddRange(page.Items);
        }

        return new SearchOutcome(items, query.Status);
    }

    public Task<SearchOutcome> SearchAsync(string query) => SearchAsync(Everywhere(query));

    /// <summary>所有帳號的所有郵件中符合的討論串，依結果的順序。</summary>
    public async Task<long[]> ThreadsAsync(string query, MailboxView? scope = null)
    {
        SearchOutcome outcome = await SearchAsync((scope ?? new MailboxView(MailboxViewKind.AllMail)) with { SearchText = query });
        Assert.True(outcome.Status.State == SearchResultState.Completed, $"«{query}» was {outcome.Status.State}: {string.Join(", ", outcome.Status.Parse?.Errors ?? [])}");
        return outcome.Ids;
    }

    public void Dispose()
    {
        Storage.Dispose();
        Directory.Delete(_scratch, recursive: true);
    }

    private void Place(IWriteTransaction transaction, MessageId message, FolderId folder, PlacementFlagSet flags)
    {
        long uid = ++_uid;
        _uids[(message, folder)] = uid;
        Store.UpsertPlacement(transaction, message, folder, 1, uid, flags);
    }
}

/// <summary>讀取端的包裝：查詢的委派執行期間 <see cref="InQuery"/> 為真，交易的開始與提交不算。</summary>
internal sealed class MarkingReader(IStorageReader inner) : IStorageReader
{
    public bool InQuery { get; private set; }

    public Task<T> ReadAsync<T>(Func<Microsoft.Data.Sqlite.SqliteConnection, Microsoft.Data.Sqlite.SqliteTransaction, T> query, CancellationToken cancellationToken = default) =>
        inner.ReadAsync(
            (connection, transaction) =>
            {
                InQuery = true;
                try
                {
                    return query(connection, transaction);
                }
                finally
                {
                    InQuery = false;
                }
            },
            cancellationToken);
}

/// <summary>計時器與時間戳記取自手動前進的時間，本機時區固定。</summary>
internal sealed class ZonedTime(ManualTimeProvider inner, TimeZoneInfo zone) : TimeProvider
{
    public override TimeZoneInfo LocalTimeZone => zone;

    public override long TimestampFrequency => inner.TimestampFrequency;

    public override DateTimeOffset GetUtcNow() => inner.GetUtcNow();

    public override long GetTimestamp() => inner.GetTimestamp();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        inner.CreateTimer(callback, state, dueTime, period);
}

/// <summary>
/// 測試用的簡繁通用：以固定的對照表把簡體詞換成台灣用語。功能關閉時沒有版本、不正規化。
/// </summary>
internal sealed class TestNormalizer : ISearchTextNormalizer
{
    private static readonly (string Simplified, string Taiwan)[] Map = [("软件", "軟體"), ("设计", "設計"), ("张", "張"), ("报告", "報告")];

    public bool Enabled { get; set; }

    public string? VariantsVersion => Enabled ? "test-1" : null;

    public event EventHandler? VersionChanged;

    public string? Normalize(string text)
    {
        if (!Enabled)
        {
            return null;
        }

        string result = text;
        foreach ((string simplified, string taiwan) in Map)
        {
            result = result.Replace(simplified, taiwan, StringComparison.Ordinal);
        }

        return result == text ? null : result;
    }

    /// <summary>開啟或關閉功能並通知版本改變。</summary>
    public void Switch(bool enabled)
    {
        Enabled = enabled;
        VersionChanged?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>測試用的索引進度：由測試設定並通知。</summary>
internal sealed class FakeIndexStatus : ISearchIndexStatus
{
    public SearchIndexProgress Current { get; private set; }

    public event EventHandler? Changed;

    public void Report(SearchIndexProgress progress)
    {
        Current = progress;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
