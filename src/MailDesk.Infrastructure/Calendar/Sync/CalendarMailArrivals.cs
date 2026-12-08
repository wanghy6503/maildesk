using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Notifications;
using MailDesk.Infrastructure.Invites;
using MailDesk.Infrastructure.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Calendar.Sync;

/// <summary>
/// 收到含行事曆部分的新郵件時通知行事曆的同步：邀請寄到時，伺服器常已經（或稍後會）把事件放進行事曆，
/// 提早同步讓邀請卡片能顯示「已在行事曆中」。同一個帳號的頻率限制由同步服務負責。
/// </summary>
/// <remarks>
/// 新郵件的事件在寫入它們的交易提交之前、在寫入者的執行緒上引發，這時其他連線還讀不到那些郵件；
/// 所以先記下郵件，等下一個變更集（提交之後依序引發）再以讀取交易查詢它們的行事曆部分。
/// 交易最後回復時，查詢找不到那些郵件，不做任何事。查詢失敗只記錄，下一次定期同步照常進行。
/// </remarks>
public sealed partial class CalendarMailArrivals : IHostedService, IDisposable
{
    private const string AccountsSql =
        "SELECT DISTINCT m.account_id FROM message_part p JOIN message m ON m.id = p.message_id WHERE p.message_id IN @ids AND "
        + StorageMessageInvites.CalendarPartCondition;

    private readonly INewMailWatch? _watch;
    private readonly IChangeSetFeed? _changes;
    private readonly IStorageReader _reader;
    private readonly Action<AccountId> _arrived;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stopping = new();
    private readonly Lock _gate = new();
    private readonly HashSet<MessageId> _pending = [];
    private IDisposable? _subscription;

    /// <param name="watch">新郵件的來源；沒有時（例如沒有登錄新郵件通知的組合）不做任何事。</param>
    /// <param name="changes">提交之後的變更集；沒有時不做任何事。</param>
    /// <param name="reader">郵件儲存的讀取端。</param>
    /// <param name="arrived">帳號收到含行事曆部分的新郵件時呼叫。</param>
    /// <param name="logger">日誌。</param>
    public CalendarMailArrivals(INewMailWatch? watch, IChangeSetFeed? changes, IStorageReader reader, Action<AccountId> arrived, ILogger<CalendarMailArrivals> logger)
    {
        _watch = watch;
        _changes = changes;
        _reader = reader;
        _arrived = arrived;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_watch is not null && _changes is not null)
        {
            _subscription = _changes.Subscribe(OnCommitted);
            _watch.Arrived += OnArrived;
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (_watch is not null)
        {
            _watch.Arrived -= OnArrived;
        }

        _subscription?.Dispose();
        _subscription = null;
        _stopping.Cancel();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _subscription?.Dispose();
        _stopping.Dispose();
    }

    private void OnArrived(object? sender, NewMailArrivedEventArgs e)
    {
        lock (_gate)
        {
            _pending.UnionWith(e.Messages);
        }
    }

    private void OnCommitted(ChangeSet changes)
    {
        MessageId[] messages;
        lock (_gate)
        {
            if (_pending.Count == 0)
            {
                return;
            }

            messages = [.. _pending];
            _pending.Clear();
        }

        _ = NotifyAsync(messages);
    }

    /// <summary>查詢這些郵件中含行事曆部分的帳號並通知。</summary>
    private async Task NotifyAsync(IReadOnlyList<MessageId> messages)
    {
        long[] ids = [.. messages.Select(message => message.Value)];
        try
        {
            List<long> accounts = await _reader.ReadAsync(
                (connection, transaction) => connection.Query<long>(AccountsSql, new { ids }, transaction).AsList(),
                _stopping.Token).ConfigureAwait(false);
            foreach (long account in accounts)
            {
                _arrived(new AccountId(account));
            }
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // 只是提早同步的提示：任何失敗都不能影響寫入者，記錄之後交給定期同步
        catch (Exception exception)
#pragma warning restore CA1031
        {
            CheckFailed(_logger, exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Checking newly arrived mail for calendar parts failed")]
    private static partial void CheckFailed(ILogger logger, Exception exception);
}
