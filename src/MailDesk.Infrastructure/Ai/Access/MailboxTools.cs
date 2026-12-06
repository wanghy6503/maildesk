using System.Diagnostics;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Compose.Recipients;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Search;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Access;

/// <summary>
/// 信箱工具的實作（<see cref="IMailboxTools"/>）。每次呼叫：讀取呼叫當時的授權、確認工具在授權等級之內、剖析與檢查參數、
/// 在讀取交易中以 <see cref="MailboxAccessRules"/> 檢查或過濾作用對象、只以通過檢查的項目經由 <see cref="MailboxToolOutput"/> 組成結果，
/// 最後寫入一筆稽核紀錄。
/// </summary>
/// <remarks>
/// <para>
/// 這個型別與它的協作者都不參考任何會造成副作用的服務（郵件操作、復原、草稿的寫入、稍後處理與聯絡人的寫入、寄送、資料夾管理、撰寫視窗），
/// 架構測試檢查這一點。唯讀的工具只讀取本機的資料庫與內容檔案區：不下載內容、不在伺服器上搜尋；
/// 整理、草稿與寄送等級的工具只呼叫 <see cref="IAiProposalSink.SubmitAsync"/>。
/// </para>
/// <para>
/// 讀取郵件的工具在讀出討論串之後再以讀出的位置確認一次（討論串的帳號仍在授權中、沒有任何郵件位於排除的位置），
/// 所以檢查與讀取之間郵件被移入排除的位置時，結果是找不到而不是郵件的內容。
/// </para>
/// <para>
/// 稽核紀錄寫入失敗時不回傳原本的結果（改為錯誤）：沒有紀錄的呼叫不交出任何郵件資料。日誌只記錄工具、用戶端種類、分類、項目數與耗時。
/// </para>
/// </remarks>
public sealed partial class MailboxTools : IMailboxTools
{
    private const string DeniedText = "Not found or not permitted.";
    private const string FailedText = "The tool failed; no data was returned.";

    private readonly IMailboxAccessPolicy _policy;
    private readonly IStorageReader _reader;
    private readonly ISearchTextNormalizer _normalizer;
    private readonly ISearchIndexStatus? _indexStatus;
    private readonly SearchCoverageCache _coverage;
    private readonly IThreadReader _threads;
    private readonly IMessageBodySource _bodies;
    private readonly IMessageTextSource _text;
    private readonly ContentStore _content;
    private readonly BodyTextDecoder _decoder;
    private readonly IIdentityDirectory _identities;
    private readonly IRecipientSuggestions _contacts;
    private readonly IAiProposalSink _proposals;
    private readonly AiAccessAuditStore _audit;
    private readonly TimeProvider _time;
    private readonly ILogger<MailboxTools> _logger;

