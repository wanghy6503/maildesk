using System.Globalization;
using System.Threading.Channels;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Core.Restore;
using MailDesk.Infrastructure.Ai.Inputs;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Triage;

/// <summary>
/// 智慧整理的背景處理：在同步的寫入交易之外，依到達的順序一次處理一封等待中的郵件。
/// 先讀郵件中的結構化標記（命中時不呼叫模型）；沒有標記時以閘道的背景優先級執行一個任務（結果寫入閘道的結果快取），
/// 再套用確定性的後處理。<b>不搬動、標記或刪除任何郵件</b>：結果只寫進智慧整理自己的資料表。
/// </summary>
/// <remarks>
/// <para>
/// 送給模型之前依序檢查：帳號仍然啟用；AI 已設定；遠端的供應者已有外傳的同意而且沒有設「每次送出前確認」（背景的功能不跳出詢問，
/// 這兩種情形不送出並在設定中說明）；今天的封數與費用沒有達到帳號的上限（達到時記下停止的原因，當天之後到達的郵件不再處理，隔天恢復）。
/// 閘道回報整體預算不足時同樣停止當天的處理。每封郵件只處理一次，失敗不重試。
/// </para>
/// <para>內文還沒下載的郵件等內文寫入再處理；<see cref="BodyWait"/> 之後仍然沒有內文時略過。</para>
/// <para>設定檔由備份還原而在暫停中時不處理任何郵件（等待中的郵件留著），暫停解除時被喚醒。</para>
/// </remarks>
public sealed partial class SmartTriageWorker : BackgroundService
{
    /// <summary>新到達的郵件最多等內文這麼久。</summary>
    public static readonly TimeSpan BodyWait = TimeSpan.FromHours(24);

    /// <summary>送出的內文（新內容與附上的引文）最多的字元數；更長的郵件只送開頭，一句話的重點不需要全文。</summary>
    public const int MaxBodyCharacters = 12_000;

    /// <summary>內文被截斷時接在之後的標示行。</summary>
    public const string TruncatedLabel = "[The rest of the email is not included]";

    private const int BatchSize = 20;

    private readonly IAiGateway _gateway;
    private readonly SmartTriageSettingsService _settings;
    private readonly SmartTriageStore _store;
    private readonly SmartTriageArrivalRecorder _recorder;
    private readonly IChangeSetFeed _changes;
    private readonly IMessageBodySource _bodies;
    private readonly AiReadingInputBuilder _inputs;
    private readonly Func<AiOutputLanguage> _language;
    private readonly TimeProvider _time;
    private readonly ILogger<SmartTriageWorker> _logger;
    private readonly IRestoreHold? _restoreHold;
    private readonly Channel<bool> _signal = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly SemaphoreSlim _processing = new(1, 1);

