using System.Diagnostics;
using System.Runtime.InteropServices;
using FlaUI.Core.Exceptions;

namespace MailDesk.E2E.Tests.Harness;

internal static class Wait
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);
    private static readonly object Satisfied = new();

    /// <summary>
    /// 反覆執行 <paramref name="probe"/> 直到取得結果、逾時，或 <paramref name="giveUp"/> 成立。
    /// 介面元素在建立與關閉期間會短暫無法存取，這類 UI Automation 例外視為「尚未出現」而繼續等待。
    /// </summary>
    public static T? Until<T>(Func<T?> probe, TimeSpan timeout, Func<bool>? giveUp = null)
        where T : class
    {
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            T? result = TryProbe(probe);
            if (result is not null || giveUp?.Invoke() == true || stopwatch.Elapsed >= timeout)
            {
                return result;
            }

            Thread.Sleep(PollInterval);
        }
    }

    /// <summary>反覆檢查 <paramref name="condition"/> 直到成立或逾時，回傳是否成立。</summary>
    public static bool UntilTrue(Func<bool> condition, TimeSpan timeout) =>
        Until(() => condition() ? Satisfied : null, timeout) is not null;

    private static T? TryProbe<T>(Func<T?> probe)
        where T : class
    {
        try
        {
            return probe();
        }
        catch (Exception exception) when (exception is COMException or ElementNotAvailableException)
        {
            return null;
        }
    }
}
