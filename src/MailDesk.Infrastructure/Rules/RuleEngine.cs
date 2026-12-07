using System.Threading.Channels;
using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Restore;
using MailDesk.Core.Rules;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Rules;

/// <summary>
/// 規則的執行：評估新到達的郵件（在背景）、模擬執行與對資料夾重跑。
/// </summary>
/// <remarks>
/// <para>
/// 每一批郵件分三段：在唯讀交易中讀出規則、郵件的欄位與內文；在寫入者之外比對（正規表示式最多 100 毫秒，不佔用寫入者）；
/// 在一個寫入交易中再次確認規則版本與每封郵件的評估狀態，停用失敗的規則，依規則的順序以操作日誌寫入動作，
/// 並寫入評估紀錄。評估紀錄與動作因此一起提交或一起回復；讀出之後規則被改變時這一批重新讀取，
/// 已評估過的郵件在寫入時被排除，所以重試、重新啟動與同時的重跑都不會重複執行動作。
/// </para>
/// <para>
/// 條件只依郵件的欄位與內文，所以比對可以先於寫入完成；動作在寫入交易中依規則的順序逐一寫入，每個動作讀取的是
/// 交易中前面的動作造成的投影，後面的規則看到的就是前面規則的效果。每條規則的每個動作是一個批次（來源是規則、
/// 帶有規則的名稱），涵蓋這一批中符合它的郵件所屬的討論串。
/// </para>
/// <para>
/// 背景的執行在啟動時、新到達的郵件或待評估郵件的內文提交之後、規則改變之後，以及最早的內文等待期限到期時處理所有可以評估的郵件。
/// 設定檔由備份還原而在暫停中時不評估任何郵件，暫停解除時被喚醒。
/// </para>
/// </remarks>
public sealed partial class RuleEngine : BackgroundService, IRuleRunner
{
    /// <summary>規則用到內文時，新到達的郵件最多等內文這麼久，之後以內文條件不符合評估。</summary>
    public static readonly TimeSpan BodyWait = TimeSpan.FromHours(24);

    /// <summary>新到達的郵件每個寫入交易評估的封數。</summary>
    public const int EvaluationBatchSize = 50;

    /// <summary>模擬執行一次讀取的討論串數。</summary>
    private const int SimulationPageSize = 200;

    /// <summary>新到達的郵件的動作的來源範圍是收件匣。</summary>
    private static readonly MailboxView InboxView = new(MailboxViewKind.UnifiedInbox);

    private readonly IStorageWriter _writer;
    private readonly IStorageReader _reader;
    private readonly IChangeSetFeed _changes;
    private readonly RuleStore _rules;
    private readonly MailOperations _operations;
    private readonly RuleArrivalRecorder _recorder;
    private readonly RuleMessageReader _messages;
    private readonly TimeProvider _time;
    private readonly ILogger<RuleEngine> _logger;
    private readonly TimeSpan _regexTimeout;
    private readonly IRestoreHold? _restoreHold;
    private readonly Channel<bool> _signal = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly ITimer _deadline;

