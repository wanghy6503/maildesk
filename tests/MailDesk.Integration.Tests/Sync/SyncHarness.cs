using System.Text.RegularExpressions;
using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Accounts;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Protocols;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Storage.Recipients;
using MailDesk.Infrastructure.Storage.Search;
using MailDesk.Infrastructure.Sync;
using MailDesk.Integration.Tests.Protocols;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Proxy;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;

namespace MailDesk.Integration.Tests.Sync;

/// <summary>
/// 同步執行者的整合測試環境：一個 Dovecot 帳號、架在前面的故障注入代理（記錄逐字稿、隱藏能力），可選的命令改寫中繼，
/// 暫存目錄中真正的郵件資料庫（單一寫入者、郵件儲存、全文索引、收件者歷史）與內容檔案區，以及同步執行者。
/// 建立時呼叫 <see cref="MimeStartup.Configure"/>，它改變整個程序的 MimeKit 預設值，所以使用它的測試類別屬於
/// 不與其他測試平行執行的集合，釋放時還原。
/// </summary>
internal sealed partial class SyncHarness : IAsyncDisposable
{
    /// <summary>等待同步結果的上限；只界定失敗，通過的測試不會等到它。</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);

    private static readonly string[] ReadCommands =
    [
        "CAPABILITY", "AUTHENTICATE", "LOGIN", "ID", "ENABLE", "NAMESPACE", "LIST", "STATUS", "EXAMINE", "NOOP", "IDLE",
        "UID FETCH", "UID SEARCH", "FETCH", "LOGOUT",
    ];

    private static readonly string[] WriteCommands =
    [
        "SELECT", "STORE", "UID STORE", "EXPUNGE", "UID EXPUNGE", "COPY", "UID COPY", "MOVE", "UID MOVE", "APPEND",
        "CREATE", "DELETE", "RENAME", "SUBSCRIBE", "UNSUBSCRIBE",
    ];

    private readonly DovecotFixture _fixture;
    private readonly int _previousHeaderLimit;
    private readonly Lock _gate = new();
    private readonly List<AccountSyncStatus> _statuses = [];
    private readonly ITransactionParticipant[] _participants;
    private CancellationTokenSource? _stop;
    private Task? _run;

    private SyncHarness(
        DovecotFixture fixture,
        ImapTestAccount account,
        TimeProvider time,
        FaultProxy proxy,
        CommandRewriter? rewriter,
        string root,
        int previousHeaderLimit,
        ITransactionParticipant[] participants)
    {
        _participants = participants;
        _fixture = fixture;
        _previousHeaderLimit = previousHeaderLimit;
        Account = account;
        Time = time;
        Proxy = proxy;
        Rewriter = rewriter;
        Root = root;
    }

    public ImapTestAccount Account { get; }

    public TimeProvider Time { get; }

    public ManualClock? Clock => Time as ManualClock;

    public FaultProxy Proxy { get; }

    public CommandRewriter? Rewriter { get; }

    public string Root { get; }

    public StorageWriter Writer { get; private set; } = null!;

    public StorageReader Reader { get; private set; } = null!;

    public MailStore Store { get; private set; } = null!;

    /// <summary>操作日誌的寫入端；測試以它建立意圖，執行者以它送出並寫回結果。</summary>
    public OperationLog Operations { get; private set; } = null!;

    public ContentStore Content { get; private set; } = null!;

    public AccountId AccountId { get; private set; }

    public SwitchablePasswordSource Credentials { get; private set; } = null!;

    public CountingSessionFactory Sessions { get; private set; } = null!;

    public MailSyncDependencies Dependencies { get; private set; } = null!;

    /// <summary>作業系統回報的網路可用性（測試切換）。</summary>
    public TestNetwork Network { get; } = new();

    public AccountSyncActor? Actor { get; private set; }

    /// <summary>最近一次發布的狀態。</summary>
    public AccountSyncStatus? Status
    {
        get
        {
            lock (_gate)
            {
                return _statuses.Count > 0 ? _statuses[^1] : null;
            }
        }
    }