    /// <param name="gateway">AI 閘道：所有模型的請求都經過它。</param>
    /// <param name="settings">逐帳號的設定。</param>
    /// <param name="store">智慧整理的資料表。</param>
    /// <param name="recorder">記錄新到達郵件的交易參與者；它記下的工作喚醒背景的處理。</param>
    /// <param name="changes">變更集的訂閱。</param>
    /// <param name="bodies">內文部分的讀取（結構化標記在 HTML 中）。</param>
    /// <param name="inputs">輸入的建構（原文、標頭、圍欄與內容雜湊），與閱讀助手共用。</param>
    /// <param name="language">介面語言：重點以它撰寫。</param>
    /// <param name="time">當地日曆與內文的等待期限。</param>
    /// <param name="logger">日誌：只記錄郵件與帳號的識別碼、狀態與原因代碼。</param>
    /// <param name="restoreHold">還原後的暫停；暫停中不處理任何郵件。沒有時（不會由還原建立的環境）不檢查。</param>
    public SmartTriageWorker(
        IAiGateway gateway,
        SmartTriageSettingsService settings,
        SmartTriageStore store,
        SmartTriageArrivalRecorder recorder,
        IChangeSetFeed changes,
        IMessageBodySource bodies,
        AiReadingInputBuilder inputs,
        Func<AiOutputLanguage> language,
        TimeProvider time,
        ILogger<SmartTriageWorker> logger,
        IRestoreHold? restoreHold = null)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(recorder);
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(bodies);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(language);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _gateway = gateway;
        _settings = settings;
        _store = store;
        _recorder = recorder;
        _changes = changes;
        _bodies = bodies;
        _inputs = inputs;
        _language = language;
        _time = time;
        _logger = logger;
        _restoreHold = restoreHold;
    }

    /// <summary>
    /// 處理所有現在可以處理的等待中郵件，依序一次一封。背景的處理呼叫它；也可以直接呼叫（例如測試），同時的呼叫會依序執行。
    /// 還原後的暫停中不處理任何郵件。
    /// </summary>
    /// <returns>這次結束（有結果、略過或失敗）的郵件數；繼續等待內文的不算。</returns>
    public async Task<int> ProcessPendingAsync(CancellationToken cancellationToken)
    {
        if (_restoreHold?.IsHeld == true)
        {
            return 0;
        }

        await _processing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            int finished = 0;
            var waiting = new HashSet<MessageId>();
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                IReadOnlyList<SmartTriagePending> ready = await _store.ReadReadyAsync(_time.GetUtcNow() - BodyWait, BatchSize + waiting.Count, cancellationToken).ConfigureAwait(false);
                List<SmartTriagePending> batch = [.. ready.Where(row => !waiting.Contains(row.Message))];
                if (batch.Count == 0)
                {
                    return finished;
                }

                foreach (SmartTriagePending pending in batch)
                {
                    if (await ProcessAsync(pending, cancellationToken).ConfigureAwait(false))
                    {
                        finished++;
                    }
                    else
                    {
                        waiting.Add(pending.Message);
                    }
                }
            }
        }
        finally
        {
            _processing.Release();
        }
    }

    public override void Dispose()
    {
        _processing.Dispose();
        base.Dispose();
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        // 啟動流程在介面執行緒上呼叫，第一個等待之前的工作也不佔用它
        Task.Run(() => RunAsync(stoppingToken), stoppingToken);

#pragma warning disable CA1031 // 背景處理的任何失敗都只記錄；等待中的郵件留在資料庫中，下一次被喚醒時再試
    private async Task RunAsync(CancellationToken stoppingToken)
    {
        using IDisposable subscription = _changes.Subscribe(OnChanges);
        using IDisposable? released = _restoreHold?.Subscribe(_ => Wake());
        _settings.Changed += OnSettingsChanged;
        try
        {
            Wake();
            while (await _signal.Reader.WaitToReadAsync(stoppingToken).ConfigureAwait(false))
            {
                _signal.Reader.TryRead(out _);
                try
                {
                    await ProcessPendingAsync(stoppingToken).ConfigureAwait(false);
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
            _settings.Changed -= OnSettingsChanged;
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

    // 帳號被停用時，已經排入的郵件要盡快略過
    private void OnSettingsChanged(object? sender, EventArgs e) => Wake();

    /// <summary>處理一封郵件。</summary>
    /// <returns>郵件已結束；為否時它繼續等待內文。</returns>
    private async Task<bool> ProcessAsync(SmartTriagePending pending, CancellationToken cancellationToken)
    {
        if (!_settings.IsEnabled(pending.Account.Value))
        {
            await SkipAsync(pending, "disabled").ConfigureAwait(false);
            return true;
        }

        BodyReadResult bodies = await _bodies.ReadBodiesAsync(pending.Message, cancellationToken).ConfigureAwait(false);
        if (bodies.State != BodyReadState.Available)
        {
            if (bodies.State == BodyReadState.NotFound || pending.ArrivedAt + BodyWait <= _time.GetUtcNow())
            {
                await SkipAsync(pending, bodies.State == BodyReadState.NotFound ? "gone" : "noBody").ConfigureAwait(false);
                return true;
            }

            return false;
        }

        if (SmartTriageMarkup.Extract(bodies.Bodies, _time.LocalTimeZone) is { } card)
        {
            await _store.CompleteFromMarkupAsync(pending.Message, pending.Thread, card).ConfigureAwait(false);
            Processed(_logger, pending.Message.Value, "markup");
            return true;
        }

        AiEndpointDescription? endpoint = _gateway.DescribeEndpoint(AiAction.SmartTriage);
        if (endpoint is null || await BlockedAsync(pending, endpoint).ConfigureAwait(false))
        {
            if (endpoint is null)
            {
                await SkipAsync(pending, "notConfigured").ConfigureAwait(false);
            }

            return true;
        }

        AiInputMessage message;
        AiReadingInput input;
        try
        {
            input = await _inputs.BuildAsync(AiReadingScope.ForMessage(pending.Thread, pending.Message), textOnly: false, download: false, cancellationToken).ConfigureAwait(false);
            message = Truncated(input.Messages[0]);
        }
        catch (AiReadingException)
        {
            await SkipAsync(pending, "noContent").ConfigureAwait(false);
            return true;
        }

        AiOutputLanguage language = _language();
        AiTaskDefinition definition = Definition(input.Account, message, endpoint, language);
        IAiTask task = await _gateway.StartTaskAsync(definition, cancellationToken).ConfigureAwait(false);
        AiTaskSnapshot snapshot;

        // 應用程式結束時取消進行中的任務而不等它結束；郵件留在等待中，下次啟動時再處理
        using (cancellationToken.Register(task.Cancel))
        {
            snapshot = await task.Completion.ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        await FinishAsync(pending, task.Id, snapshot, message).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// 送給模型之前的檢查：外傳的同意與每日的上限。不能送出時結束這封郵件並傳回 <see langword="true"/>。
    /// </summary>
    private async Task<bool> BlockedAsync(SmartTriagePending pending, AiEndpointDescription endpoint)
    {
        string? blocked = endpoint.Consent switch
        {
            AiConsentState.Required => "consent",
            AiConsentState.EachSend => "eachSend",
            _ => null,
        };
        if (blocked is not null)
        {
            await SkipAsync(pending, blocked).ConfigureAwait(false);
            return true;
        }

        SmartTriageAccountSettings settings = _settings.ForAccount(pending.Account);
        SmartTriageUsage usage = await _store.UsageTodayAsync(pending.Account, CancellationToken.None).ConfigureAwait(false);
        SmartTriageStop? stop = usage.Stopped
            ?? (usage.Messages >= settings.DailyMessageLimit ? SmartTriageStop.MessageLimit
                : settings.DailyCostLimit is { } limit && usage.CostUsd >= limit ? SmartTriageStop.CostLimit
                : null);
        if (stop is not { } reason)
        {
            return false;
        }

        if (usage.Stopped is null)
        {
            await _store.StopTodayAsync(pending.Account, reason).ConfigureAwait(false);
            StoppedForToday(_logger, pending.Account.Value, reason);
        }

        await SkipAsync(pending, "budget").ConfigureAwait(false);
        return true;
    }

    private async Task FinishAsync(SmartTriagePending pending, AiTaskId task, AiTaskSnapshot snapshot, AiInputMessage message)
    {
        decimal? cost = snapshot.Usage.CostUsd;
        if (snapshot.State == AiTaskState.Completed && SmartTriageResultParser.Parse(snapshot.Text, message.ToSource()) is { } output)
        {
            await _store.CompleteFromModelAsync(pending.Message, pending.Thread, pending.Account, task.Value, cost, output, "done", null).ConfigureAwait(false);
            Processed(_logger, pending.Message.Value, "model");
            return;
        }

        AiFailure? failure = snapshot.Failures.Count > 0 ? snapshot.Failures[0] : null;
        if (failure?.Reason == AiFailureReason.BudgetExceeded)
        {
            await _store.StopTodayAsync(pending.Account, SmartTriageStop.Budget).ConfigureAwait(false);
            StoppedForToday(_logger, pending.Account.Value, SmartTriageStop.Budget);
        }

        (string state, string reason) = snapshot.State switch
        {
            AiTaskState.Completed => ("failed", "invalidResponse"),
            AiTaskState.Incomplete => ("failed", "incomplete"),
            AiTaskState.Cancelled => ("failed", "cancelled"),
            _ => failure?.Reason switch
            {
                AiFailureReason.BudgetExceeded => ("skipped", "budget"),
                AiFailureReason.ConsentRequired => ("skipped", "consent"),
                AiFailureReason.NotConfigured => ("skipped", "notConfigured"),
                { } other => ("failed", ReasonCode(other)),
                null => ("failed", "unknown"),
            },
        };

        // 還在排隊時就失敗的任務沒有送出任何請求，不計入帳號的用量
        if (snapshot.StartedAt is null)
        {
            await _store.FinishAsync(pending.Message, state, reason).ConfigureAwait(false);
        }
        else
        {
            await _store.CompleteFromModelAsync(pending.Message, pending.Thread, pending.Account, task.Value, cost, null, state, reason).ConfigureAwait(false);
        }

        NotProcessed(_logger, pending.Message.Value, reason);
    }

    private async Task SkipAsync(SmartTriagePending pending, string reason)
    {
        await _store.FinishAsync(pending.Message, "skipped", reason).ConfigureAwait(false);
        NotProcessed(_logger, pending.Message.Value, reason);
    }

    /// <summary>
    /// 任務的定義：智慧整理、背景優先級、單一段落；來源綁定這封郵件與送出內容的雜湊，所以結果寫入閘道的結果快取並隨郵件刪除。
    /// 輸出選項（快取鍵的一部分）是輸出的語言與推理強度。
    /// </summary>
    internal static AiTaskDefinition Definition(AccountId account, AiInputMessage message, AiEndpointDescription endpoint, AiOutputLanguage language) => new()
    {
        Action = AiAction.SmartTriage,
        Priority = AiPriority.Background,
        Account = account,
        Source = AiTaskSource.FromMessages([new AiSourceMessage(message.Message, message.ContentHash)]),
        Model = endpoint.Model,
        PromptVersion = SmartTriagePrompts.TriageVersion,
        OutputOptions = "lang=" + language.Tag + ";effort=" + (endpoint.Effort?.ToString().ToLowerInvariant() ?? "none"),
        Content = AiOutboundContent.MessageText,
        Segments =
        [
            new AiTaskSegment(
                message.Code,
                new AiModelRequest
                {
                    Instructions = SmartTriagePrompts.TriageInstructions(language, endpoint.Capabilities),
                    Messages = [AiMessage.User(SmartTriagePrompts.TriagePreface + "\n" + message.Fenced)],
                    Output = SmartTriagePrompts.TriageFormat(endpoint.Capabilities),
                },
                SmartTriagePrompts.ValidateTriage),
        ],
    };

    /// <summary>內文超過 <see cref="MaxBodyCharacters"/> 時只留開頭並標示；內容雜湊隨之改變。</summary>
    internal static AiInputMessage Truncated(AiInputMessage message) =>
        message.Body.Length <= MaxBodyCharacters
            ? message
            : message with { Body = message.Body[..MaxBodyCharacters].TrimEnd() + "\n" + TruncatedLabel };

    /// <summary>失敗原因的代碼：列舉名稱的第一個字母小寫（例如 <c>timeout</c>、<c>invalidResponse</c>）。</summary>
    private static string ReasonCode(AiFailureReason reason)
    {
        string name = reason.ToString();
        return char.ToLowerInvariant(name[0]).ToString(CultureInfo.InvariantCulture) + name[1..];
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Smart triage processed message {Message} from {Origin}")]
    private static partial void Processed(ILogger logger, long message, string origin);

    [LoggerMessage(Level = LogLevel.Information, Message = "Smart triage did not process message {Message} ({Reason})")]
    private static partial void NotProcessed(ILogger logger, long message, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Smart triage stopped for today for account {Account} ({Reason})")]
    private static partial void StoppedForToday(ILogger logger, long account, SmartTriageStop reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Smart triage processing failed unexpectedly")]
    private static partial void ProcessingFailed(ILogger logger, Exception exception);
}