    /// <param name="writer">寫入者。</param>
    /// <param name="reader">唯讀的讀取。</param>
    /// <param name="changes">變更集的訂閱；新到達的郵件與內文的提交喚醒背景的執行。</param>
    /// <param name="rules">規則的儲存；失敗的規則經由它停用並通知。</param>
    /// <param name="operations">郵件操作；規則的動作在評估的交易中經由它寫入操作日誌。</param>
    /// <param name="recorder">記錄新到達郵件的交易參與者；它記下的工作喚醒背景的執行。</param>
    /// <param name="content">內文部分的內容檔案。</param>
    /// <param name="decoder">內文的字元集解碼器。</param>
    /// <param name="timeProvider">評估時間與內文等待期限的時間來源。</param>
    /// <param name="logger">日誌；只記錄數量、帳號與規則的識別碼與失敗，不記錄位址、主旨與規則的內容。</param>
    /// <param name="regexTimeout">正規表示式單次比對的上限；預設是 <see cref="RuleValidator.RegexTimeout"/>。</param>
    /// <param name="restoreHold">還原後的暫停；暫停中新到達的郵件不評估。沒有時（不會由還原建立的環境）不檢查。</param>
    public RuleEngine(
        IStorageWriter writer,
        IStorageReader reader,
        IChangeSetFeed changes,
        RuleStore rules,
        MailOperations operations,
        RuleArrivalRecorder recorder,
        ContentStore content,
        BodyTextDecoder decoder,
        TimeProvider timeProvider,
        ILogger<RuleEngine> logger,
        TimeSpan? regexTimeout = null,
        IRestoreHold? restoreHold = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(recorder);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(decoder);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _writer = writer;
        _reader = reader;
        _changes = changes;
        _rules = rules;
        _operations = operations;
        _recorder = recorder;
        _messages = new RuleMessageReader(content, decoder);
        _time = timeProvider;
        _logger = logger;
        _regexTimeout = regexTimeout ?? RuleValidator.RegexTimeout;
        _restoreHold = restoreHold;
        _deadline = timeProvider.CreateTimer(static state => ((RuleEngine)state!).Wake(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    private enum ApplyMode
    {
        /// <summary>新到達的郵件：只處理仍在等待評估的郵件；結果取決於內文時繼續等待。</summary>
        Arrival,

        /// <summary>重跑：略過已在目前的規則版本評估過與正在等待評估的郵件。</summary>
        Rerun,
    }

    /// <summary>
    /// 評估所有現在可以評估的待評估郵件：還沒比對過的、在等內文而內文已經下載的，以及內文等待期限已過的。
    /// 背景的執行呼叫它；也可以直接呼叫（例如測試），與背景的執行同時呼叫也不會重複執行動作。
    /// 還原後的暫停中不評估任何郵件。
    /// </summary>
    /// <returns>這次評估完成的郵件數（不含繼續等待內文的）。</returns>
    public async Task<int> ProcessPendingAsync(CancellationToken cancellationToken)
    {
        if (_restoreHold?.IsHeld == true)
        {
            return 0;
        }

        int evaluated = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            long now = NowMs();
            Prepared? prepared = await _reader.ReadAsync((connection, transaction) => PreparePending(connection, transaction, now), cancellationToken).ConfigureAwait(false);
            if (prepared is null)
            {
                return evaluated;
            }

            List<Evaluation> evaluations = Match(prepared, now);
            ApplyResult result = await _writer.ExecuteAsync(
                WritePriority.Sync,
                ChangeOrigin.LocalAction,
                transaction => Apply(transaction, prepared, evaluations, ApplyMode.Arrival, InboxView, trashView: false, now),
                CancellationToken.None).ConfigureAwait(false);
            Report(prepared.Account, result);
            evaluated += result.Evaluated;
        }
    }

    /// <inheritdoc />
    public async Task<RuleSimulation> SimulateAsync(FolderId folder, RuleDefinition definition, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definition);
        List<RuleValidationProblem> problems = [.. RuleValidator.Validate(definition).Where(p => p.Condition is not null || p.Error == RuleValidationError.NoConditions)];
        if (problems.Count > 0)
        {
            throw new RuleValidationException(problems);
        }

        FolderInfo info = await ReadFolderAsync(folder, cancellationToken).ConfigureAwait(false);
        var rule = new MailRule(
            new RuleId(0),
            info.Account,
            0,
            definition with { Enabled = true, StopProcessing = false },
            null,
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch);
        var matcher = new RuleMatcher([rule], _regexTimeout);
        int matched = 0;
        var first = new List<ThreadId>();
        int withoutBody = 0;
        bool timedOut = false;
        Cursor? cursor = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Cursor? from = cursor;
            FolderPage page = await _reader.ReadAsync(
                (connection, transaction) => ReadFolderPage(connection, transaction, info, from, SimulationPageSize, matcher.UsesBody, rulesVersion: null),
                cancellationToken).ConfigureAwait(false);
            HashSet<ThreadId> hits = [];
            foreach (RuleCandidate candidate in page.Candidates)
            {
                withoutBody += candidate.BodyMissing ? 1 : 0;
                RuleMatchResult result = matcher.Evaluate(candidate.Content, bodyDeadlinePassed: true);
                if (result.Failures.Count > 0)
                {
                    // 逾時的郵件以不符合計算；比對器記得失敗的規則，換一個新的讓其他郵件照常比對
                    timedOut = true;
                    matcher = new RuleMatcher([rule], _regexTimeout);
                }

                if (result.Matched.Count > 0)
                {
                    hits.Add(candidate.Thread);
                }
            }

            foreach (ThreadId thread in page.Threads.Where(hits.Contains))
            {
                matched++;
                if (first.Count < IRuleRunner.SimulationListLimit)
                {
                    first.Add(thread);
                }
            }

            if (page.Threads.Count < SimulationPageSize)
            {
                return new RuleSimulation(matched, first, withoutBody, timedOut);
            }

            cursor = page.Next;
        }
    }