    /// <param name="policy">授權的來源；每次呼叫讀取一次。</param>
    /// <param name="reader">郵件資料庫的讀取。</param>
    /// <param name="changes">變更集；本機搜尋的涵蓋範圍快取以它失效（工具不使用涵蓋範圍，但搜尋需要它）。</param>
    /// <param name="normalizer">搜尋文字的正規化（簡繁通用）。</param>
    /// <param name="indexStatus">全文索引補上的進度；沒有時為 <see langword="null"/>。</param>
    /// <param name="threads">討論串內容的讀取。</param>
    /// <param name="bodies">內文部分的讀取（不觸發下載）。</param>
    /// <param name="text">閱讀的文字服務：內文與文字附件的原文純文字。</param>
    /// <param name="content">內容檔案區：已下載的附件內容。</param>
    /// <param name="decoder">附件文字的字元集解碼。</param>
    /// <param name="identities">寄件身分的唯讀查詢。</param>
    /// <param name="contacts">聯絡人與往來位址的唯讀查詢。</param>
    /// <param name="proposals">提案的唯一入口。</param>
    /// <param name="audit">稽核的寫入。</param>
    /// <param name="time">現在時間與本機時區。</param>
    /// <param name="logger">日誌。</param>
    public MailboxTools(
        IMailboxAccessPolicy policy,
        IStorageReader reader,
        IChangeSetFeed changes,
        ISearchTextNormalizer normalizer,
        ISearchIndexStatus? indexStatus,
        IThreadReader threads,
        IMessageBodySource bodies,
        IMessageTextSource text,
        ContentStore content,
        BodyTextDecoder decoder,
        IIdentityDirectory identities,
        IRecipientSuggestions contacts,
        IAiProposalSink proposals,
        AiAccessAuditStore audit,
        TimeProvider time,
        ILogger<MailboxTools> logger)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(normalizer);
        ArgumentNullException.ThrowIfNull(threads);
        ArgumentNullException.ThrowIfNull(bodies);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(decoder);
        ArgumentNullException.ThrowIfNull(identities);
        ArgumentNullException.ThrowIfNull(contacts);
        ArgumentNullException.ThrowIfNull(proposals);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _policy = policy;
        _reader = reader;
        _normalizer = normalizer;
        _indexStatus = indexStatus;
        _coverage = new SearchCoverageCache(changes, indexStatus);
        _threads = threads;
        _bodies = bodies;
        _text = text;
        _content = content;
        _decoder = decoder;
        _identities = identities;
        _contacts = contacts;
        _proposals = proposals;
        _audit = audit;
        _time = time;
        _logger = logger;
    }

    /// <inheritdoc/>
    public IReadOnlyList<AiToolDefinition> GetTools(AiClientKind client) => MailboxToolCatalog.DefinitionsFor(_policy.GetGrant(client).Level);

    /// <inheritdoc/>
    /// <remarks>取消時仍寫入一筆分類為錯誤的稽核紀錄，再擲出 <see cref="OperationCanceledException"/>。</remarks>
    public async ValueTask<MailboxToolResult> InvokeAsync(AiProposalOrigin origin, string toolName, string argumentsJson, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(origin);
        long started = Stopwatch.GetTimestamp();
        MailboxGrant grant = _policy.GetGrant(origin.Client);
        MailboxToolSpec? spec = MailboxToolCatalog.Find(toolName);
        string auditName = spec?.Name ?? MailboxToolOutput.OneLine(toolName);
        MailboxAccessLevel level = spec?.Level ?? MailboxAccessLevel.ReadOnly;
        ToolRun run;
        if (spec is null || spec.Level > grant.Level)
        {
            run = Denied(string.Empty);
        }
        else
        {
            try
            {
                run = await RunAsync(spec.Name, new Call(origin, grant, argumentsJson), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await TryRecordCancelledAsync(origin, auditName, level).ConfigureAwait(false);
                throw;
            }
#pragma warning disable CA1031 // 任何失敗都以錯誤的分類回傳給模型，不讓例外帶著內容離開工具
            catch (Exception exception)
#pragma warning restore CA1031
            {
                ToolFailed(_logger, spec.Name, origin.Client, exception.GetType().Name);
                run = new ToolRun(MailboxToolOutcome.Error, FailedText, 0, [], [], null, "failed");
            }
        }

        try
        {
            await _audit.RecordAsync(origin.Client, origin.SessionId, auditName, level, run.Outcome, run.ItemCount, run.Summary, CancellationToken.None)
                .ConfigureAwait(false);
        }
#pragma warning disable CA1031 // 沒有稽核紀錄的呼叫不交出結果；原因記在日誌
        catch (Exception exception)
#pragma warning restore CA1031
        {
            AuditFailed(_logger, origin.Client, exception);
            run = new ToolRun(MailboxToolOutcome.Error, FailedText, 0, [], [], null, "failed");
        }

        long elapsed = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        ToolFinished(_logger, spec?.Name ?? "(unknown)", origin.Client, run.Outcome, run.ItemCount, elapsed);
        return new MailboxToolResult(run.Outcome, run.Text, run.ItemCount, run.Threads, run.Messages, run.Proposal);
    }

    private ValueTask<ToolRun> RunAsync(string tool, Call call, CancellationToken cancellationToken) => tool switch
    {
        MailboxToolNames.ListAccounts => ListAccountsAsync(call, cancellationToken),
        MailboxToolNames.ListFolders => ListFoldersAsync(call, cancellationToken),
        MailboxToolNames.SearchMail => SearchMailAsync(call, cancellationToken),
        MailboxToolNames.CountMail => CountMailAsync(call, cancellationToken),
        MailboxToolNames.GetThread => GetThreadAsync(call, cancellationToken),
        MailboxToolNames.GetMessage => GetMessageAsync(call, cancellationToken),
        MailboxToolNames.ListAttachments => ListAttachmentsAsync(call, cancellationToken),
        MailboxToolNames.GetAttachmentText => GetAttachmentTextAsync(call, cancellationToken),
        MailboxToolNames.GetIdentities => GetIdentitiesAsync(call, cancellationToken),
        MailboxToolNames.SearchContacts => SearchContactsAsync(call, cancellationToken),
        MailboxToolNames.GetProposalStatus => GetProposalStatusAsync(call, cancellationToken),
        MailboxToolNames.ArchiveThreads => ArchiveThreadsAsync(call, cancellationToken),
        MailboxToolNames.MoveThreads => MoveThreadsAsync(call, cancellationToken),
        MailboxToolNames.LabelThreads => LabelThreadsAsync(call, cancellationToken),
        MailboxToolNames.MarkThreads => MarkThreadsAsync(call, cancellationToken),
        MailboxToolNames.SnoozeThreads => SnoozeThreadsAsync(call, cancellationToken),
        MailboxToolNames.CreateDraft => CreateDraftAsync(call, AiProposalKind.CreateDraft, cancellationToken),
        MailboxToolNames.CreateReplyDraft => CreateReplyDraftAsync(call, cancellationToken),
        MailboxToolNames.RequestSend => CreateDraftAsync(call, AiProposalKind.RequestSend, cancellationToken),
        _ => throw new UnreachableException($"The tool {tool} has no implementation."),
    };

    private async Task TryRecordCancelledAsync(AiProposalOrigin origin, string tool, MailboxAccessLevel level)
    {
        try
        {
            await _audit.RecordAsync(origin.Client, origin.SessionId, tool, level, MailboxToolOutcome.Error, 0, "cancelled", CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // 取消的呼叫照常以取消結束；紀錄失敗只記在日誌
        catch (Exception exception)
#pragma warning restore CA1031
        {
            AuditFailed(_logger, origin.Client, exception);
        }
    }

    /// <summary>找不到或未授權：固定的訊息，不說明原因。</summary>
    private static ToolRun Denied(string summary) => new(MailboxToolOutcome.Denied, DeniedText, 0, [], [], null, summary);

    /// <summary>參數無效：原因是工具產生的英文，不含參數的值。</summary>
    private static ToolRun Invalid(string reason) =>
        new(MailboxToolOutcome.InvalidArguments, $"Invalid arguments: {reason}.", 0, [], [], null, "invalid: " + reason);

    private static ToolRun Allowed(MailboxToolOutput output, int itemCount, string summary) =>
        new(MailboxToolOutcome.Allowed, output.Text, itemCount, output.Threads, output.Messages, null, summary);

    /// <summary>一次呼叫的上下文：來源、呼叫開始時讀到的授權與參數的文字。</summary>
    private sealed record Call(AiProposalOrigin Origin, MailboxGrant Grant, string? Arguments);

    /// <summary>工具的執行結果與稽核需要的參數摘要。</summary>
    private sealed record ToolRun(
        MailboxToolOutcome Outcome,
        string Text,
        int ItemCount,
        IReadOnlyList<ThreadId> Threads,
        IReadOnlyList<MessageId> Messages,
        AiProposalId? Proposal,
        string Summary);

    [LoggerMessage(Level = LogLevel.Information, Message = "Mailbox tool {Tool} for {Client} finished as {Outcome} with {ItemCount} items in {ElapsedMs} ms")]
    private static partial void ToolFinished(ILogger logger, string tool, AiClientKind client, MailboxToolOutcome outcome, int itemCount, long elapsedMs);

    [LoggerMessage(Level = LogLevel.Error, Message = "Mailbox tool {Tool} for {Client} failed with {ExceptionType}")]
    private static partial void ToolFailed(ILogger logger, string tool, AiClientKind client, string exceptionType);

    [LoggerMessage(Level = LogLevel.Error, Message = "The audit record of a mailbox tool call for {Client} could not be written; the result was withheld")]
    private static partial void AuditFailed(ILogger logger, AiClientKind client, Exception exception);
}
