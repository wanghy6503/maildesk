using MailDesk.Core.Restore;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Restore;

/// <summary>
/// <see cref="IRestoreReview"/> 的實作：摘要以唯讀連線讀取；恢復時在解除暫停的同一個寫入交易中捨棄（使用者選擇時）
/// 還沒送到伺服器的郵件操作，與放棄失敗的操作一樣取消它們與相依於它們的操作，受影響的郵件在提交前重算，
/// 本機的顯示因此回到伺服器的狀態。
/// </summary>
/// <remarks>容器中的寫入者必須登錄郵件儲存為交易參與者，取消的操作的投影才會在提交前重算。</remarks>
public sealed partial class RestoreReviewService : IRestoreReview, IDisposable
{
    private const string SummarySql =
        $"""
        SELECT
            (SELECT count(*) FROM submission WHERE state = '{SubmissionSql.Attention}' AND attention_reason = '{SubmissionSql.RestoredReason}'),
            (SELECT count(*) FROM operation WHERE state IN {OperationSql.Unfinished})
        """;

    private readonly IStorageReader _reader;
    private readonly StoredRestoreHold _hold;
    private readonly ISubmissionReader _submissions;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly IDisposable _holdSubscription;

    /// <param name="reader">唯讀的資料庫讀取。</param>
    /// <param name="hold">還原後的暫停；恢復經由它保存解除的時間並通知訂閱者。</param>
    /// <param name="submissions">寄送的讀取；它改變時引發 <see cref="Changed"/>。</param>
    /// <param name="time">捨棄的操作的結束時間。</param>
    /// <param name="logger">日誌：只記錄選擇與數量。</param>
    public RestoreReviewService(IStorageReader reader, StoredRestoreHold hold, ISubmissionReader submissions, TimeProvider time, ILogger<RestoreReviewService> logger)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(hold);
        ArgumentNullException.ThrowIfNull(submissions);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _reader = reader;
        _hold = hold;
        _submissions = submissions;
        _time = time;
        _logger = logger;
        _submissions.Changed += OnSubmissionsChanged;
        _holdSubscription = hold.Subscribe(_ => Changed?.Invoke(this, EventArgs.Empty));
    }

    public event EventHandler? Changed;

    public async Task<RestoreReviewSummary> ReadSummaryAsync(CancellationToken cancellationToken)
    {
        (int held, int operations) = await _reader.ReadAsync(ReadCounts, cancellationToken).ConfigureAwait(false);
        return new RestoreReviewSummary(_hold.State, held, operations);
    }

    public async Task<bool> ResumeAsync(RestoreOperationsChoice operations, CancellationToken cancellationToken)
    {
        int discarded = 0;
        bool released = await _hold.ReleaseAsync(
            operations == RestoreOperationsChoice.Discard ? transaction => discarded = DiscardUnfinished(transaction) : null,
            cancellationToken).ConfigureAwait(false);
        if (released)
        {
            Resumed(_logger, operations, discarded);
        }

        return released;
    }

    public void Dispose()
    {
        _submissions.Changed -= OnSubmissionsChanged;
        _holdSubscription.Dispose();
    }

    private static (int Held, int Operations) ReadCounts(SqliteConnection connection, SqliteTransaction transaction)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = SummarySql;
        using SqliteDataReader reader = command.ExecuteReader();
        reader.Read();
        return (checked((int)reader.GetInt64(0)), checked((int)reader.GetInt64(1)));
    }

    /// <summary>取消所有還沒結束的操作（失敗的不動，仍由使用者重試或放棄）；相依於它們的操作一併取消。</summary>
    private int DiscardUnfinished(IWriteTransaction transaction)
    {
        List<long> unfinished = transaction.Query(
            $"SELECT id FROM operation WHERE state IN {OperationSql.Unfinished} ORDER BY id",
            r => r.GetInt64(0));
        return unfinished.Count == 0 ? 0 : OperationWrites.Cancel(transaction, unfinished, OperationWrites.Now(transaction, _time));
    }

    private void OnSubmissionsChanged(object? sender, EventArgs e) => Changed?.Invoke(this, EventArgs.Empty);

    [LoggerMessage(Level = LogLevel.Information, Message = "The user resumed the restored profile ({Choice} unfinished mail operations); {Discarded} operation(s) discarded")]
    private static partial void Resumed(ILogger logger, RestoreOperationsChoice choice, int discarded);
}
