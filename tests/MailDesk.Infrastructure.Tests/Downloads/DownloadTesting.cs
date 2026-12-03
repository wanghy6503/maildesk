using System.Text;
using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Downloads;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit.Encodings;

namespace MailDesk.Infrastructure.Tests.Downloads;

/// <summary>測試郵件的一個 MIME 部分：解碼後的內容與伺服器上的傳輸編碼。</summary>
/// <param name="Section">部分編號。</param>
/// <param name="ContentType">內容類型。</param>
/// <param name="Role">角色。</param>
/// <param name="Content">解碼後的內容。</param>
internal sealed record FakePart(string Section, string ContentType, PartRole Role, byte[] Content)
{
    public string? TransferEncoding { get; init; }

    public string? Charset { get; init; }

    public string? FileName { get; init; }

    /// <summary>資料庫記錄的大小；預設是解碼後的位元組數。</summary>
    public long? Size { get; init; }

    /// <summary>伺服器上依傳輸編碼編碼後的位元組。</summary>
    public byte[] Encoded => TransferEncoding switch
    {
        "base64" => Encoding.ASCII.GetBytes(Convert.ToBase64String(Content, Base64FormattingOptions.InsertLineBreaks)),
        "quoted-printable" => QuotedPrintable(Content),
        _ => Content,
    };

    public static FakePart Text(string section, string text, string charset = "utf-8", string? transferEncoding = "quoted-printable") =>
        new(section, "text/plain", PartRole.Body, CharsetEncoding(charset).GetBytes(text)) { Charset = charset, TransferEncoding = transferEncoding };

    public static FakePart Bytes(string section, PartRole role, int length, int seed, string contentType = "application/octet-stream") =>
        new(section, contentType, role, Random(length, seed)) { TransferEncoding = "base64", FileName = role == PartRole.Attachment ? $"file-{seed}.bin" : null };

    public static byte[] Random(int length, int seed)
    {
        byte[] bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    public static Encoding CharsetEncoding(string charset) =>
        charset == "utf-8" ? Encoding.UTF8 : CodePagesEncodingProvider.Instance.GetEncoding(charset == "x-gbk" ? "gb18030" : charset)!;

    public MessagePart ToMessagePart() =>
        new(Section, ContentType, Role) { Charset = Charset, FileName = FileName, Size = Size ?? Content.Length, TransferEncoding = TransferEncoding };

    private static byte[] QuotedPrintable(byte[] content)
    {
        var encoder = new QuotedPrintableEncoder();
        byte[] output = new byte[encoder.EstimateOutputLength(content.Length)];
        int length = encoder.Flush(content, 0, content.Length, output);
        return output[..length];
    }
}

/// <summary>
/// 記憶體中的 IMAP 伺服器：資料夾的世代與每封郵件各部分（以及完整原始內容）的原始位元組。
/// 記錄收到的命令；下載以 1 MB 的區段寫入，每段之後可以由測試介入（例如阻擋以測試取消）。
/// </summary>
internal sealed class FakeMailServer
{
    public const int ChunkSize = 1024 * 1024;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, (uint Validity, Dictionary<uint, Dictionary<string, byte[]>> Messages)> _folders = new(StringComparer.Ordinal);
    private readonly List<string> _transcript = [];

    /// <summary>每段寫入後呼叫：部分編號與累計的位元組數。</summary>
    public Func<string, long, CancellationToken, Task>? AfterChunk { get; set; }

    public IReadOnlyList<string> Transcript
    {
        get
        {
            lock (_gate)
            {
                return [.. _transcript];
            }
        }
    }

    /// <summary>下載過的 (UID, 部分編號)，依順序。</summary>
    public IReadOnlyList<string> Fetches => [.. Transcript.Where(line => line.StartsWith("FETCH", StringComparison.Ordinal))];

    public void AddFolder(string path, uint validity)
    {
        lock (_gate)
        {
            _folders[path] = (validity, []);
        }
    }

    public void RemoveFolder(string path)
    {
        lock (_gate)
        {
            _folders.Remove(path);
        }
    }

    public void SetValidity(string path, uint validity)
    {
        lock (_gate)
        {
            _folders[path] = (validity, _folders[path].Messages);
        }
    }

    public void Put(string path, uint uid, Dictionary<string, byte[]> sections)
    {
        lock (_gate)
        {
            _folders[path].Messages[uid] = sections;
        }
    }