    /// <summary>發布過的所有狀態。</summary>
    public IReadOnlyList<AccountSyncStatus> Statuses
    {
        get
        {
            lock (_gate)
            {
                return [.. _statuses];
            }
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <param name="fixture">Dovecot。</param>
    /// <param name="time">同步執行者與郵件儲存的時間來源；預設是系統時鐘。</param>
    /// <param name="connection">連線的期限（測試可以縮短）。</param>
    /// <param name="account">沿用的 Dovecot 帳號；預設建立新的。</param>
    /// <param name="withRewriter">在代理前面架一個命令改寫中繼。</param>
    /// <param name="hideCapabilities">代理隱藏的能力（必須在連線之前隱藏）。</param>
    /// <param name="participants">登錄在郵件儲存、全文索引與收件者歷史之後的其他交易參與者（例如記錄新到達郵件的規則參與者）。</param>
    public static async Task<SyncHarness> CreateAsync(
        DovecotFixture fixture,
        TimeProvider? time = null,
        MailConnectionOptions? connection = null,
        ImapTestAccount? account = null,
        bool withRewriter = false,
        string[]? hideCapabilities = null,
        ITransactionParticipant[]? participants = null)
    {
        // 與桌面程式相同，建立郵件用戶端之前完成 MIME 的設定；它改變整個程序的預設值，釋放時還原
        int previousHeaderLimit = ParserOptions.Default.MaxHeaderLength;
        MimeStartup.Configure();
        FaultProxy proxy = FaultProxy.Start(fixture.Server.Host, fixture.Server.Port, ProxyProtocol.Imap);
        if (hideCapabilities is { Length: > 0 })
        {
            proxy.HideCapabilities(hideCapabilities);
        }

        CommandRewriter? rewriter = withRewriter ? CommandRewriter.Start(proxy.Host, proxy.Port) : null;
        string root = Path.Combine(Path.GetTempPath(), "maildesk-sync-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var harness = new SyncHarness(fixture, account ?? fixture.CreateAccount(), time ?? TimeProvider.System, proxy, rewriter, root, previousHeaderLimit, participants ?? []);
        await harness.InitializeAsync(connection ?? new MailConnectionOptions(), existing: false);
        return harness;
    }

    /// <summary>
    /// 開啟一個已經存在的設定檔資料夾（例如還原管線產生的）：資料庫中必須恰好有一個帳號，屬於 <paramref name="account"/>。
    /// 不新增帳號、不改寫帳號的連線設定，所以執行者連到資料庫中記錄的位址；這個環境自己的代理不會被使用。釋放時刪除整個資料夾。
    /// </summary>
    public static async Task<SyncHarness> OpenAsync(
        DovecotFixture fixture,
        string root,
        ImapTestAccount account,
        TimeProvider? time = null,
        ITransactionParticipant[]? participants = null)
    {
        int previousHeaderLimit = ParserOptions.Default.MaxHeaderLength;
        MimeStartup.Configure();
        FaultProxy proxy = FaultProxy.Start(fixture.Server.Host, fixture.Server.Port, ProxyProtocol.Imap);
        var harness = new SyncHarness(fixture, account, time ?? TimeProvider.System, proxy, rewriter: null, root, previousHeaderLimit, participants ?? []);
        await harness.InitializeAsync(new MailConnectionOptions(), existing: true);
        return harness;
    }

    /// <summary>以新的實例啟動同步執行者（模擬重新啟動時，記憶體中的狀態都重新開始）。</summary>
    public AccountSyncActor StartActor()
    {
        Assert.Null(_run);
        _stop = new CancellationTokenSource();
        Actor = new AccountSyncActor(AccountId, Dependencies, Record);
        AccountSyncActor actor = Actor;
        CancellationToken stop = _stop.Token;
        _run = Task.Run(() => actor.RunAsync(stop), CancellationToken.None);
        return actor;
    }

    /// <summary>停止同步執行者並等待它結束：不再開始新的步驟，已排入寫入者的寫入照常完成。</summary>
    public async Task StopActorAsync()
    {
        if (_run is null)
        {
            return;
        }

        await _stop!.CancelAsync();
        Clock?.Advance(TimeSpan.FromSeconds(3));
        await _run.WaitAsync(Timeout, Token);
        await Actor!.DisposeAsync();
        _stop.Dispose();
        _stop = null;
        _run = null;
    }

    /// <summary>等待一個符合條件的狀態（包括已經發布過的最新狀態）。</summary>
    public async Task<AccountSyncStatus> WaitForAsync(Func<AccountSyncStatus, bool> condition, string description)
    {
        DateTime deadline = DateTime.UtcNow + Timeout;
        while (true)
        {
            if (Status is { } status && condition(status))
            {
                return status;
            }

            ThrowIfActorFailed();
            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for {description}; last status: {Status}");
            await Task.Delay(20, Token);
        }
    }

    /// <summary>等待一個條件成立（例如資料庫中出現某封郵件）；手動時鐘時每次檢查之間推進 <paramref name="advance"/>。</summary>
    public async Task WaitUntilAsync(Func<Task<bool>> condition, string description, TimeSpan? advance = null)
    {
        DateTime deadline = DateTime.UtcNow + Timeout;
        while (!await condition())
        {
            ThrowIfActorFailed();
            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for {description}; last status: {Status}");
            if (advance is { } step)
            {
                Clock?.Advance(step);
            }

            await Task.Delay(50, Token);
        }
    }

    /// <summary>等待第一次完成完整的一輪而且沒有待做的工作（回補完成）。</summary>
    public Task<AccountSyncStatus> WaitForSyncedAsync() =>
        WaitForAsync(status => status.State == AccountSyncState.Synced && status.LastFullRoundCompletedAt is not null, "the first completed sync");

    /// <summary>要求立即同步，等它完成而且沒有待做的工作。手動時鐘先前進一秒，讓完成的時間可以區分。</summary>
    public async Task<AccountSyncStatus> SyncNowAsync()
    {
        Clock?.Advance(TimeSpan.FromSeconds(1));
        DateTimeOffset requestedAt = Time.GetUtcNow();
        Actor!.SyncNow();
        return await WaitForAsync(
            status => status.State == AccountSyncState.Synced && status.LastFullRoundCompletedAt >= requestedAt,
            "a sync requested now");
    }

    /// <summary>以另一條直接連到伺服器的連線比對伺服器與資料庫。</summary>
    public async Task<IReadOnlyList<SyncDifference>> VerifyAsync()
    {
        var connector = new ImapConnector(new SwitchablePasswordSource(Account.Password), new MailConnectionOptions(), NullLoggerFactory.Instance);
        await using ImapSession session = await connector.ConnectAsync(
            ProtocolTestSupport.PasswordSettings(_fixture.Server.Host, _fixture.Server.Port, Account.UserName), Token);
        return await new SyncVerifier(Reader).VerifyAsync(AccountId, session, Token);
    }

    /// <summary>資料庫與伺服器完全一致，資料庫的不變條件也成立。</summary>
    public async Task AssertConsistentAsync(Func<SyncDifference, bool>? ignore = null)
    {
        IReadOnlyList<SyncDifference> differences = [.. (await VerifyAsync()).Where(d => ignore?.Invoke(d) != true)];
        Assert.True(differences.Count == 0, "The database differs from the server:" + Environment.NewLine + string.Join(Environment.NewLine, differences));
        await AssertCheckpointsCoverCopiesAsync();
    }

    /// <summary>整個同步期間，所有連線的逐字稿都只有讀取類的命令，內容一律以 <c>BODY.PEEK</c> 抓取，UID 範圍不使用 <c>*</c>。</summary>
    public void AssertOnlyReadCommands()
    {
        IReadOnlyList<string> commands = Proxy.Transcript.ClientCommands();
        Assert.NotEmpty(commands);
        Assert.All(commands, command => Assert.True(ReadCommands.Any(name => IsCommand(command, name)), $"Unexpected command: {command}"));
        Assert.DoesNotContain(commands, command => WriteCommands.Any(name => IsCommand(command, name)));
        Assert.DoesNotContain(commands, command => NonPeekBody().IsMatch(command));
        Assert.DoesNotContain(commands, command => command.StartsWith("UID ", StringComparison.Ordinal) && command.Contains('*', StringComparison.Ordinal));
    }

    /// <summary>
    /// 整個測試期間沒有任何連線送出一般 <c>EXPUNGE</c>（只清除指定 UID 的 <c>UID EXPUNGE</c> 不算）。
    /// 一般 EXPUNGE 會連其他用戶端剛標記刪除的郵件一起永久清除，唯一允許的是使用者確認過、而伺服器沒有 UIDPLUS 的清空資料夾。
    /// </summary>
    /// <param name="expected">允許出現的次數，預設是完全不允許。</param>
    public void AssertBareExpunges(int expected = 0)
    {
        string[] bare = [.. Proxy.Transcript.ClientCommands().Where(command => command.Equals("EXPUNGE", StringComparison.OrdinalIgnoreCase))];
        Assert.True(bare.Length == expected, $"Expected {expected} bare EXPUNGE command(s) but saw {bare.Length}.");
    }

    /// <summary>所有連線送出過的命令（不含 IMAP 的 tag）。</summary>
    public IReadOnlyList<string> Commands() => Proxy.Transcript.ClientCommands();

    /// <summary>在一個寫入交易中建立意圖或查詢日誌，來源是本機操作（與介面的寫入相同）。</summary>
    public Task<T> WriteAsync<T>(Func<IWriteTransaction, T> work) =>
        Writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, work, Token);

    /// <summary>送出過符合條件的命令的連線（代理依接受順序編號）。</summary>
    public IReadOnlyList<int> ConnectionsWith(Func<string, bool> command) =>
        [.. Proxy.Transcript.Entries
            .Where(entry => entry.Kind == TranscriptEntryKind.Command && entry.Command is { } text && command(text))
            .Select(entry => entry.ConnectionId)
            .Distinct()
            .Order()];

    /// <summary>送出過 IDLE 的連線。</summary>
    public IReadOnlyList<int> IdleConnections() => ConnectionsWith(command => command == "IDLE");

    /// <summary>以唯讀連線查詢。</summary>
    public Task<List<T>> QueryAsync<T>(string sql, object? parameters = null) =>
        Reader.ReadAsync((connection, transaction) => connection.Query<T>(sql, parameters, transaction).AsList(), Token);

    /// <summary>以 Message-ID（不含角括號）找郵件的識別碼。</summary>
    public async Task<long?> MessageIdOfAsync(string headerMessageId) =>
        (await QueryAsync<long?>("SELECT id FROM message WHERE account_id = @Account AND header_message_id = @Header", new { Account = AccountId.Value, Header = headerMessageId })).SingleOrDefault();

    /// <summary>資料夾的識別碼。</summary>
    public async Task<FolderId> FolderAsync(string path) =>
        new((await QueryAsync<long>("SELECT id FROM folder WHERE account_id = @Account AND kind = 'folder' AND path = @Path", new { Account = AccountId.Value, Path = path })).Single());

    public async ValueTask DisposeAsync()
    {
        await StopActorAsync();
        Writer?.Dispose();
        Reader?.Dispose();
        if (Rewriter is not null)
        {
            await Rewriter.DisposeAsync();
        }

        await Proxy.DisposeAsync();
        ParserOptions.Default.MaxHeaderLength = _previousHeaderLimit;
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // 防毒或索引服務暫時開著檔案時留給系統清理暫存目錄
        }
    }

    private static bool IsCommand(string command, string name) =>
        command.Equals(name, StringComparison.OrdinalIgnoreCase) || command.StartsWith(name + " ", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"BODY\[", RegexOptions.IgnoreCase)]
    private static partial Regex NonPeekBody();