    /// <inheritdoc />
    public async Task<RuleRerunResult> RerunAsync(FolderId folder, IProgress<RuleRerunProgress>? progress, CancellationToken cancellationToken)
    {
        FolderInfo info = await ReadFolderAsync(folder, cancellationToken).ConfigureAwait(false);
        var view = new MailboxView(info.IsLabel ? MailboxViewKind.Label : MailboxViewKind.Folder, info.Account, folder);
        progress?.Report(new RuleRerunProgress(0, info.ThreadCount));
        int processed = 0;
        int evaluated = 0;
        int matched = 0;
        Cursor? cursor = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            long now = NowMs();
            Cursor? from = cursor;
            (FolderPage page, Prepared prepared) = await _reader.ReadAsync(
                (connection, transaction) => PrepareRerun(connection, transaction, info, from),
                cancellationToken).ConfigureAwait(false);
            if (page.Threads.Count == 0)
            {
                break;
            }

            List<Evaluation> evaluations = Match(prepared, now);
            ApplyResult result = await _writer.ExecuteAsync(
                WritePriority.Background,
                ChangeOrigin.LocalAction,
                transaction => Apply(transaction, prepared, evaluations, ApplyMode.Rerun, view, info.Role == MailSql.TrashRole, now),
                cancellationToken).ConfigureAwait(false);
            Report(prepared.Account, result);
            if (result.Stale)
            {
                // 讀出之後規則被改變：以新的規則重做同一批
                continue;
            }

            processed += page.Threads.Count;
            evaluated += result.Evaluated;
            matched += result.Matched;
            progress?.Report(new RuleRerunProgress(processed, info.ThreadCount));
            if (page.Threads.Count < IRuleRunner.RerunBatchSize)
            {
                break;
            }

            cursor = page.Next;
        }

        RerunCompleted(_logger, info.Account.Value, folder.Value, processed, evaluated, matched);
        return new RuleRerunResult(processed, evaluated, matched);
    }

    public override void Dispose()
    {
        _deadline.Dispose();
        base.Dispose();
    }

    /// <summary>在背景執行：啟動時先處理一次，之後每次被喚醒就處理所有可以評估的郵件並排定下一個內文等待期限。</summary>
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        // 啟動流程在介面執行緒上呼叫，第一個等待之前的工作也不佔用它
        Task.Run(() => RunAsync(stoppingToken), stoppingToken);