    public void Remove(string path, uint uid)
    {
        lock (_gate)
        {
            _folders[path].Messages.Remove(uid);
        }
    }

    public IDownloadSession OpenSession() => new Session(this);

    private void Record(string line)
    {
        lock (_gate)
        {
            _transcript.Add(line);
        }
    }

    private sealed class Session(FakeMailServer server) : IDownloadSession
    {
        private string? _examined;

        public Task<uint> ExamineAsync(string folderPath, CancellationToken cancellationToken)
        {
            server.Record($"EXAMINE {folderPath}");
            lock (server._gate)
            {
                if (!server._folders.TryGetValue(folderPath, out var folder))
                {
                    throw new MailErrorException(new MailError(MailErrorReason.FolderMissing, "EXAMINE NO [NONEXISTENT]"));
                }

                _examined = folderPath;
                return Task.FromResult(folder.Validity);
            }
        }

        public async Task DownloadAsync(uint uid, string section, Stream destination, IProgress<long>? progress, CancellationToken cancellationToken)
        {
            server.Record($"FETCH {uid} BODY.PEEK[{section}]");
            byte[]? content;
            lock (server._gate)
            {
                content = _examined is not null && server._folders.TryGetValue(_examined, out var folder) && folder.Messages.TryGetValue(uid, out var sections)
                    ? sections.GetValueOrDefault(section)
                    : null;
            }

            if (content is null)
            {
                throw new MailErrorException(new MailError(MailErrorReason.MessageMissing, "UID FETCH returned nothing"));
            }

            long offset = 0;
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                int length = (int)Math.Min(ChunkSize, content.Length - offset);
                await destination.WriteAsync(content.AsMemory((int)offset, length), cancellationToken);
                offset += length;
                progress?.Report(offset);
                if (server.AfterChunk is { } after)
                {
                    await after(section, offset, cancellationToken);
                }
            }
            while (offset < content.Length);
        }
    }
}

/// <summary>測試中下載入口的狀態。</summary>
internal enum GatewayMode
{
    Online,

    /// <summary>無法建立連線：工作以網路類的錯誤失敗。</summary>
    Offline,

    /// <summary>帳號的同步執行者沒有在執行。</summary>
    Unavailable,
}

/// <summary>
/// 與同步執行者的下載佇列相同的排隊規則（互動優先於預抓，同一優先級依排入的順序，一次執行一個），連到記憶體中的伺服器。
/// 可以暫停執行，讓測試先排入多個工作再觀察執行的順序。
/// </summary>
internal sealed class FakeDownloadGateway(FakeMailServer server) : IDownloadGateway
{
    private readonly Lock _gate = new();
    private readonly List<Item> _queue = [];
    private readonly List<DownloadPriority> _executed = [];
    private TaskCompletionSource _released = Released();
    private long _sequence;
    private bool _pumping;

    public GatewayMode Mode { get; set; } = GatewayMode.Online;

    /// <summary>設定時，建立下載連線以這個原因失敗（例如密碼被拒）；每個開始執行的工作都算一次連線的嘗試。</summary>
    public MailErrorReason? ConnectionFailure { get; set; }

    /// <summary>開始執行的工作數，也就是沒有現成的連線時建立連線的嘗試次數。</summary>
    public int ConnectionAttempts => Executed.Count;

    /// <summary>排隊中、尚未執行的工作數。</summary>
    public int Queued
    {
        get
        {
            lock (_gate)
            {
                return _queue.Count;
            }
        }
    }

    /// <summary>執行過的工作的優先級，依執行的順序。</summary>
    public IReadOnlyList<DownloadPriority> Executed
    {
        get
        {
            lock (_gate)
            {
                return [.. _executed];
            }
        }
    }

