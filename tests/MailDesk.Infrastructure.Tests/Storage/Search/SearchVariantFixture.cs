using System.Text;
using Dapper;
using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Conversion;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Lists;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;
using MailDesk.Infrastructure.Tests.Conversion;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Storage.Search;

/// <summary>
/// 簡繁通用的測試環境：<see cref="TestStorage"/> 依序登錄郵件儲存、全文索引、變體索引與一個可以設定為失敗的參與者；
/// 顯示設定、正規化器與變體的背景工作都是產品的實作，轉換引擎是替身；本機搜尋經由產品的清單來源。
/// </summary>
/// <remarks>
/// 顯示設定不訂閱變更集（測試以 <see cref="DisplayConversionService.SetAccountModeAsync"/> 直接重新讀取帳號覆寫），
/// 所以沒有背景的讀取與測試的寫入同時使用唯一的連線。
/// </remarks>
internal sealed class SearchVariantFixture : IDisposable
{
    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));
    private long _uid;
    private int _messages;

    static SearchVariantFixture() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <param name="converter">轉換引擎；預設是 <see cref="FakeChineseConverter"/>。</param>
    /// <param name="writer">變體的背景工作使用的寫入者；預設是測試的儲存本身。</param>
    public SearchVariantFixture(IChineseConverter? converter = null, Func<TestStorage, IStorageWriter>? writer = null)
    {
        Directory.CreateDirectory(_scratch);
        Time = new ManualTime(MailFixture.Start);
        Store = new MailStore(Time);
        Content = new ContentStore(Path.Combine(_scratch, "content"), NullLogger<ContentStore>.Instance);
        Index = new SearchIndex(Content);
        State = new SearchNormalizationState();
        Storage = new TestStorage(Store, Index, new SearchVariantIndex(State), Failing);
        Converter = converter ?? new FakeChineseConverter();
        Display = new DisplayConversionService(new MemorySettingsStore(), Converter, NullLogger<DisplayConversionService>.Instance, Storage, Storage);
        Normalizer = new ChineseSearchTextNormalizer(Display, Converter, State);
        Backfill = new SearchVariantBackfill(new SearchIndex(Content), writer?.Invoke(Storage) ?? Storage, Normalizer, NullLogger<SearchVariantBackfill>.Instance, IndexStatus);
        Source = new ThreadListSource(Storage, Storage, new ManualTimeProvider(MailFixture.Start), NullLogger<ThreadListSource>.Instance, Normalizer, Backfill);
    }

    public ManualTime Time { get; }

    public MailStore Store { get; }

    public ContentStore Content { get; }

    public SearchIndex Index { get; }

    public SearchNormalizationState State { get; }

    /// <summary>排在變體索引之後的參與者；設定為失敗時整個交易回復。</summary>
    public FailingParticipant Failing { get; } = new();

    public TestStorage Storage { get; }

    public IChineseConverter Converter { get; }

    /// <summary>轉換引擎是預設的替身時的它。</summary>
    public FakeChineseConverter Fake => (FakeChineseConverter)Converter;

    public DisplayConversionService Display { get; }

    public ChineseSearchTextNormalizer Normalizer { get; }

    /// <summary>全文索引補上的進度（由測試設定），合併進變體的背景工作的進度。</summary>
    public FakeIndexStatus IndexStatus { get; } = new();

    public SearchVariantBackfill Backfill { get; }

    public ThreadListSource Source { get; }

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    public Task<T> WriteAsync<T>(Func<IWriteTransaction, T> work) =>
        Storage.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, work, Token);

    public Task WriteAsync(Action<IWriteTransaction> work) =>
        Storage.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, work, Token);

    /// <summary>新增帳號與它的收件匣。</summary>
    public async Task<(AccountId Account, FolderId Inbox)> AccountAsync(string address = "me@example.com")
    {
        AccountId account = await WriteAsync(t => Store.AddAccount(t, new NewAccount(address, "Me", AccountProvider.Imap)));
        FolderId inbox = await WriteAsync(t => Store.UpsertCollection(t, account, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox));
        return (account, inbox);
    }

    /// <summary>在一個交易中寫入郵件、放入資料夾，有內文時同時參照已寫入內容檔案區的內文（就像同步下載了它）。</summary>
    public async Task<MessageId> DeliverAsync(AccountId account, FolderId folder, string subject, string? body = null, params string[] attachments)
    {
        int n = Interlocked.Increment(ref _messages);
        var parts = new List<MessagePart>();
        if (body is not null)
        {
            parts.Add(new MessagePart("1", "text/plain", PartRole.Body) { Charset = "utf-8" });
        }

        for (int i = 0; i < attachments.Length; i++)
        {
            parts.Add(new MessagePart((i + 2).ToString(System.Globalization.CultureInfo.InvariantCulture), "application/octet-stream", PartRole.Attachment) { FileName = attachments[i] });
        }

        DateTimeOffset received = MailFixture.Start.AddMinutes(n);
        var message = new IncomingMessage
        {
            MessageIdHeader = $"<v{n}@example.com>",
            Subject = subject,
            Addresses = new MessageAddresses { From = [new EmailAddress(null, "sender@example.com")], To = [new EmailAddress(null, "me@example.com")] },
            Date = received,
            ReceivedAt = received,
            Parts = parts,
        };
        StoredContent? content = body is null ? null : await Content.WriteAsync(Encoding.UTF8.GetBytes(body), Token);
        return await WriteAsync(t =>
        {
            StoredMessage stored = Store.WriteMessage(t, account, message);
            Store.UpsertPlacement(t, stored.Id, folder, 1, ++_uid, PlacementFlagSet.Seen);
            if (content is { } written)
            {
                Store.WritePartContent(t, stored.Id, "1", written.Hash.Value, written.Length);
            }

            return stored.Id;
        });
    }

    /// <summary>所有帳號的所有郵件中符合的討論串的主旨，依結果的順序；查詢必須完成。</summary>
    public async Task<string[]> SubjectsAsync(string query)
    {
        using var search = (ISearchThreadListQuery)Source.Open(new MailboxView(MailboxViewKind.AllMail) { SearchText = query });
        var items = new List<ThreadSummary>();
        ThreadListPage page = await search.LoadMoreAsync(100, Token);
        items.AddRange(page.Items);
        while (page.HasMore)
        {
            page = await search.LoadMoreAsync(100, Token);
            items.AddRange(page.Items);
        }

        Assert.True(search.Status.State == SearchResultState.Completed, $"«{query}» was {search.Status.State}");
        return [.. items.Select(item => item.Subject).Order(StringComparer.Ordinal)];
    }

    /// <summary>每封郵件的索引狀態，依郵件識別碼由小到大。</summary>
    public IndexState[] IndexStates() =>
        [.. Storage.Connection.Query<IndexState>("SELECT message_id AS Message, index_version AS Version, body_indexed AS BodyIndexed, variants_version AS Variants FROM search_document ORDER BY message_id")];

    public string? VariantsVersion(MessageId message) =>
        Storage.Connection.QuerySingle<string?>("SELECT variants_version FROM search_document WHERE message_id = @id", new { id = message.Value });

    /// <summary>兩個變體索引中有列的郵件，由小到大。</summary>
    public long[] VariantRows() =>
        [.. Storage.Connection.Query<long>("SELECT rowid FROM search_variant_unigram UNION SELECT rowid FROM search_variant_trigram ORDER BY 1")];

    /// <summary>以 fts5vocab 列出兩個主要索引中每個詞元的每次出現。</summary>
    public List<(string Term, long Message, string Column, long Offset)> MainTokens() => Tokens("search_unigram", "search_trigram");

    /// <summary>以 fts5vocab 列出兩個變體索引中每個詞元的每次出現。</summary>
    public List<(string Term, long Message, string Column, long Offset)> VariantTokens() => Tokens("search_variant_unigram", "search_variant_trigram");

    /// <summary>一封郵件在變體索引的 unigram 中某個欄位的詞元，依位置。</summary>
    public string VariantText(MessageId message, string column) =>
        string.Concat(VariantTokens().Where(t => t.Term.StartsWith("u:", StringComparison.Ordinal) && t.Message == message.Value && t.Column == column).OrderBy(t => t.Offset).Select(t => t.Term[2..]));

    /// <summary>在寫入路徑之外清除所有變體與變體版本（模擬從頭補上）。</summary>
    public Task ForgetVariantsAsync() =>
        Storage.ExecuteAsync(
            WritePriority.Background,
            ChangeOrigin.Maintenance,
            t =>
            {
                SearchFixture.Execute(t, "INSERT INTO search_variant_unigram (search_variant_unigram) VALUES ('delete-all')");
                SearchFixture.Execute(t, "INSERT INTO search_variant_trigram (search_variant_trigram) VALUES ('delete-all')");
                SearchFixture.Execute(t, "UPDATE search_document SET variants_version = NULL");
            },
            Token);

    public void Dispose()
    {
        Backfill.Dispose();
        Normalizer.Dispose();
        Display.Dispose();
        Storage.Dispose();
        Directory.Delete(_scratch, recursive: true);
    }

    private List<(string Term, long Message, string Column, long Offset)> Tokens(string unigram, string trigram)
    {
        Storage.Connection.Execute(
            $"""
            CREATE VIRTUAL TABLE IF NOT EXISTS temp.{unigram}_instances USING fts5vocab(main, {unigram}, instance);
            CREATE VIRTUAL TABLE IF NOT EXISTS temp.{trigram}_instances USING fts5vocab(main, {trigram}, instance);
            """);
        return
        [
            .. Storage.Connection.Query<(string, long, string, long)>(
                $"""
                SELECT 'u:' || term, doc, col, "offset" FROM temp.{unigram}_instances
                UNION ALL
                SELECT 't:' || term, doc, col, "offset" FROM temp.{trigram}_instances
                ORDER BY 1, 2, 3, 4
                """),
        ];
    }
}

