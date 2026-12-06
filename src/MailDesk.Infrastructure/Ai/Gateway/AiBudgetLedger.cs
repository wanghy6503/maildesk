using MailDesk.Core.Ai;

namespace MailDesk.Infrastructure.Ai.Gateway;

/// <summary>
/// 預算的檢查與記帳。送出前以「已記帳的用量 + 進行中的呼叫的保留 + 這次的估計」與每日、每月的上限比較，
/// 不足時不送出；通過時保留這次的估計，直到呼叫的用量寫入資料庫才釋放，所以同時進行的呼叫不會一起越過上限。
/// 單價未知的模型沒有費用的估計，只受 token 上限限制。「每日」「每月」以 <see cref="TimeProvider.LocalTimeZone"/> 的日曆計算。
/// </summary>
internal sealed class AiBudgetLedger : IDisposable
{
    private readonly AiTaskStore _store;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _reservationsGate = new();
    private readonly List<Reservation> _reservations = [];

    public AiBudgetLedger(AiTaskStore store, TimeProvider time)
    {
        _store = store;
        _time = time;
    }

    /// <summary>檢查並保留；不足時傳回 <see cref="AiFailureReason.BudgetExceeded"/>。</summary>
    /// <param name="budget">目前的預算設定。</param>
    /// <param name="tokens">估計的 token（輸入的估計加上輸出上限）。</param>
    /// <param name="cost">估計的費用；單價未知時為 <see langword="null"/>。</param>
    /// <param name="cancellationToken">取消。</param>
    public async Task<(IDisposable? Reservation, AiFailure? Failure)> TryReserveAsync(AiBudgetSettings budget, long tokens, decimal? cost, CancellationToken cancellationToken)
    {
        if (budget.IsUnlimited)
        {
            return (Add(tokens, cost), null);
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            (DateTimeOffset day, DateTimeOffset month) = Periods(_time.GetUtcNow(), _time.LocalTimeZone);
            AiChargedTotals daily = await _store.SumChargedAsync(day, cancellationToken).ConfigureAwait(false);
            AiChargedTotals monthly = await _store.SumChargedAsync(month, cancellationToken).ConfigureAwait(false);
            (long reservedTokens, decimal reservedCost) = Reserved();
            bool exceeded =
                Exceeds(budget.DailyTokenLimit, daily.Tokens + reservedTokens + tokens)
                || Exceeds(budget.MonthlyTokenLimit, monthly.Tokens + reservedTokens + tokens)
                || (cost is { } estimate
                    && (Exceeds(budget.DailyCostLimit, daily.Cost + reservedCost + estimate)
                        || Exceeds(budget.MonthlyCostLimit, monthly.Cost + reservedCost + estimate)));
            return exceeded ? (null, new AiFailure(AiFailureReason.BudgetExceeded)) : (Add(tokens, cost), null);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    /// <summary>今天與本月的用量。</summary>
    public async Task<AiUsageOverview> OverviewAsync(AiBudgetSettings budget, CancellationToken cancellationToken)
    {
        (DateTimeOffset day, DateTimeOffset month) = Periods(_time.GetUtcNow(), _time.LocalTimeZone);
        AiChargedTotals daily = await _store.SumChargedAsync(day, cancellationToken).ConfigureAwait(false);
        AiChargedTotals monthly = await _store.SumChargedAsync(month, cancellationToken).ConfigureAwait(false);
        return new AiUsageOverview(
            new AiUsagePeriod(day, daily.Calls, daily.Tokens, daily.Cost, daily.CallsWithUnknownCost),
            new AiUsagePeriod(month, monthly.Calls, monthly.Tokens, monthly.Cost, monthly.CallsWithUnknownCost),
            budget);
    }

    /// <summary>當地日曆的今天與本月的開始。午夜在日光節約的跳躍中不存在時取跳躍之後的第一個時刻；重複時取較早的。</summary>
    public static (DateTimeOffset Day, DateTimeOffset Month) Periods(DateTimeOffset now, TimeZoneInfo zone)
    {
        DateTime local = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        return (StartOf(local.Date, zone), StartOf(new DateTime(local.Year, local.Month, 1, 0, 0, 0, DateTimeKind.Unspecified), zone));
    }

    private static DateTimeOffset StartOf(DateTime localMidnight, TimeZoneInfo zone)
    {
        DateTime time = DateTime.SpecifyKind(localMidnight, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(time))
        {
            time = time.AddMinutes(15);
        }

        TimeSpan offset = zone.IsAmbiguousTime(time) ? zone.GetAmbiguousTimeOffsets(time).Max() : zone.GetUtcOffset(time);
        return new DateTimeOffset(time, offset);
    }

    private static bool Exceeds<T>(T? limit, T total)
        where T : struct, IComparable<T> =>
        limit is { } value && total.CompareTo(value) > 0;

    private (long Tokens, decimal Cost) Reserved()
    {
        lock (_reservationsGate)
        {
            return (_reservations.Sum(r => r.Tokens), _reservations.Sum(r => r.Cost ?? 0m));
        }
    }

    private Reservation Add(long tokens, decimal? cost)
    {
        var reservation = new Reservation(this, tokens, cost);
        lock (_reservationsGate)
        {
            _reservations.Add(reservation);
        }

        return reservation;
    }

    private void Remove(Reservation reservation)
    {
        lock (_reservationsGate)
        {
            _reservations.Remove(reservation);
        }
    }

    private sealed class Reservation(AiBudgetLedger owner, long tokens, decimal? cost) : IDisposable
    {
        public long Tokens { get; } = tokens;

        public decimal? Cost { get; } = cost;

        public void Dispose() => owner.Remove(this);
    }
}