    /// <summary>之後不再開始新的工作，直到 <see cref="Release"/>。</summary>
    public void Hold()
    {
        lock (_gate)
        {
            _released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public void Release()
    {
        lock (_gate)
        {
            _released.TrySetResult();
        }
    }

    public Task<T> RunAsync<T>(AccountId account, DownloadPriority priority, Func<IDownloadSession, CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            _queue.Add(new Item(priority, ++_sequence, async () =>
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    completion.TrySetCanceled(cancellationToken);
                    return;
                }

                if (ConnectionFailure is { } reason)
                {
                    completion.TrySetException(new MailErrorException(new MailError(reason, "test connection refused")));
                    return;
                }

                switch (Mode)
                {
                    case GatewayMode.Offline:
                        completion.TrySetException(new MailErrorException(new MailError(MailErrorReason.Unreachable, "test network is down")));
                        return;
                    case GatewayMode.Unavailable:
                        completion.TrySetException(new DownloadUnavailableException());
                        return;
                }

                try
                {
                    completion.TrySetResult(await work(server.OpenSession(), cancellationToken));
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    completion.TrySetCanceled(cancellationToken);
                }
#pragma warning disable CA1031 // 工作的例外原樣交給呼叫端
                catch (Exception exception)
#pragma warning restore CA1031
                {
                    completion.TrySetException(exception);
                }
            }));

            if (!_pumping)
            {
                _pumping = true;
                _ = Task.Run(PumpAsync, CancellationToken.None);
            }
        }

        return completion.Task;
    }

    private static TaskCompletionSource Released()
    {
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        released.SetResult();
        return released;
    }

    private async Task PumpAsync()
    {
        while (true)
        {
            Task released;
            lock (_gate)
            {
                released = _released.Task;
            }

            await released;
            Item? next;
            lock (_gate)
            {
                next = _queue.OrderBy(item => item.Priority).ThenBy(item => item.Sequence).FirstOrDefault();
                if (next is null)
                {
                    _pumping = false;
                    return;
                }

                _queue.Remove(next);
                _executed.Add(next.Priority);
            }

            await next.Run();
        }
    }

    private sealed record Item(DownloadPriority Priority, long Sequence, Func<Task> Run);
}

/// <summary>
/// 下載的測試環境：暫存目錄中真正的郵件資料庫（單一寫入者、郵件儲存、全文索引）與內容檔案區、記憶體中的伺服器與下載入口，
/// 以及一個帳號與它的收件匣、封存、草稿、垃圾郵件、垃圾桶資料夾（伺服器上的世代都是 1）。
/// </summary>
internal sealed class DownloadFixture : IAsyncDisposable
{
    public static readonly DateTimeOffset Now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly StorageScratch _scratch = new();
    private readonly Dictionary<string, FolderId> _folders = new(StringComparer.Ordinal);
    private int _messages;

    public DownloadFixture()
    {
        _scratch.Runner(StorageSchema.Migrations).Migrate();
        Store = new MailStore(Time);
        Content = new ContentStore(ContentDirectory, NullLogger<ContentStore>.Instance);
        Writer = _scratch.Writer(TimeProvider.System, null, Store, new SearchIndex(Content));
        Reader = _scratch.Reader();
        Gateway = new FakeDownloadGateway(Server);
        Downloader = new MessageContentDownloader(Gateway, Reader, Writer, Store, Content, new BodyTextDecoder(NullLogger<BodyTextDecoder>.Instance), NullLogger<MessageContentDownloader>.Instance);
    }

    public ManualTimeProvider Time { get; } = new(Now);

    public MailStore Store { get; }

    public ContentStore Content { get; }

    public StorageWriter Writer { get; }

    public StorageReader Reader { get; }

    public FakeMailServer Server { get; } = new();

    public FakeDownloadGateway Gateway { get; }

    public MessageContentDownloader Downloader { get; }

    public AccountId Account { get; private set; }

    public string ContentDirectory => Path.Combine(_scratch.Root, "content");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static async Task<DownloadFixture> CreateAsync()
    {
        var fixture = new DownloadFixture();
        await fixture.InitializeAsync();
        return fixture;
    }

    public FolderId Folder(string path) => _folders[path];

