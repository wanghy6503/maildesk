using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.LocalArchive;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Storage.Operations;

/// <summary>
/// 記憶體中的復原堆疊，以及復原一個批次的寫入交易。
/// </summary>
/// <remarks>
/// 批次的狀態在同步執行者手上會繼續改變，所以取消與反向在寫入交易中重新讀出批次之後才決定。
/// 帳號被移除時它的操作被刪除；項目只剩那些操作時，批次已經沒有操作，復原時丟棄該項目並繼續
/// 處理下一個，所以堆疊中還有其他項目時 <c>edit.undo</c> 仍然會復原一個批次。
/// </remarks>
public sealed partial class UndoHistory : IUndoHistory
{
    /// <summary>堆疊最多保存的項目數；超過時捨棄最舊的。</summary>
    private const int Capacity = 50;

    private readonly Lock _gate = new();
    private readonly List<UndoEntry> _entries = [];
    private readonly IStorageWriter _writer;
    private readonly OperationLog _log;
    private readonly ILogger<UndoHistory> _logger;
    private readonly MailStore? _store;

    /// <param name="writer">寫入者；每次復原是一個互動優先級、來源為本機操作的寫入請求。</param>
    /// <param name="log">操作日誌。</param>
    /// <param name="logger">記錄復原的結果，不含位址與主旨。</param>
    /// <param name="store">郵件儲存：本機封存的操作以它直接還原本機副本。沒有時本機封存的操作不還原。</param>
    public UndoHistory(IStorageWriter writer, OperationLog log, ILogger<UndoHistory> logger, MailStore? store = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(logger);
        _writer = writer;
        _log = log;
        _logger = logger;
        _store = store;
    }

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public bool CanUndo
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count > 0;
            }
        }
    }

    /// <inheritdoc />
    public UndoEntry? Push(MailActionKind requested, OperationOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        if (!outcome.CanUndo || outcome.Batch is not { } batch)
        {
            return null;
        }

        var entry = new UndoEntry(batch, outcome.Action ?? requested, outcome.Changed.Count);
        lock (_gate)
        {
            _entries.Add(entry);
            if (_entries.Count > Capacity)
            {
                _entries.RemoveAt(0);
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return entry;
    }

    /// <inheritdoc />
    public async ValueTask<UndoOutcome?> UndoLatestAsync(CancellationToken cancellationToken)
    {
        // 批次已經沒有操作的項目（帳號都已移除，或結束的操作已經被背景維護刪除）丟棄，繼續復原下一個
        while (Take(null) is { } entry)
        {
            if (await WriteAsync(entry, cancellationToken).ConfigureAwait(false) is { } outcome)
            {
                return outcome;
            }
        }

        return null;
    }

    /// <inheritdoc />
    public async ValueTask<UndoOutcome?> UndoAsync(long batch, CancellationToken cancellationToken) =>
        Take(batch) is { } entry ? await WriteAsync(entry, cancellationToken).ConfigureAwait(false) : null;

    /// <summary>
    /// 取出最上面的項目，或指定批次的項目（不論它是否在最上面，其他項目的順序不變）；
    /// 堆疊中沒有時為 <see langword="null"/>。項目在開始寫入之前就離開堆疊，所以這裡引發 <see cref="Changed"/>。
    /// </summary>
    private UndoEntry? Take(long? batch)
    {
        UndoEntry entry;
        lock (_gate)
        {
            int at = batch is { } id ? _entries.FindLastIndex(e => e.Batch == id) : _entries.Count - 1;
            if (at < 0)
            {
                return null;
            }

            entry = _entries[at];
            _entries.RemoveAt(at);
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return entry;
    }

    private async ValueTask<UndoOutcome?> WriteAsync(UndoEntry entry, CancellationToken cancellationToken) =>
        await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction => Undo(transaction, entry),
            cancellationToken).ConfigureAwait(false);

    private UndoOutcome? Undo(IWriteTransaction transaction, UndoEntry entry)
    {
        IReadOnlyList<LoggedOperation> operations = _log.ReadBatch(transaction, entry.Batch);
        if (operations.Count == 0)
        {
            LogDiscarded(entry.Batch);
            return null;
        }

        int cancelled = 0;
        foreach (long operation in UndoPlan.Cancelled(operations))
        {
            cancelled += _log.Cancel(transaction, operation);
        }

        // 反向依讀出時的狀態決定（失敗的操作在這裡已經被放棄，但它已套用的目標仍然要還原），
        // 有效副本則在取消之後才讀：被取消的意圖不再套用，目標副本是否還在原處以那時的投影為準
        UndoReversal reversal = UndoPlan.Reversed(
            operations,
            Effective(transaction, operations),
            ExistingLabels(transaction, operations));

        long? batch = null;
        var written = new List<long>(reversal.Operations.Count);
        foreach (PlannedOperation operation in reversal.Operations)
        {
            batch ??= _log.CreateBatch(transaction, entry.Action.ToString(), entry.ThreadCount, OperationSource.Undo);
            long? dependsOn = operation.DependsOn switch
            {
                PendingCopy pending => pending.Operation,
                PlannedCopy planned => written[planned.Operation],
                _ => null,
            };
            written.Add(_log.Append(transaction, batch.Value, operation, dependsOn));
        }

        // 本機封存的操作在寫入時就已完成，反向也只改本機資料、立即完成，不寫入反向操作
        int notRestored = reversal.NotRestored + (_store is null ? 0 : LocalArchiveOperations.Undo(transaction, _store, operations));
        LogUndone(entry.Batch, cancelled, written.Count, notRestored);
        return new UndoOutcome(entry, notRestored);
    }

    /// <summary>目標郵件投影後的已確認有效副本；待定副本不是反向操作可以指名的目標，所以不列入。</summary>
    private static HashSet<EffectiveCopy> Effective(IWriteTransaction transaction, IReadOnlyList<LoggedOperation> operations)
    {
        var effective = new HashSet<EffectiveCopy>();
        Dictionary<long, ProjectedMessage> projected = OperationProjectionReader.ForMessages(transaction, Messages(operations));
        foreach ((long message, ProjectedMessage state) in projected)
        {
            foreach (PlacementFacts copy in state.Copies.Where(copy => copy.PendingFrom == 0))
            {
                effective.Add(new EffectiveCopy(new MessageId(message), new FolderId(copy.Folder), copy.Epoch, copy.Uid));
            }
        }

        return effective;
    }

    /// <summary>
    /// 記錄的原本標籤之中還存在的集合。標籤被刪除之後記錄仍然留著，補回它會讓整個復原的交易失敗。
    /// </summary>
    private static HashSet<FolderId> ExistingLabels(IWriteTransaction transaction, IReadOnlyList<LoggedOperation> operations)
    {
        long[] ids =
        [
            .. operations.SelectMany(operation => operation.Targets)
                .SelectMany(target => target.PreviousLabels ?? [])
                .Select(label => label.Value)
                .Distinct(),
        ];
        return ids.Length == 0
            ? new HashSet<FolderId>()
            : [.. transaction.Query(
                "SELECT id FROM folder WHERE id IN (SELECT value FROM json_each(@ids))",
                r => new FolderId(r.GetInt64(0)),
                ("@ids", MailSql.JsonArray(ids)))];
    }

    private static (string Name, object? Value) Messages(IReadOnlyList<LoggedOperation> operations) =>
        ("@ids", MailSql.JsonArray(operations.SelectMany(o => o.Targets).Select(t => t.Message.Value).Distinct()));

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Undid batch {Batch}: cancelled {CancelledOperations} operation(s), wrote {ReverseOperations} reverse operation(s), {NotRestored} message(s) were no longer in place")]
    private partial void LogUndone(long batch, int cancelledOperations, int reverseOperations, int notRestored);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Undo entry for batch {Batch} was dropped: the batch has no operations left")]
    private partial void LogDiscarded(long batch);
}