/// <summary>可以設定為失敗的交易參與者：<see cref="Fail"/> 時在提交前擲出例外，整個交易回復。</summary>
internal sealed class FailingParticipant : ITransactionParticipant
{
    public bool Fail { get; set; }

    public void BeforeCommit(IWriteTransaction transaction)
    {
        if (Fail)
        {
            throw new InvalidOperationException("The transaction fails on purpose.");
        }
    }
}

/// <summary>
/// 載入由測試控制的替身引擎：請求載入之後一直是尚未載入，直到測試呼叫 <see cref="CompleteLoad"/>；
/// 轉換的規則與 <see cref="FakeChineseConverter"/> 相同。真正的引擎在尚未載入時的轉換會等待載入，所以記下這種呼叫。
/// </summary>
internal sealed class ManualLoadConverter : IChineseConverter
{
    private readonly FakeChineseConverter _inner = new();
    private readonly TaskCompletionSource<ChineseConverterStatus> _load = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _loadRequests;
    private int _convertsBeforeLoad;
    private volatile bool _loaded;

    public event EventHandler? StatusChanged;

    public ChineseConverterStatus Status => _loaded ? _inner.Status : ChineseConverterStatus.NotLoaded;

    /// <summary>請求載入的次數。</summary>
    public int LoadRequests => Volatile.Read(ref _loadRequests);