    /// <summary>
    /// 寫入一封郵件與它的副本（伺服器上同一個資料夾、同一個 UID 也有這封郵件），就像同步寫入的新郵件：所有部分都還沒下載。
    /// </summary>
    /// <param name="parts">MIME 部分。</param>
    /// <param name="received">收信時間；預設是現在。</param>
    /// <param name="flags">副本的旗標。</param>
    /// <param name="copies">副本的資料夾與 UID；預設是收件匣中的下一個 UID。</param>
    public async Task<MessageId> AddAsync(FakePart[] parts, DateTimeOffset? received = null, PlacementFlagSet flags = PlacementFlagSet.None, params (string Path, uint Uid)[] copies)
    {
        int number = ++_messages;
        if (copies.Length == 0)
        {
            copies = [("INBOX", (uint)number)];
        }

        var message = new IncomingMessage
        {
            MessageIdHeader = $"<message-{number}@example.com>",
            Subject = $"Message {number}",
            Addresses = new MessageAddresses { From = [new EmailAddress(null, "alice@example.com")], To = [new EmailAddress(null, "me@example.com")] },
            Date = received ?? Now,
            ReceivedAt = received ?? Now,
            Size = Raw(number, parts).Length,
            Parts = [.. parts.Select(p => p.ToMessagePart())],
        };
        MessageId id = await Writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            transaction =>
            {
                StoredMessage stored = Store.WriteMessage(transaction, Account, message);
                foreach ((string path, uint uid) in copies)
                {
                    Store.UpsertPlacement(transaction, stored.Id, Folder(path), 1, uid, flags);
                }

                return stored.Id;
            },
            Token);

        foreach ((string path, uint uid) in copies)
        {
            PutOnServer(path, uid, number, parts);
        }

        return id;
    }

    /// <summary>伺服器上這封郵件的完整原始內容。</summary>
    public static byte[] Raw(int number, FakePart[] parts) =>
        [.. Encoding.ASCII.GetBytes($"Message-ID: <message-{number}@example.com>\r\n\r\n"), .. parts.SelectMany(p => p.Encoded)];

    public void PutOnServer(string path, uint uid, int number, FakePart[] parts)
    {
        Dictionary<string, byte[]> sections = parts.ToDictionary(p => p.Section, p => p.Encoded, StringComparer.Ordinal);
        sections[string.Empty] = Raw(number, parts);
        Server.Put(path, uid, sections);
    }

    public Task<List<T>> QueryAsync<T>(string sql, object? parameters = null) =>
        Reader.ReadAsync((connection, transaction) => connection.Query<T>(sql, parameters, transaction).AsList(), Token);

    public async Task<long> DownloadStateAsync(MessageId message) =>
        (await QueryAsync<long>("SELECT download_state FROM message WHERE id = @Id", new { Id = message.Value })).Single();

    public async Task<string?> SnippetAsync(MessageId message) =>
        (await QueryAsync<string?>("SELECT snippet FROM message WHERE id = @Id", new { Id = message.Value })).Single();

    /// <summary>部分的內容檔案的位元組；尚未下載時為 <see langword="null"/>。</summary>
    public async Task<byte[]?> PartContentAsync(MessageId message, string section)
    {
        string? hash = (await QueryAsync<string?>("SELECT content_hash FROM message_part WHERE message_id = @Id AND section = @Section", new { Id = message.Value, Section = section })).Single();
        return hash is null ? null : await File.ReadAllBytesAsync(Path.Combine(ContentDirectory, hash[..2], hash), Token);
    }

    /// <summary>已下載的部分編號。</summary>
    public async Task<List<string>> DownloadedSectionsAsync(MessageId message) =>
        await QueryAsync<string>("SELECT section FROM message_part WHERE message_id = @Id AND content_hash IS NOT NULL ORDER BY section", new { Id = message.Value });

    /// <summary>內容檔案區中所有的檔案（含暫存檔），相對路徑。</summary>
    public IReadOnlyList<string> ContentFiles() =>
        Directory.Exists(ContentDirectory)
            ? [.. Directory.EnumerateFiles(ContentDirectory, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(ContentDirectory, f))]
            : [];

    public async ValueTask DisposeAsync()
    {
        Writer.Dispose();
        Reader.Dispose();
        await Task.Yield();
        _scratch.Dispose();
    }

    private async Task InitializeAsync()
    {
        Account = await Writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction => Store.AddAccount(transaction, new NewAccount("me@example.com", "Me", AccountProvider.Imap)),
            Token);
        foreach ((string path, CollectionRole role) in new[]
        {
            ("INBOX", CollectionRole.Inbox),
            ("Archive", CollectionRole.Archive),
            ("Drafts", CollectionRole.Drafts),
            ("Junk", CollectionRole.Junk),
            ("Trash", CollectionRole.Trash),
        })
        {
            _folders[path] = await Writer.ExecuteAsync(
                WritePriority.Sync,
                ChangeOrigin.Sync,
                transaction => Store.UpsertCollection(transaction, Account, CollectionKind.Folder, path, "/", role),
                Token);
            Server.AddFolder(path, 1);
        }
    }
}