    private async Task InitializeAsync(MailConnectionOptions connection, bool existing)
    {
        var connections = new StorageConnectionFactory(Path.Combine(Root, "mail.db"));
        new MigrationRunner(connections, Path.Combine(Root, "backups"), StorageSchema.Migrations, TimeProvider.System, NullLogger<MigrationRunner>.Instance).Migrate();
        Store = new MailStore(Time);
        Operations = new OperationLog(Time);
        Content = new ContentStore(Path.Combine(Root, "content"), NullLogger<ContentStore>.Instance);
        Writer = new StorageWriter(connections, [Store, new SearchIndex(Content), new RecipientHistoryRecorder(), .. _participants], TimeProvider.System, NullLogger<StorageWriter>.Instance);
        Reader = new StorageReader(connections);
        var settings = new AccountSettingsStore(Writer, Reader, NullLogger<AccountSettingsStore>.Instance);
        if (existing)
        {
            AccountId = new AccountId((await QueryAsync<long>("SELECT id FROM account")).Single());
        }
        else
        {
            AccountId = await Writer.ExecuteAsync(
                WritePriority.Interactive,
                ChangeOrigin.LocalAction,
                transaction => Store.AddAccount(transaction, new NewAccount(Account.UserName, "Test", AccountProvider.Imap)),
                Token);

            // 執行者經由命令改寫中繼（有的話）與代理連到伺服器
            string host = Rewriter?.Host ?? Proxy.Host;
            int port = Rewriter?.Port ?? Proxy.Port;
            Assert.True(await settings.WriteAsync(AccountId, ProtocolTestSupport.PasswordSettings(host, port, Account.UserName), Token));
        }

        Credentials = new SwitchablePasswordSource(Account.Password);
        Sessions = new CountingSessionFactory(new ImapConnector(Credentials, connection, NullLoggerFactory.Instance));
        Dependencies = new MailSyncDependencies
        {
            Settings = settings,
            Credentials = Credentials,
            Sessions = Sessions,
            Writer = Writer,
            Reader = Reader,
            Store = Store,
            Operations = Operations,
            Changes = Writer,
            Content = Content,
            ContentSources = [new MessagePartContentSource(), new RawMessageContentSource()],
            Time = Time,
            Loggers = NullLoggerFactory.Instance,
            Network = Network,
            Random = () => 0.5,
        };
    }

