using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Downloads;

/// <summary>
/// 預抓失敗的郵件的退避，只在記憶體中：第 1、2、3 次失敗後分別等 1 分鐘、10 分鐘、1 小時再試，
/// 第 4 次失敗後這次執行不再預抓它。成功時忘掉它的失敗。重新啟動後一切重來，所以沒有永久的失敗佔位；
/// 按需請求不經過這裡，不受退避限制。不是執行緒安全的，由一個帳號的預抓迴圈獨佔使用。
/// </summary>
public sealed class PrefetchBackoff
{
    /// <summary>第 n 次失敗後的等待。</summary>
    public static readonly IReadOnlyList<TimeSpan> Delays = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(10), TimeSpan.FromHours(1)];

    private readonly Dictionary<MessageId, (int Failures, DateTimeOffset RetryAt)> _failures = [];

    /// <summary>記錄一次失敗。</summary>
    public void Failed(MessageId message, DateTimeOffset now)
    {
        int failures = _failures.TryGetValue(message, out var entry) ? entry.Failures + 1 : 1;
        _failures[message] = (failures, failures <= Delays.Count ? now + Delays[failures - 1] : DateTimeOffset.MaxValue);
    }

    /// <summary>成功：之後再失敗時從第一次算起。</summary>
    public void Succeeded(MessageId message) => _failures.Remove(message);

    /// <summary>現在不能預抓的郵件：還在等待，或已經不再預抓。</summary>
    public IReadOnlyCollection<MessageId> Blocked(DateTimeOffset now) =>
        [.. _failures.Where(pair => pair.Value.RetryAt > now).Select(pair => pair.Key)];

    /// <summary>最早可以再試的時間（不含已經不再預抓的郵件）；沒有等待中的郵件時為 <see langword="null"/>。</summary>
    public DateTimeOffset? NextRetry(DateTimeOffset now)
    {
        DateTimeOffset? next = null;
        foreach ((int failures, DateTimeOffset retryAt) in _failures.Values)
        {
            if (failures <= Delays.Count && retryAt > now && (next is null || retryAt < next))
            {
                next = retryAt;
            }
        }

        return next;
    }
}