#pragma warning disable CA1031 // 背景執行的任何失敗都只記錄；待評估的郵件留在資料庫中，下一次被喚醒時再試
    private async Task RunAsync(CancellationToken stoppingToken)
    {
        using IDisposable subscription = _changes.Subscribe(OnChanges);
        using IDisposable? released = _restoreHold?.Subscribe(_ => Wake());
        _rules.Changed += OnRulesChanged;
        try
        {
            Wake();
            while (await _signal.Reader.WaitToReadAsync(stoppingToken).ConfigureAwait(false))
            {
                _signal.Reader.TryRead(out _);
                try
                {
                    await ProcessPendingAsync(stoppingToken).ConfigureAwait(false);
                    await ScheduleDeadlineAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    ProcessingFailed(_logger, exception);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 主機停止
        }
        finally
        {
            _rules.Changed -= OnRulesChanged;
        }
    }
#pragma warning restore CA1031

    private void Wake() => _signal.Writer.TryWrite(true);

    private void OnChanges(ChangeSet changes)
    {
        if (_recorder.TakeWork())
        {
            Wake();
        }
    }

    private void OnRulesChanged(object? sender, RulesChangedEventArgs e) => Wake();

    /// <summary>排定最早一封在等內文的郵件的期限；沒有時取消計時器。</summary>
    private async Task ScheduleDeadlineAsync(CancellationToken cancellationToken)
    {
        long? earliest = await _reader.ReadAsync(
            (connection, transaction) => connection.ExecuteScalar<long?>(
                "SELECT min(arrived_at) FROM rule_evaluation WHERE state = 'pending' AND awaiting_body = 1", transaction: transaction),
            cancellationToken).ConfigureAwait(false);
        if (earliest is not { } arrivedAt)
        {
            _deadline.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            return;
        }

        TimeSpan due = DateTimeOffset.FromUnixTimeMilliseconds(arrivedAt) + BodyWait - _time.GetUtcNow();
        _deadline.Change(due > TimeSpan.Zero ? due : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// 讀出最早到達、現在可以評估的一批待評估郵件（同一個帳號），以及該帳號的規則；沒有時為 <see langword="null"/>。
    /// </summary>
    private Prepared? PreparePending(SqliteConnection connection, SqliteTransaction transaction, long now)
    {
        const string Ready =
            """
            e.state = 'pending'
            AND (e.awaiting_body = 0 OR e.arrived_at <= @Deadline
                 OR NOT EXISTS (SELECT 1 FROM message_part p WHERE p.message_id = e.message_id AND p.role = 'body' AND p.content_hash IS NULL))
            """;
        long deadline = now - (long)BodyWait.TotalMilliseconds;
        long? account = connection.ExecuteScalar<long?>(
            $"SELECT e.account_id FROM rule_evaluation e WHERE {Ready} ORDER BY e.arrived_at, e.message_id LIMIT 1",
            new { Deadline = deadline },
            transaction);
        if (account is not { } accountId)
        {
            return null;
        }

        List<(long Message, long? ArrivedAt)> pending = [.. connection.Query<PendingRow>(
                $"""
                SELECT e.message_id AS Message, e.arrived_at AS ArrivedAt FROM rule_evaluation e
                WHERE e.account_id = @Account AND {Ready}
                ORDER BY e.arrived_at, e.message_id LIMIT @Limit
                """,
                new { Account = accountId, Deadline = deadline, Limit = EvaluationBatchSize },
                transaction)
            .Select(row => (row.Message, (long?)row.ArrivedAt))];
        return Prepare(connection, transaction, new AccountId(accountId), pending);
    }

    /// <summary>讀出重跑的下一批討論串與其中要評估的郵件，以及帳號的規則。</summary>
    private (FolderPage Page, Prepared Prepared) PrepareRerun(SqliteConnection connection, SqliteTransaction transaction, FolderInfo info, Cursor? cursor)
    {
        RuleSet rules = RuleRows.ReadSet(connection, transaction, info.Account);
        (RuleMatcher matcher, List<RuleFailure> failures) = Compile(connection, transaction, rules);
        FolderPage page = ReadFolderPage(connection, transaction, info, cursor, IRuleRunner.RerunBatchSize, matcher.UsesBody, rules.Version);
        return (page, new Prepared(info.Account, rules, matcher, failures, page.Candidates));
    }

    private Prepared Prepare(SqliteConnection connection, SqliteTransaction transaction, AccountId account, IReadOnlyList<(long Message, long? ArrivedAt)> messages)
    {
        RuleSet rules = RuleRows.ReadSet(connection, transaction, account);
        (RuleMatcher matcher, List<RuleFailure> failures) = Compile(connection, transaction, rules);
        List<RuleCandidate> candidates = _messages.Read(connection, transaction, messages, matcher.UsesBody);
        return new Prepared(account, rules, matcher, failures, candidates);
    }

    /// <summary>
    /// 以帳號啟用的規則建立比對器。動作的目的地有問題的規則不參與比對而記為失敗（之後被停用）：
    /// 它被當成不符合，設定了「不再處理後續」也不會擋住後面的規則。
    /// </summary>
    private (RuleMatcher Matcher, List<RuleFailure> Failures) Compile(SqliteConnection connection, SqliteTransaction transaction, RuleSet rules)
    {
        bool usesLabels = connection.ExecuteScalar<long?>("SELECT uses_labels FROM account WHERE id = @Id", new { Id = rules.Account.Value }, transaction) == 1;
        var failures = new List<RuleFailure>();
        var usable = new List<MailRule>();
        foreach (MailRule rule in rules.Rules.Where(rule => rule.Enabled))
        {
            if (rule.Definition.Actions.Any(action => RuleStore.DestinationProblem(connection, transaction, rules.Account, usesLabels, action) is not null))
            {
                failures.Add(new RuleFailure(rule.Id, RuleDisabledReason.DestinationMissing));
            }
            else
            {
                usable.Add(rule);
            }
        }

        var matcher = new RuleMatcher(usable, _regexTimeout);
        failures.AddRange(matcher.CompileFailures);
        return (matcher, failures);
    }

    /// <summary>
    /// 資料夾的下一頁討論串（依清單順序：最後時間由新到舊，相同時討論串識別碼由大到小），以及其中位於資料夾、
    /// 不是草稿、寄件者不是帳號本身的郵件。<paramref name="rulesVersion"/> 有值時（重跑）再排除正在等待評估、
    /// 或已在這個規則版本評估過的郵件。郵件是否位於資料夾依投影（已確認的狀態套上未結束的操作）判斷。
    /// </summary>
    private FolderPage ReadFolderPage(
        SqliteConnection connection,
        SqliteTransaction transaction,
        FolderInfo info,
        Cursor? cursor,
        int size,
        bool withBody,
        long? rulesVersion)
    {
        List<ThreadRow> threads = connection.Query<ThreadRow>(
            """
            SELECT thread_id AS Thread, last_message_at AS LastAt FROM thread_folder
            WHERE folder_id = @Folder AND (@At IS NULL OR last_message_at < @At OR (last_message_at = @At AND thread_id < @Thread))
            ORDER BY last_message_at DESC, thread_id DESC LIMIT @Limit
            """,
            new { Folder = info.Folder.Value, At = cursor?.LastAt, Thread = cursor?.Thread, Limit = size },
            transaction).AsList();
        if (threads.Count == 0)
        {
            return new FolderPage([], null, []);
        }

        (string Name, object? Value) ids = ("@ids", MailSql.JsonArray(threads.Select(t => t.Thread)));
        Dictionary<long, ProjectedMessage> projected = OperationProjectionReader.ForThreads(connection, transaction, ids);
        HashSet<string> own = new(
            connection.Query<string>(
                "SELECT address FROM account WHERE id = @Account UNION SELECT address FROM identity WHERE account_id = @Account",
                new { Account = info.Account.Value },
                transaction),
            StringComparer.OrdinalIgnoreCase);
        List<CandidateRow> rows = connection.Query<CandidateRow>(
            """
            SELECT m.id AS Message, m.addresses AS Addresses, e.state AS State, e.rules_version AS Version
            FROM message m LEFT JOIN rule_evaluation e ON e.message_id = m.id
            WHERE m.thread_id IN (SELECT value FROM json_each(@Ids)) AND m.orphaned_at IS NULL AND m.is_draft = 0
            ORDER BY m.received_at, m.id
            """,
            new { Ids = ids.Value },
            transaction).AsList();
        var selected = new List<(long Message, long? ArrivedAt)>();
        foreach (CandidateRow row in rows)
        {
            bool inFolder = projected.TryGetValue(row.Message, out ProjectedMessage? state)
                && (state.Copies.Exists(copy => copy.Folder == info.Folder.Value) || state.Labels.Contains(info.Folder.Value));
            bool skipped = rulesVersion is { } version && (row.State == "pending" || (row.State == "evaluated" && row.Version == version));
            if (!inFolder || skipped || MailJson.All(row.Addresses).From.Any(from => own.Contains(from.Address.Trim())))
            {
                continue;
            }

            selected.Add((row.Message, null));
        }

        ThreadRow last = threads[^1];
        return new FolderPage(
            [.. threads.Select(t => new ThreadId(t.Thread))],
            new Cursor(last.LastAt, last.Thread),
            _messages.Read(connection, transaction, selected, withBody));
    }

    private async Task<FolderInfo> ReadFolderAsync(FolderId folder, CancellationToken cancellationToken) =>
        await _reader.ReadAsync(
            (connection, transaction) =>
            {
                FolderRow? row = connection.Query<FolderRow>(
                        "SELECT account_id AS Account, kind AS Kind, role AS Role FROM folder WHERE id = @Id AND kind <> 'view'",
                        new { Id = folder.Value },
                        transaction)
                    .SingleOrDefault();
                if (row is null)
                {
                    return null;
                }

                long threads = connection.ExecuteScalar<long>("SELECT count(*) FROM thread_folder WHERE folder_id = @Id", new { Id = folder.Value }, transaction);
                return new FolderInfo(folder, new AccountId(row.Account), row.Kind == MailSql.LabelKind, row.Role, (int)threads);
            },
            cancellationToken).ConfigureAwait(false)
        ?? throw new KeyNotFoundException($"Folder {folder.Value} does not exist.");

    /// <summary>
    /// 依序比對每封郵件。等待中的郵件在期限之前內文還沒下載時，結果是要等待內文；重跑與期限已過的郵件不等待。
    /// 比對中失敗的規則加入要停用的規則。
    /// </summary>
    private static List<Evaluation> Match(Prepared prepared, long now)
    {
        var evaluations = new List<Evaluation>(prepared.Candidates.Count);
        foreach (RuleCandidate candidate in prepared.Candidates)
        {
            bool deadlinePassed = candidate.ArrivedAt is not { } arrivedAt || arrivedAt + (long)BodyWait.TotalMilliseconds <= now;
            RuleMatchResult result = prepared.Matcher.Evaluate(candidate.Content, deadlinePassed);
            prepared.Failures.AddRange(result.Failures);
            evaluations.Add(new Evaluation(candidate, result));
        }

        return evaluations;
    }

    /// <summary>
    /// 在寫入交易中套用一批比對的結果：確認規則版本沒有改變（改變時什麼都不寫，傳回需要重做）、停用失敗的規則、
    /// 排除已不需要評估的郵件、記下要等內文的郵件、依規則的順序寫入動作，最後寫入評估紀錄。
    /// </summary>
    private ApplyResult Apply(
        IWriteTransaction transaction,
        Prepared prepared,
        IReadOnlyList<Evaluation> evaluations,
        ApplyMode mode,
        MailboxView view,
        bool trashView,
        long now)
    {
        AccountId account = prepared.Account;
        if (transaction.Int64OrNull("SELECT rules_version FROM account WHERE id = @id", ("@id", account.Value)) != prepared.Rules.Version)
        {
            return ApplyResult.StaleResult;
        }

        var disabled = new List<RuleDisabledEventArgs>();
        foreach (RuleFailure failure in prepared.Failures.DistinctBy(failure => failure.Rule))
        {
            if (_rules.Disable(transaction, failure.Rule, failure.Reason) is { } args)
            {
                disabled.Add(args);
            }
        }

        Dictionary<long, (string State, long? Version)> existing = transaction.Query(
                "SELECT message_id, state, rules_version FROM rule_evaluation WHERE message_id IN (SELECT value FROM json_each(@ids))",
                r => (Message: r.GetInt64(0), State: r.GetString(1), Version: r.Int64OrNull(2)),
                ("@ids", MailSql.JsonArray(evaluations.Select(e => e.Candidate.Message.Value))))
            .ToDictionary(row => row.Message, row => (row.State, row.Version));
        List<Evaluation> eligible = [.. evaluations.Where(evaluation => Eligible(existing, evaluation.Candidate.Message, mode, prepared.Rules.Version))];

        foreach (Evaluation evaluation in eligible.Where(e => e.Result.NeedsBody))
        {
            transaction.Execute("UPDATE rule_evaluation SET awaiting_body = 1 WHERE message_id = @id", ("@id", evaluation.Candidate.Message.Value));
        }

        List<Evaluation> decided = [.. eligible.Where(e => !e.Result.NeedsBody)];
        bool usesLabels = transaction.Int64OrNull("SELECT uses_labels FROM account WHERE id = @id", ("@id", account.Value)) == 1;
        Dictionary<MessageId, List<RuleId>> executed = decided.ToDictionary(e => e.Candidate.Message, _ => new List<RuleId>());
        foreach (MailRule rule in prepared.Rules.Rules)
        {
            List<Evaluation> matched = [.. decided.Where(e => e.Result.Matched.Contains(rule.Id))];
            if (matched.Count == 0)
            {
                continue;
            }

            // 讀出之後目的地才被刪除：停用規則，這一批不執行它的任何動作
            if (rule.Definition.Actions.Any(action => RuleStore.DestinationProblem(transaction.Connection, transaction.Transaction, account, usesLabels, action) is not null))
            {
                if (_rules.Disable(transaction, rule.Id, RuleDisabledReason.DestinationMissing) is { } args)
                {
                    disabled.Add(args);
                }

                continue;
            }

            ThreadId[] threads = [.. matched.Select(e => e.Candidate.Thread).Distinct()];
            foreach (RuleAction action in rule.Definition.Actions)
            {
                if (ToMailAction(action, trashView) is { } mailAction)
                {
                    _operations.Perform(transaction, mailAction, view, threads, OperationSource.Rule, rule.Name);
                }
            }

            foreach (Evaluation evaluation in matched)
            {
                executed[evaluation.Candidate.Message].Add(rule.Id);
            }
        }

        long version = transaction.Int64("SELECT rules_version FROM account WHERE id = @id", ("@id", account.Value));
        foreach (Evaluation evaluation in decided)
        {
            transaction.Execute(
                """
                INSERT INTO rule_evaluation (message_id, account_id, state, arrived_at, awaiting_body, rules_version, matched_rules, evaluated_at)
                VALUES (@id, @account, 'evaluated', @now, 0, @version, @matched, @now)
                ON CONFLICT (message_id) DO UPDATE SET
                    state = 'evaluated', awaiting_body = 0, rules_version = excluded.rules_version,
                    matched_rules = excluded.matched_rules, evaluated_at = excluded.evaluated_at
                """,
                ("@id", evaluation.Candidate.Message.Value),
                ("@account", account.Value),
                ("@now", now),
                ("@version", version),
                ("@matched", MailSql.JsonArray(executed[evaluation.Candidate.Message].Select(rule => rule.Value))));
        }

        return new ApplyResult(
            Stale: false,
            decided.Count,
            executed.Count(pair => pair.Value.Count > 0),
            eligible.Count(e => e.Result.NeedsBody),
            disabled);
    }

    /// <summary>
    /// 郵件在寫入時是否仍要評估：新到達的郵件必須仍在等待評估；重跑略過正在等待評估與已在這個規則版本評估過的郵件。
    /// </summary>
    private static bool Eligible(Dictionary<long, (string State, long? Version)> existing, MessageId message, ApplyMode mode, long version)
    {
        bool known = existing.TryGetValue(message.Value, out (string State, long? Version) row);
        return mode == ApplyMode.Arrival
            ? known && row.State == "pending"
            : !known || (row.State == "evaluated" && row.Version != version);
    }

    /// <summary>
    /// 規則的動作對應的郵件動作。移到垃圾桶在垃圾桶的檢視中會成為永久刪除，規則不永久刪除，所以那時不執行。
    /// </summary>
    private static MailAction? ToMailAction(RuleAction action, bool trashView) => action.Kind switch
    {
        RuleActionKind.MarkRead => new MailAction(MailActionKind.MarkRead),
        RuleActionKind.Star => new MailAction(MailActionKind.Star),
        RuleActionKind.MoveToFolder => new MailAction(MailActionKind.MoveToFolder, action.Folder),
        RuleActionKind.AddLabel => new MailAction(MailActionKind.AddLabel, action.Folder),
        RuleActionKind.Archive => new MailAction(MailActionKind.Archive),
        RuleActionKind.MoveToTrash => trashView ? null : new MailAction(MailActionKind.Delete),
        _ => throw new ArgumentOutOfRangeException(nameof(action), action.Kind, null),
    };

    /// <summary>記錄一批的結果，提交了自動停用時引發事件。</summary>
    private void Report(AccountId account, ApplyResult result)
    {
        if (result.Stale)
        {
            BatchStale(_logger, account.Value);
            return;
        }

        if (result.Evaluated > 0 || result.AwaitingBody > 0)
        {
            BatchEvaluated(_logger, account.Value, result.Evaluated, result.Matched, result.AwaitingBody);
        }

        foreach (RuleDisabledEventArgs args in result.Disabled)
        {
            RuleDisabledByFailure(_logger, account.Value, args.Rule.Value, args.Reason);
        }

        if (result.Disabled.Count > 0)
        {
            _rules.NotifyDisabled(result.Disabled);
        }
    }

    private long NowMs() => _time.GetUtcNow().ToUnixTimeMilliseconds();

    [LoggerMessage(Level = LogLevel.Debug, Message = "Rules for account {AccountId}: evaluated {Evaluated} message(s), {Matched} matched, {AwaitingBody} waiting for their body")]
    private static partial void BatchEvaluated(ILogger logger, long accountId, int evaluated, int matched, int awaitingBody);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Rules for account {AccountId} changed while a batch was being evaluated; evaluating it again")]
    private static partial void BatchStale(ILogger logger, long accountId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Rule {RuleId} of account {AccountId} was disabled: {Reason}")]
    private static partial void RuleDisabledByFailure(ILogger logger, long accountId, long ruleId, RuleDisabledReason reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Rules rerun on folder {FolderId} of account {AccountId}: {Threads} thread(s), {Evaluated} message(s) evaluated, {Matched} matched")]
    private static partial void RerunCompleted(ILogger logger, long accountId, long folderId, int threads, int evaluated, int matched);

    [LoggerMessage(Level = LogLevel.Error, Message = "Evaluating rules failed; pending messages are evaluated the next time the engine wakes")]
    private static partial void ProcessingFailed(ILogger logger, Exception exception);

    /// <summary>一批要比對的郵件與比對它們需要的一切。</summary>
    private sealed record Prepared(AccountId Account, RuleSet Rules, RuleMatcher Matcher, List<RuleFailure> Failures, List<RuleCandidate> Candidates);

    private sealed record Evaluation(RuleCandidate Candidate, RuleMatchResult Result);

    /// <summary>一批寫入的結果。</summary>
    /// <param name="Stale">讀出之後規則版本改變，什麼都沒有寫入。</param>
    /// <param name="Evaluated">寫入評估紀錄的郵件數。</param>
    /// <param name="Matched">其中執行了至少一條規則的動作的郵件數。</param>
    /// <param name="AwaitingBody">繼續等待內文的郵件數。</param>
    /// <param name="Disabled">這一批停用的規則。</param>
    private sealed record ApplyResult(bool Stale, int Evaluated, int Matched, int AwaitingBody, IReadOnlyList<RuleDisabledEventArgs> Disabled)
    {
        public static readonly ApplyResult StaleResult = new(true, 0, 0, 0, []);
    }

    private sealed record FolderInfo(FolderId Folder, AccountId Account, bool IsLabel, string Role, int ThreadCount);

    private sealed record FolderPage(IReadOnlyList<ThreadId> Threads, Cursor? Next, List<RuleCandidate> Candidates);

    /// <summary>清單順序中上一頁最後一個討論串的位置。</summary>
    private sealed record Cursor(long LastAt, long Thread);

    private sealed record PendingRow(long Message, long ArrivedAt);

    private sealed record ThreadRow(long Thread, long LastAt);

    private sealed record CandidateRow(long Message, string Addresses, string? State, long? Version);

    private sealed record FolderRow(long Account, string Kind, string Role);
}
