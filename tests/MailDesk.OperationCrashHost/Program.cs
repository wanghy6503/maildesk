using System.Globalization;
using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Accounts;
using MailDesk.Infrastructure.Compose.Sync;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Protocols;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Storage.Recipients;
using MailDesk.Infrastructure.Storage.Search;
using MailDesk.Infrastructure.Sync;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.OperationCrashHost;

/// <summary>
/// 以產品的寫入者、郵件儲存、操作日誌與同步執行者連到 IMAP 伺服器，同步完成後寫入一個郵件操作，
/// 停在情境指定的位置後在標準輸出寫一行 <see cref="Protocol.Paused"/> 並無限期等待，讓測試在那個位置強制終止程序。
/// <see cref="Protocol.Resume"/> 以同一個設定檔目錄重新啟動，執行到沒有未結束的操作。
/// 草稿的情境（<see cref="Protocol.DraftUpload"/>、<see cref="Protocol.DraftPauseInBind"/>、<see cref="Protocol.DraftResume"/>）
/// 另外帶著草稿同步：同步完成後寫入一份草稿、上傳它的修訂，而不是寫入郵件操作。
/// 寄件副本的情境（<see cref="Protocol.SentCopyAppend"/>、<see cref="Protocol.SentCopyResume"/>）帶著寄件副本工作，
/// 另外兩個參數是 SMTP 伺服器的主機與連接埠。
/// 用法：<c>MailDesk.OperationCrashHost &lt;情境&gt; &lt;設定檔目錄&gt; &lt;主機&gt; &lt;連接埠&gt; &lt;使用者&gt; &lt;密碼&gt; [&lt;SMTP 主機&gt; &lt;SMTP 連接埠&gt;]</c>。
/// </summary>
internal static partial class Program
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);

    public static async Task<int> Main(string[] args)
    {
        string scenario = args.Length > 0 ? args[0] : string.Empty;
        if (args.Length != (IsSentCopyScenario(scenario) ? 8 : 6))
        {
            await Console.Error.WriteLineAsync("Usage: MailDesk.OperationCrashHost <scenario> <profile directory> <host> <port> <user> <password> [<smtp host> <smtp port>]");
            return 2;
        }

        if (Pause.ConditionOf(scenario) is null
            && scenario is not (Protocol.PauseAfterIntent or Protocol.RunMove or Protocol.Resume or Protocol.DraftUpload or Protocol.DraftResume)
            && !IsSentCopyScenario(scenario))
        {
            await Console.Error.WriteLineAsync($"Unknown scenario {scenario}");
            return 2;
        }

        MimeStartup.Configure();
        string root = args[1];
        Directory.CreateDirectory(root);
        var connections = new StorageConnectionFactory(Path.Combine(root, "mail.db"));
        new MigrationRunner(connections, Path.Combine(root, "backups"), StorageSchema.Migrations, TimeProvider.System, NullLogger<MigrationRunner>.Instance).Migrate();

        var pause = new Pause(scenario);
        var store = new MailStore(TimeProvider.System);
        var log = new OperationLog(TimeProvider.System);
        var content = new ContentStore(Path.Combine(root, "content"), NullLogger<ContentStore>.Instance);
        using var writer = new StorageWriter(connections, [store, new SearchIndex(content), new RecipientHistoryRecorder(), pause], TimeProvider.System, NullLogger<StorageWriter>.Instance);
        using var reader = new StorageReader(connections);
        var settings = new AccountSettingsStore(writer, reader, NullLogger<AccountSettingsStore>.Instance);
        (string Host, int Port)? smtp = IsSentCopyScenario(scenario) ? (args[6], int.Parse(args[7], CultureInfo.InvariantCulture)) : null;
        AccountId account = await AccountAsync(writer, reader, store, settings, args[2], int.Parse(args[3], CultureInfo.InvariantCulture), args[4], smtp);

        var credentials = new PasswordSource(args[5]);
        var status = new StatusWatch();
        var drafts = new DraftStore(store, TimeProvider.System);
        var draftChanges = new DraftChangeFeed(NullLogger<DraftChangeFeed>.Instance);
        using DraftSyncWorkSource? draftSync = IsDraftScenario(scenario) ? CreateDraftSync(reader, writer, store, content, drafts, draftChanges) : null;
        using SentCopyParts? sentCopy = IsSentCopyScenario(scenario) ? CreateSentCopy(reader, writer, log, content, credentials) : null;
        await using var actor = new AccountSyncActor(
            account,
            new MailSyncDependencies
            {
                Settings = settings,
                Credentials = credentials,
                Sessions = new ImapSessionFactory(new ImapConnector(credentials, new MailConnectionOptions(), NullLoggerFactory.Instance)),
                Writer = writer,
                Reader = reader,
                Store = store,
                Operations = log,
                Changes = writer,
                Content = content,
                ContentSources = [new MessagePartContentSource(), new RawMessageContentSource()],
                Time = TimeProvider.System,
                Loggers = NullLoggerFactory.Instance,
                Network = new SystemNetworkAvailability(),
                Random = () => 0.5,
                Outbound = draftSync is not null ? [draftSync] : sentCopy is not null ? [sentCopy.Source] : [],
            },
            status.Publish);
        using var stop = new CancellationTokenSource();
        Task run = Task.Run(() => actor.RunAsync(stop.Token), CancellationToken.None);

        await status.WaitForRoundAsync(DateTimeOffset.MinValue);
        Signal(Protocol.Synced);

        if (scenario is Protocol.Resume or Protocol.DraftResume or Protocol.SentCopyResume)
        {
            await (scenario switch
            {
                Protocol.Resume => FinishAsync(reader, actor, status),
                Protocol.DraftResume => FinishDraftAsync(reader, actor, status),
                _ => FinishSentCopyAsync(reader, settings, sentCopy!, actor, status),
            });
            Signal(Protocol.Done);
            await stop.CancelAsync();
            await run.WaitAsync(Timeout);
            return 0;
        }

        if (sentCopy is not null)
        {
            await SubmitAsync(writer, reader, sentCopy, content, settings, account, actor);
            Signal(Protocol.Submitted);
            await Task.Delay(System.Threading.Timeout.Infinite, CancellationToken.None);
            return 3;
        }

        if (draftSync is not null)
        {
            await SaveDraftRevisionsAsync(writer, reader, drafts, draftChanges, account, pause);
            Signal(Protocol.DraftSaved);
            await Task.Delay(System.Threading.Timeout.Infinite, CancellationToken.None);
            return 3;
        }

        pause.Arm();
        await writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction => WriteIntent(transaction, log, account, flag: scenario == Protocol.PauseInFlagResult),
            CancellationToken.None);
        Signal(Protocol.IntentWritten);
        if (scenario == Protocol.PauseAfterIntent)
        {
            Signal(Protocol.Paused);
        }

        // 其餘的情境由暫停的交易參與者或測試的代理決定終止的時機
        await Task.Delay(System.Threading.Timeout.Infinite, CancellationToken.None);
        return 3;
    }

    private static void Signal(string line)
    {
        Console.Out.WriteLine(line);
        Console.Out.Flush();
    }

    /// <summary>
    /// 設定檔已有帳號時沿用（重新啟動）；否則新增一個以密碼連到伺服器的帳號。<paramref name="smtp"/> 不是空的時候寄件伺服器是它（明文連線）。
    /// </summary>
    private static async Task<AccountId> AccountAsync(StorageWriter writer, StorageReader reader, MailStore store, AccountSettingsStore settings, string host, int port, string user, (string Host, int Port)? smtp)
    {
        long? existing = await reader.ReadAsync(
            (connection, transaction) => connection.QuerySingleOrDefault<long?>("SELECT id FROM account LIMIT 1", transaction: transaction),
            CancellationToken.None);
        if (existing is { } id)
        {
            return new AccountId(id);
        }

        AccountId account = await writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction => store.AddAccount(transaction, new NewAccount(user, "Crash", AccountProvider.Imap)),
            CancellationToken.None);
        var connection = new AccountConnectionSettings(
            new ServerSettings(host, port, ConnectionSecurity.None, user, AuthenticationMethod.Password, SecretId.New(), null),
            smtp is { } outgoing
                ? new ServerSettings(outgoing.Host, outgoing.Port, ConnectionSecurity.None, user, AuthenticationMethod.Password, SecretId.New())
                : new ServerSettings("smtp.example.com", 465, ConnectionSecurity.SslOnConnect, user, AuthenticationMethod.Password, SecretId.New()));
        if (!await settings.WriteAsync(account, connection, CancellationToken.None))
        {
            throw new InvalidOperationException("The account settings were not written.");
        }

        return account;
    }

    /// <summary>
    /// 寫入一個批次：把兩封郵件從收件匣搬到封存，或把一封郵件標為已讀。目標是它們在來源資料夾目前的已確認副本。
    /// </summary>
    private static void WriteIntent(IWriteTransaction transaction, OperationLog log, AccountId account, bool flag)
    {
        FolderId source = Folder(transaction, account, Protocol.Source);
        string[] headers = flag ? [Protocol.FlaggedMessage] : [.. Protocol.MovedMessages];
        List<(long Message, long Epoch, long Uid)> copies = [.. transaction.Connection.Query<(long, long, long)>(
            """
            SELECT m.id, p.uid_validity, p.uid FROM message m JOIN placement p ON p.message_id = m.id
            WHERE m.account_id = @Account AND p.folder_id = @Folder AND m.header_message_id IN @Headers
            ORDER BY p.uid
            """,
            new { Account = account.Value, Folder = source.Value, Headers = headers },
            transaction.Transaction)];
        if (copies.Count != headers.Length)
        {
            throw new InvalidOperationException("The messages to operate on are not all in the source folder.");
        }

        OperationIntent intent = flag ? new SetFlagIntent(MailFlagKind.Seen, true) : new MoveIntent(Folder(transaction, account, Protocol.Destination));
        long batch = log.CreateBatch(transaction, flag ? nameof(MailActionKind.MarkRead) : nameof(MailActionKind.MoveToFolder), copies.Count, OperationSource.User);
        log.Append(
            transaction,
            batch,
            new PlannedOperation(
                account,
                source,
                intent,
                [.. copies.Select(copy => new OperationTarget(new MessageId(copy.Message), new ConfirmedCopy(source, (uint)copy.Epoch, (uint)copy.Uid)) { Previous = flag ? false : null })]),
            dependsOn: null);
    }

    private static FolderId Folder(IWriteTransaction transaction, AccountId account, string path) =>
        new(transaction.Connection.QuerySingle<long>(
            "SELECT id FROM folder WHERE account_id = @Account AND kind = 'folder' AND path = @Path",
            new { Account = account.Value, Path = path },
            transaction.Transaction));

    /// <summary>等到沒有未結束的操作，再要求一輪完整的同步並等它完成，讓資料庫反映伺服器最後的狀態。</summary>
    private static async Task FinishAsync(StorageReader reader, AccountSyncActor actor, StatusWatch status)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        while (await reader.ReadAsync(
                   (connection, transaction) => connection.ExecuteScalar<long>(
                       "SELECT count(*) FROM operation WHERE state IN ('pending', 'sending', 'awaiting_destination')",
                       transaction: transaction),
                   timeout.Token) > 0)
        {
            await Task.Delay(100, timeout.Token);
        }

        DateTimeOffset requestedAt = DateTimeOffset.UtcNow;
        actor.SyncNow();
        await status.WaitForRoundAsync(requestedAt);
    }

    /// <summary>
    /// 在交易所有其他參與者執行完、提交之前檢查情境的條件，符合時輸出 <see cref="Protocol.Paused"/> 並讓寫入者的執行緒停住，
    /// 交易因此永遠不會提交；程序被終止時這個交易回復。只在 <see cref="Arm"/> 之後檢查（不攔截同步完成之前的交易）。
    /// </summary>
    private sealed class Pause(string scenario) : ITransactionParticipant
    {
        private readonly string? _condition = ConditionOf(scenario);
        private volatile bool _armed;

        /// <summary>情境在交易中要等待的狀態；不是由交易參與者暫停的情境為 <see langword="null"/>。</summary>
        public static string? ConditionOf(string scenario) => scenario switch
        {
            Protocol.PauseInIntent => "SELECT EXISTS (SELECT 1 FROM operation)",
            Protocol.PauseInSending => "SELECT EXISTS (SELECT 1 FROM operation WHERE state = 'sending')",
            Protocol.PauseInCopyProgress => "SELECT EXISTS (SELECT 1 FROM operation WHERE progress = 'copied')",
            Protocol.PauseInLeftSource => "SELECT EXISTS (SELECT 1 FROM operation WHERE state = 'awaiting_destination')",
            Protocol.PauseInBinding => "SELECT EXISTS (SELECT 1 FROM operation WHERE kind = 'move' AND state = 'done')",
            Protocol.PauseInFlagResult => "SELECT EXISTS (SELECT 1 FROM operation WHERE kind = 'set_flag' AND state = 'done')",
            Protocol.DraftPauseInBind => DraftBoundSql,
            _ => null,
        };

        public void Arm() => _armed = true;

        public void BeforeCommit(IWriteTransaction transaction)
        {
            if (!_armed || _condition is null || transaction.Connection.ExecuteScalar<long>(_condition, transaction: transaction.Transaction) == 0)
            {
                return;
            }

            Signal(Protocol.Paused);
            Thread.Sleep(System.Threading.Timeout.Infinite);
        }
    }

    /// <summary>記下同步執行者發布的狀態，讓主程式等待一輪完整的同步完成。</summary>
    private sealed class StatusWatch
    {
        private readonly Lock _gate = new();
        private readonly List<(DateTimeOffset After, TaskCompletionSource Done)> _waiters = [];
        private DateTimeOffset? _lastRound;

        public void Publish(AccountSyncStatus status)
        {
            if (status.State != AccountSyncState.Synced || status.LastFullRoundCompletedAt is not { } round)
            {
                return;
            }

            lock (_gate)
            {
                _lastRound = round;
                foreach ((DateTimeOffset after, TaskCompletionSource done) in _waiters.Where(w => round >= w.After).ToList())
                {
                    done.TrySetResult();
                    _waiters.Remove((after, done));
                }
            }
        }

        /// <summary>等到一輪在 <paramref name="after"/> 之後完成、帳號已同步。</summary>
        public Task WaitForRoundAsync(DateTimeOffset after)
        {
            lock (_gate)
            {
                if (_lastRound is { } round && round >= after)
                {
                    return Task.CompletedTask;
                }

                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Add((after, done));
                return done.Task.WaitAsync(Timeout);
            }
        }
    }

    private sealed class PasswordSource(string password) : IMailCredentialSource
    {
        public ValueTask<MailCredential> GetAsync(AccountConnectionSettings settings, MailService service, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<MailCredential>(new PasswordCredential(service == MailService.Incoming ? settings.Incoming.UserName : settings.Outgoing.UserName, password));

        public void Reject(AccountConnectionSettings settings, MailService service, MailCredential rejected)
        {
        }
    }
}