    /// <summary>尚未載入時被要求轉換的次數（真正的引擎會在那裡等待載入）。</summary>
    public int ConvertsBeforeLoad => Volatile.Read(ref _convertsBeforeLoad);

    public IReadOnlyList<(string Text, ChineseConversionMode Mode)> Calls => _inner.Calls;

    public ChineseConversionResult Convert(string text, ChineseConversionMode mode)
    {
        if (mode != ChineseConversionMode.Off && !_loaded)
        {
            Interlocked.Increment(ref _convertsBeforeLoad);
            return new ChineseConversionResult(text, false);
        }

        return _inner.Convert(text, mode);
    }

    public Task<ChineseConverterStatus> EnsureLoadedAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _loadRequests);
        return _load.Task.WaitAsync(cancellationToken);
    }

    public Task<ChineseConverterStatus> RetryAsync(CancellationToken cancellationToken) => EnsureLoadedAsync(cancellationToken);

    /// <summary>完成載入並通知（就像引擎在它的背景執行緒上載入完成）。</summary>
    public void CompleteLoad()
    {
        _inner.EnsureLoadedAsync(CancellationToken.None).GetAwaiter().GetResult();
        _loaded = true;
        StatusChanged?.Invoke(this, EventArgs.Empty);
        _load.TrySetResult(Status);
    }
}

/// <summary>
/// 寫入者的包裝：每個背景優先級的請求之前，先執行一個排入的動作（例如同步寫入一封郵件），
/// 讓增量的寫入確定地穿插在變體的批次之間。
/// </summary>
internal sealed class InterleavingWriter(IStorageWriter inner) : IStorageWriter
{
    public Queue<Func<Task>> BeforeBackground { get; } = new();

    public async Task<T> ExecuteAsync<T>(WritePriority priority, ChangeOrigin origin, Func<IWriteTransaction, T> work, CancellationToken cancellationToken = default)
    {
        if (priority == WritePriority.Background && BeforeBackground.TryDequeue(out Func<Task>? action))
        {
            await action();
        }

        return await inner.ExecuteAsync(priority, origin, work, cancellationToken);
    }
}