    private void Record(AccountSyncStatus status)
    {
        lock (_gate)
        {
            _statuses.Add(status);
        }
    }

    private void ThrowIfActorFailed()
    {
        if (_run is { IsFaulted: true } run)
        {
            throw new InvalidOperationException("The sync actor failed unexpectedly.", run.Exception);
        }
    }

    /// <summary>每個資料夾的副本都屬於檢查點的世代（D14），檢查點的範圍合法（D15）。</summary>
    private async Task AssertCheckpointsCoverCopiesAsync()
    {
        List<(long Folder, long Validity)> mismatched = await QueryAsync<(long, long)>(
            """
            SELECT p.folder_id, p.uid_validity FROM placement p JOIN folder_sync s ON s.folder_id = p.folder_id
            WHERE p.uid_validity <> s.uid_validity
            """);
        Assert.Empty(mismatched);
        Assert.Empty(await QueryAsync<long>("SELECT folder_id FROM folder_sync WHERE NOT (synced_min_uid BETWEEN 1 AND uid_next)"));
    }

}

/// <summary>可以由測試切換的網路可用性；同步執行者在失敗時查詢它。</summary>
internal sealed class TestNetwork : INetworkAvailability
{
    private volatile bool _available = true;

    public bool IsAvailable
    {
        get => _available;
        set => _available = value;
    }

