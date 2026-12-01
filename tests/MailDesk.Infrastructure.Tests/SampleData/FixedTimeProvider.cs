namespace MailDesk.Infrastructure.Tests.SampleData;

/// <summary>固定在某個時刻與時區的時間來源。</summary>
internal sealed class FixedTimeProvider(DateTimeOffset now, TimeZoneInfo zone) : TimeProvider
{
    /// <summary>UTC+8、沒有日光節約時間的時區，讓日期邊界不受執行測試的機器影響。</summary>
    public static readonly TimeZoneInfo Taipei =
        TimeZoneInfo.CreateCustomTimeZone("Test+08", TimeSpan.FromHours(8), "Test+08", "Test+08");

    public override TimeZoneInfo LocalTimeZone => zone;

    /// <summary>以 UTC+8 的當地時間建立。</summary>
    public static FixedTimeProvider At(int year, int month, int day, int hour, int minute) =>
        new(new DateTimeOffset(year, month, day, hour, minute, 0, TimeSpan.FromHours(8)), Taipei);

    public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
}