    public IDisposable Subscribe(Action<bool> changed) => new Nothing();

    private sealed class Nothing : IDisposable
    {
        public void Dispose()
        {
        }
    }
}

/// <summary>以可以替換的密碼登入的憑證來源；記錄被拒的次數。</summary>
internal sealed class SwitchablePasswordSource(string password) : IMailCredentialSource
{
    private string _password = password;
    private int _rejections;

    public int Rejections => Volatile.Read(ref _rejections);

    public void UsePassword(string password) => Volatile.Write(ref _password, password);

    public ValueTask<MailCredential> GetAsync(AccountConnectionSettings settings, MailService service, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<MailCredential>(new PasswordCredential(service == MailService.Incoming ? settings.Incoming.UserName : settings.Outgoing.UserName, Volatile.Read(ref _password)));

    public void Reject(AccountConnectionSettings settings, MailService service, MailCredential rejected) => Interlocked.Increment(ref _rejections);
}

/// <summary>記錄每種用途的連線次數；可以讓某種用途的連線以連線數上限失敗。</summary>
internal sealed class CountingSessionFactory(ImapConnector connector) : IImapSessionFactory
{
    private readonly Lock _gate = new();
    private readonly List<ImapConnectionPurpose> _attempts = [];
    private readonly HashSet<ImapConnectionPurpose> _refused = [];

    /// <summary>之後這種用途的連線都以連線數上限失敗。</summary>
    public void Refuse(ImapConnectionPurpose purpose)
    {
        lock (_gate)
        {
            _refused.Add(purpose);
        }
    }

    public int Attempts(ImapConnectionPurpose purpose)
    {
        lock (_gate)
        {
            return _attempts.Count(attempt => attempt == purpose);
        }
    }

    public Task<ImapSession> ConnectAsync(AccountConnectionSettings settings, ImapConnectionPurpose purpose, CancellationToken cancellationToken)
    {
        bool refused;
        lock (_gate)
        {
            _attempts.Add(purpose);
            refused = _refused.Contains(purpose);
        }

        return refused
            ? Task.FromException<ImapSession>(new MailErrorException(new MailError(MailErrorReason.TooManyConnections, "AUTHENTICATE NO [LIMIT]")))
            : connector.ConnectAsync(settings, cancellationToken);
    }
}
